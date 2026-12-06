// FuckThisJIT.Native: Mono JIT profiler for the managed plugin. See include/ftj_api.h for the ABI.
//
// Two independent features share the callbacks:
//  - recorder: jit_done queues the compiled method (once per process) for the managed prewarmer. It takes only
//    the queue mutex and calls no Mono API beyond mono_method_get_token; no I/O, no name resolution.
//  - telemetry (opt-in, ftj_telemetry_start): jit_begin/jit_done/jit_failed time every compile of every thread
//    with a per-thread stack (exclusive time = own time minus nested compiles) and append one event per compile
//    under the telemetry mutex. The Mono full name is taken in the jit_done/jit_failed callback with
//    mono_method_full_name, as Mono's own log profiler does, and is released with mono_free. That is the only
//    name resolution and the only Mono call beyond mono_method_get_token; it runs outside every mutex of this
//    library. method_free marks the events of a freed method.
//
// Mono calls the callbacks on the compiling thread while it may hold runtime locks. The queue mutex and the
// telemetry mutex are never held at the same time and no Mono call is made while either is held. Callbacks are
// noexcept: an allocation failure drops the record or event, never throws.

#include "ftj_api.h"

#include <Windows.h>

#include <algorithm>
#include <atomic>
#include <cstddef>
#include <cstring>
#include <exception>
#include <mutex>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace
{
    using ProfilerCreateFn = void* (*)(void*);
    using JitBeginCallback = void (*)(void*, void*);
    using JitDoneCallback = void (*)(void*, void*, void*);
    using JitFailedCallback = void (*)(void*, void*);
    using MethodFreeCallback = void (*)(void*, void*);
    using SetJitBeginCallbackFn = void (*)(void*, JitBeginCallback);
    using SetJitDoneCallbackFn = void (*)(void*, JitDoneCallback);
    using SetJitFailedCallbackFn = void (*)(void*, JitFailedCallback);
    using SetMethodFreeCallbackFn = void (*)(void*, MethodFreeCallback);
    using MethodGetTokenFn = uint32_t (*)(void*);
    using MethodGetClassFn = void* (*)(void*);
    using ClassGetTypeFn = void* (*)(void*);
    using MethodFullNameFn = char* (*)(void*, int32_t);
    using FreeFn = void (*)(void*);

    struct MonoApi
    {
        ProfilerCreateFn profilerCreate;
        SetJitBeginCallbackFn setJitBeginCallback;
        SetJitDoneCallbackFn setJitDoneCallback;
        SetJitFailedCallbackFn setJitFailedCallback;
        SetMethodFreeCallbackFn setMethodFreeCallback;
        MethodGetTokenFn methodGetToken;
        MethodGetClassFn methodGetClass;
        ClassGetTypeFn classGetType;
        MethodFullNameFn methodFullName;
        FreeFn free;
    };

    // Per-thread compile stack: frames of the compiles that began on this thread and have not ended yet.
    // Nesting is shallow (a compile triggers wrapper and static-constructor compiles); a deeper compile is not tracked.
    struct JitFrame
    {
        void* method;
        int64_t start;    // absolute QPC ticks
        int64_t childTicks; // inclusive ticks of the compiles nested directly inside this one
        uint32_t epoch;   // telemetry session the frame belongs to
    };

    constexpr int32_t MaxFrames = 32;

    struct JitStack
    {
        JitFrame frames[MaxFrames];
        int32_t depth;
    };

    // Result of ending a compile on the thread stack; all zero (found = false) when no frame matched.
    struct JitTiming
    {
        bool found;
        int64_t start; // relative to the telemetry base
        int64_t inclusive;
        int64_t exclusive;
    };

    // Sized so a normal session never reallocates: a Tarkov launch JIT-compiles well under this many methods.
    constexpr std::size_t ReservedMethods = 1u << 16;
    // Drained prefix of the queue is dropped once it is at least this long and half of the vector.
    constexpr std::size_t CompactThreshold = 4096;
    // A raid JIT-compiles tens of thousands of methods, wrappers included.
    constexpr std::size_t ReservedEvents = 1u << 15;
    constexpr std::size_t ReservedNameBytes = 1u << 21;
    constexpr uint32_t NoEvent = 0xFFFFFFFFu;

    // Written once under g_installMutex before the callbacks are registered; read-only afterwards.
    MonoApi g_mono{};
    std::atomic<bool> g_installed{false};
    std::mutex g_installMutex;
    std::string g_lastError;

    std::atomic<bool> g_recording{false};
    std::atomic<int32_t> g_phase{FTJ_PHASE_MENU};
    std::atomic<DWORD> g_mainThreadId{0};
    thread_local bool t_suppressed = false;
    thread_local JitStack t_stack;

    // Guards g_pending, g_pendingHead and g_seen.
    std::mutex g_queueMutex;
    // FIFO: live records are [g_pendingHead, g_pending.size()).
    std::vector<FtjRecord> g_pending;
    std::size_t g_pendingHead = 0;
    // Every method queued so far whose MonoMethod has not been freed; drained methods stay in it so a method is
    // queued at most once per process.
    std::unordered_set<void*> g_seen;

    // Telemetry. g_telemetryOn is written under g_telemetryMutex (start/stop); callbacks read it relaxed to skip
    // work and again under the mutex before appending, so no event is appended once ftj_telemetry_stop returned.
    std::atomic<bool> g_telemetryOn{false};
    std::atomic<int64_t> g_telemetryBase{0};
    std::atomic<uint32_t> g_telemetryEpoch{0};
    std::atomic<int32_t> g_telemetryStage{0};

    // Guards g_events, g_eventPrevious, g_names and g_lastEvent.
    std::mutex g_telemetryMutex;
    std::vector<FtjJitEvent> g_events;
    // Parallel to g_events: index of the previous event of the same MonoMethod, or NoEvent. A method compiled
    // more than once (failed then retried, several domains) must have all of its events marked FREED.
    std::vector<uint32_t> g_eventPrevious;
    std::string g_names;
    // MonoMethod* -> index of its latest event, for events whose method has not been freed.
    std::unordered_map<void*, uint32_t> g_lastEvent;

    int32_t Fail(const std::string& message)
    {
        g_lastError = message;
        return 0;
    }

    template <typename T>
    bool Bind(HMODULE module, const char* name, T& target)
    {
        target = reinterpret_cast<T>(GetProcAddress(module, name));
        if (target != nullptr)
        {
            return true;
        }

        g_lastError = std::string("Installed Mono runtime does not export ") + name;
        return false;
    }

    int64_t QpcNow() noexcept
    {
        LARGE_INTEGER value;
        QueryPerformanceCounter(&value);
        return value.QuadPart;
    }

    void Enqueue(void* method, uint32_t flags) noexcept
    {
        try
        {
            std::lock_guard<std::mutex> lock(g_queueMutex);
            if (!g_seen.insert(method).second)
            {
                return;
            }

            try
            {
                g_pending.push_back(FtjRecord{method, flags, 0});
            }
            catch (...)
            {
                g_seen.erase(method);
            }
        }
        catch (...)
        {
            // Out of memory or a failed lock: this method is simply not recorded.
        }
    }

    // Recorder half of jit_done.
    void Record(void* method) noexcept
    {
        if (!g_recording.load(std::memory_order_relaxed) || t_suppressed || method == nullptr)
        {
            return;
        }

        // Wrappers and dynamic methods have no metadata token; they cannot be prewarmed by handle.
        if (g_mono.methodGetToken(method) == 0)
        {
            return;
        }

        uint32_t flags = 0;
        if (GetCurrentThreadId() == g_mainThreadId.load(std::memory_order_relaxed))
        {
            flags |= FTJ_RECORD_MAIN_THREAD;
        }

        if (g_phase.load(std::memory_order_relaxed) == FTJ_PHASE_RAID)
        {
            flags |= FTJ_RECORD_IN_RAID;
        }

        Enqueue(method, flags);
    }

    // Pops the frame of the compile that ended at endTicks. Frames above it belong to compiles whose end this
    // thread never reported (their callbacks were suppressed or their jit_done was lost); they are dropped.
    // Runs even while telemetry is off so a session that stopped mid-compile leaves no stale frames behind.
    JitTiming EndFrame(void* method, int64_t endTicks) noexcept
    {
        JitTiming timing{};
        JitStack& stack = t_stack;
        if (stack.depth == 0 || method == nullptr)
        {
            return timing;
        }

        int32_t index = stack.depth - 1;
        while (index >= 0 && stack.frames[index].method != method)
        {
            --index;
        }

        if (index < 0)
        {
            return timing;
        }

        const JitFrame frame = stack.frames[index];
        stack.depth = index;
        if (frame.epoch != g_telemetryEpoch.load(std::memory_order_relaxed))
        {
            return timing;
        }

        const int64_t inclusive = std::max<int64_t>(endTicks - frame.start, 0);
        timing.found = true;
        timing.start = frame.start - g_telemetryBase.load(std::memory_order_relaxed);
        timing.inclusive = inclusive;
        timing.exclusive = std::max<int64_t>(inclusive - frame.childTicks, 0);
        if (index > 0)
        {
            stack.frames[index - 1].childTicks += inclusive;
        }

        return timing;
    }

    // Appends under the telemetry mutex; returns without appending when telemetry stopped or memory ran out.
    void AppendEvent(void* method, uint32_t flags, const JitTiming& timing, uint32_t token, const char* name,
                     std::size_t nameLength) noexcept
    {
        try
        {
            std::lock_guard<std::mutex> lock(g_telemetryMutex);
            if (!g_telemetryOn.load(std::memory_order_relaxed) || g_events.size() >= static_cast<std::size_t>(INT32_MAX))
            {
                return;
            }

            const std::size_t eventCount = g_events.size();
            const std::size_t nameBytes = g_names.size();
            const uint32_t index = static_cast<uint32_t>(eventCount);
            try
            {
                uint32_t offset = 0;
                uint32_t length = 0;
                if (nameLength != 0 && nameBytes + nameLength <= UINT32_MAX)
                {
                    offset = static_cast<uint32_t>(nameBytes);
                    length = static_cast<uint32_t>(nameLength);
                    g_names.append(name, nameLength);
                }

                const auto previous = g_lastEvent.find(method);
                FtjJitEvent event{};
                event.method = method;
                event.start = timing.start;
                event.inclusive = timing.inclusive;
                event.exclusive = timing.exclusive;
                event.token = token;
                event.flags = flags;
                event.threadId = static_cast<uint32_t>(GetCurrentThreadId());
                event.stage = g_telemetryStage.load(std::memory_order_relaxed);
                event.nameOffset = offset;
                event.nameLength = length;
                g_events.push_back(event);
                g_eventPrevious.push_back(previous == g_lastEvent.end() ? NoEvent : previous->second);
                g_lastEvent[method] = index;
            }
            catch (...)
            {
                // Roll back so the parallel arrays and the name arena stay consistent; shrinking cannot throw.
                g_events.resize(eventCount);
                g_eventPrevious.resize(eventCount);
                g_names.resize(nameBytes);
            }
        }
        catch (...)
        {
            // A failed lock: the event is dropped.
        }
    }

    // Telemetry half of jit_done / jit_failed. endTicks was taken at callback entry.
    void EndCompile(void* method, bool failed, int64_t endTicks) noexcept
    {
        const JitTiming timing = EndFrame(method, endTicks);
        if (method == nullptr || t_suppressed || !g_telemetryOn.load(std::memory_order_relaxed))
        {
            return;
        }

        uint32_t flags = failed ? FTJ_EVENT_FAILED : 0u;
        if (GetCurrentThreadId() == g_mainThreadId.load(std::memory_order_relaxed))
        {
            flags |= FTJ_EVENT_MAIN_THREAD;
        }

        if (!timing.found)
        {
            flags |= FTJ_EVENT_UNTIMED;
        }

        const uint32_t token = g_mono.methodGetToken(method);
        char* name = g_mono.methodFullName(method, 1);
        AppendEvent(method, flags, timing, token, name, name == nullptr ? 0 : std::strlen(name));
        if (name != nullptr)
        {
            g_mono.free(name);
        }
    }

    void OnJitBegin(void* /*profiler*/, void* method) noexcept
    {
        if (!g_telemetryOn.load(std::memory_order_relaxed) || t_suppressed || method == nullptr)
        {
            return;
        }

        JitStack& stack = t_stack;
        if (stack.depth >= MaxFrames)
        {
            return;
        }

        stack.frames[stack.depth++] = JitFrame{method, QpcNow(), 0, g_telemetryEpoch.load(std::memory_order_relaxed)};
    }

    void OnJitDone(void* /*profiler*/, void* method, void* /*jitInfo*/) noexcept
    {
        const int64_t endTicks = QpcNow();
        Record(method);
        EndCompile(method, false, endTicks);
    }

    void OnJitFailed(void* /*profiler*/, void* method) noexcept
    {
        EndCompile(method, true, QpcNow());
    }

    void OnMethodFree(void* /*profiler*/, void* method) noexcept
    {
        try
        {
            std::lock_guard<std::mutex> lock(g_queueMutex);
            if (g_seen.erase(method) != 0 && g_pendingHead != g_pending.size())
            {
                const auto live = g_pending.begin() + static_cast<std::ptrdiff_t>(g_pendingHead);
                const auto found = std::find_if(live, g_pending.end(), [method](const FtjRecord& record)
                {
                    return record.method == method;
                });
                if (found != g_pending.end())
                {
                    g_pending.erase(found);
                }
            }
        }
        catch (...)
        {
            // The mutex could not be taken (practically unreachable); the removal is skipped.
        }

        try
        {
            std::lock_guard<std::mutex> lock(g_telemetryMutex);
            const auto last = g_lastEvent.find(method);
            if (last == g_lastEvent.end())
            {
                return;
            }

            for (uint32_t index = last->second; index != NoEvent; index = g_eventPrevious[index])
            {
                g_events[index].flags |= FTJ_EVENT_FREED;
            }

            g_lastEvent.erase(last);
        }
        catch (...)
        {
            // As above: the events keep their method pointer without the FREED mark.
        }
    }
}

int32_t ftj_abi_version(void)
{
    return FTJ_ABI_VERSION;
}

int32_t ftj_install(void)
{
    std::lock_guard<std::mutex> lock(g_installMutex);
    if (g_installed.load(std::memory_order_acquire))
    {
        return 1;
    }

    HMODULE mono = GetModuleHandleW(L"mono-2.0-bdwgc.dll");
    if (mono == nullptr)
    {
        mono = GetModuleHandleW(L"mono.dll");
    }

    if (mono == nullptr)
    {
        return Fail("Unity Mono runtime is not loaded");
    }

    MonoApi api{};
    if (!(Bind(mono, "mono_profiler_create", api.profilerCreate) &&
          Bind(mono, "mono_profiler_set_jit_begin_callback", api.setJitBeginCallback) &&
          Bind(mono, "mono_profiler_set_jit_done_callback", api.setJitDoneCallback) &&
          Bind(mono, "mono_profiler_set_jit_failed_callback", api.setJitFailedCallback) &&
          Bind(mono, "mono_profiler_set_method_free_callback", api.setMethodFreeCallback) &&
          Bind(mono, "mono_method_get_token", api.methodGetToken) &&
          Bind(mono, "mono_method_get_class", api.methodGetClass) &&
          Bind(mono, "mono_class_get_type", api.classGetType) &&
          Bind(mono, "mono_method_full_name", api.methodFullName) &&
          Bind(mono, "mono_free", api.free)))
    {
        return 0;
    }

    void* handle = api.profilerCreate(nullptr);
    if (handle == nullptr)
    {
        return Fail("mono_profiler_create returned null");
    }

    try
    {
        std::lock_guard<std::mutex> queueLock(g_queueMutex);
        g_pending.reserve(ReservedMethods);
        g_seen.reserve(ReservedMethods);
    }
    catch (const std::exception& exception)
    {
        return Fail(std::string("Could not reserve the method queue: ") + exception.what());
    }

    g_mono = api;
    api.setJitBeginCallback(handle, &OnJitBegin);
    api.setJitDoneCallback(handle, &OnJitDone);
    api.setJitFailedCallback(handle, &OnJitFailed);
    api.setMethodFreeCallback(handle, &OnMethodFree);
    g_installed.store(true, std::memory_order_release);
    g_lastError.clear();
    return 1;
}

const char* ftj_last_error(void)
{
    return g_lastError.c_str();
}

void ftj_mark_main_thread(void)
{
    g_mainThreadId.store(GetCurrentThreadId(), std::memory_order_relaxed);
}

void ftj_set_recording(int32_t enabled)
{
    g_recording.store(enabled != 0, std::memory_order_relaxed);
}

void ftj_set_phase(int32_t phase)
{
    g_phase.store(phase, std::memory_order_relaxed);
}

void ftj_set_thread_suppressed(int32_t on)
{
    t_suppressed = on != 0;
}

int32_t ftj_drain(FtjRecord* buffer, int32_t capacity)
{
    if (buffer == nullptr || capacity <= 0)
    {
        return 0;
    }

    std::lock_guard<std::mutex> lock(g_queueMutex);
    const std::size_t available = g_pending.size() - g_pendingHead;
    const std::size_t count = std::min(available, static_cast<std::size_t>(capacity));
    if (count == 0)
    {
        return 0;
    }

    std::memcpy(buffer, g_pending.data() + g_pendingHead, count * sizeof(FtjRecord));
    g_pendingHead += count;
    if (g_pendingHead == g_pending.size())
    {
        g_pending.clear();
        g_pendingHead = 0;
    }
    else if (g_pendingHead >= CompactThreshold && g_pendingHead * 2 >= g_pending.size())
    {
        g_pending.erase(g_pending.begin(), g_pending.begin() + static_cast<std::ptrdiff_t>(g_pendingHead));
        g_pendingHead = 0;
    }

    return static_cast<int32_t>(count);
}

void* ftj_method_declaring_type(void* method)
{
    if (method == nullptr || !g_installed.load(std::memory_order_acquire))
    {
        return nullptr;
    }

    void* klass = g_mono.methodGetClass(method);
    return klass == nullptr ? nullptr : g_mono.classGetType(klass);
}

int32_t ftj_telemetry_start(void)
{
    std::lock_guard<std::mutex> lock(g_telemetryMutex);
    g_events.clear();
    g_eventPrevious.clear();
    g_names.clear();
    g_lastEvent.clear();
    try
    {
        g_events.reserve(ReservedEvents);
        g_eventPrevious.reserve(ReservedEvents);
        g_names.reserve(ReservedNameBytes);
        g_lastEvent.reserve(ReservedEvents);
    }
    catch (...)
    {
        // Only a head start: appends grow the storage and drop an event when they cannot.
    }

    g_telemetryBase.store(QpcNow(), std::memory_order_relaxed);
    g_telemetryStage.store(0, std::memory_order_relaxed);
    // Frames pushed under an earlier session are ignored by EndFrame through the epoch.
    g_telemetryEpoch.fetch_add(1, std::memory_order_relaxed);
    g_telemetryOn.store(true, std::memory_order_relaxed);
    return 1;
}

void ftj_telemetry_stop(void)
{
    std::lock_guard<std::mutex> lock(g_telemetryMutex);
    g_telemetryOn.store(false, std::memory_order_relaxed);
}

void ftj_telemetry_set_stage(int32_t stage)
{
    g_telemetryStage.store(stage, std::memory_order_relaxed);
}

int32_t ftj_telemetry_count(void)
{
    std::lock_guard<std::mutex> lock(g_telemetryMutex);
    return static_cast<int32_t>(g_events.size());
}

int32_t ftj_telemetry_copy(FtjJitEvent* buffer, int32_t first, int32_t capacity)
{
    if (buffer == nullptr || first < 0 || capacity <= 0)
    {
        return 0;
    }

    std::lock_guard<std::mutex> lock(g_telemetryMutex);
    const std::size_t begin = static_cast<std::size_t>(first);
    if (begin >= g_events.size())
    {
        return 0;
    }

    const std::size_t count = std::min(g_events.size() - begin, static_cast<std::size_t>(capacity));
    std::memcpy(buffer, g_events.data() + begin, count * sizeof(FtjJitEvent));
    return static_cast<int32_t>(count);
}

const char* ftj_telemetry_names(void)
{
    // Not locked: the contract is to read the arena only after ftj_telemetry_stop, when it no longer changes.
    return g_names.c_str();
}

int64_t ftj_telemetry_frequency(void)
{
    LARGE_INTEGER value;
    QueryPerformanceFrequency(&value);
    return value.QuadPart;
}

int64_t ftj_telemetry_now(void)
{
    return QpcNow() - g_telemetryBase.load(std::memory_order_relaxed);
}

void ftj_telemetry_clear(void)
{
    std::lock_guard<std::mutex> lock(g_telemetryMutex);
    std::vector<FtjJitEvent>().swap(g_events);
    std::vector<uint32_t>().swap(g_eventPrevious);
    std::string().swap(g_names);
    std::unordered_map<void*, uint32_t>().swap(g_lastEvent);
}
