// FuckThisJIT.Native: records which methods the Unity Mono JIT compiles. See include/ftj_api.h for the ABI.
//
// Mono calls jit_done on the compiling thread while it may hold runtime locks, so the callbacks take only this
// library's mutex, never call back into Mono beyond mono_method_get_token, and never do I/O or name resolution.

#include "ftj_api.h"

#include <Windows.h>

#include <algorithm>
#include <atomic>
#include <cstddef>
#include <cstring>
#include <exception>
#include <mutex>
#include <string>
#include <unordered_set>
#include <vector>

namespace
{
    using ProfilerCreateFn = void* (*)(void*);
    using JitDoneCallback = void (*)(void*, void*, void*);
    using MethodFreeCallback = void (*)(void*, void*);
    using SetJitDoneCallbackFn = void (*)(void*, JitDoneCallback);
    using SetMethodFreeCallbackFn = void (*)(void*, MethodFreeCallback);
    using MethodGetTokenFn = uint32_t (*)(void*);
    using MethodGetClassFn = void* (*)(void*);
    using ClassGetTypeFn = void* (*)(void*);

    struct MonoApi
    {
        ProfilerCreateFn profilerCreate;
        SetJitDoneCallbackFn setJitDoneCallback;
        SetMethodFreeCallbackFn setMethodFreeCallback;
        MethodGetTokenFn methodGetToken;
        MethodGetClassFn methodGetClass;
        ClassGetTypeFn classGetType;
    };

    // Sized so a normal session never reallocates: a Tarkov launch JIT-compiles well under this many methods.
    constexpr std::size_t ReservedMethods = 1u << 16;
    // Drained prefix of the queue is dropped once it is at least this long and half of the vector.
    constexpr std::size_t CompactThreshold = 4096;

    // Written once under g_installMutex before the callbacks are registered; read-only afterwards.
    MonoApi g_mono{};
    std::atomic<bool> g_installed{false};
    std::mutex g_installMutex;
    std::string g_lastError;

    std::atomic<bool> g_recording{false};
    std::atomic<int32_t> g_phase{FTJ_PHASE_MENU};
    std::atomic<DWORD> g_mainThreadId{0};
    thread_local bool t_suppressed = false;

    // Guards g_pending, g_pendingHead and g_seen.
    std::mutex g_queueMutex;
    // FIFO: live records are [g_pendingHead, g_pending.size()).
    std::vector<FtjRecord> g_pending;
    std::size_t g_pendingHead = 0;
    // Every method queued so far whose MonoMethod has not been freed; drained methods stay in it so a method is
    // queued at most once per process.
    std::unordered_set<void*> g_seen;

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

    void OnJitDone(void* /*profiler*/, void* method, void* /*jitInfo*/) noexcept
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

    void OnMethodFree(void* /*profiler*/, void* method) noexcept
    {
        try
        {
            std::lock_guard<std::mutex> lock(g_queueMutex);
            if (g_seen.erase(method) == 0 || g_pendingHead == g_pending.size())
            {
                return;
            }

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
        catch (...)
        {
            // The mutex could not be taken (practically unreachable); the removal is skipped.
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
          Bind(mono, "mono_profiler_set_jit_done_callback", api.setJitDoneCallback) &&
          Bind(mono, "mono_profiler_set_method_free_callback", api.setMethodFreeCallback) &&
          Bind(mono, "mono_method_get_token", api.methodGetToken) &&
          Bind(mono, "mono_method_get_class", api.methodGetClass) &&
          Bind(mono, "mono_class_get_type", api.classGetType)))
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
    api.setJitDoneCallback(handle, &OnJitDone);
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
