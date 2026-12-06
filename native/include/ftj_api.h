#ifndef FTJ_API_H
#define FTJ_API_H

/*
 * FuckThisJIT.Native public C ABI (version 2).
 *
 * Two independent features share the Mono profiler callbacks:
 *  - the recorder: records which methods the Unity Mono JIT compiles after recording is switched on and hands
 *    them to the managed plugin (ftj_set_recording, ftj_drain);
 *  - JIT telemetry: while switched on (ftj_telemetry_start), records every compile on every thread, including
 *    wrappers and dynamic methods, with start time, inclusive and exclusive time and the Mono full name
 *    (ftj_telemetry_*). It is independent of the recorder: no de-duplication, no queue, not gated by
 *    ftj_set_recording.
 *
 * The managed side loads the DLL by full path, checks ftj_abi_version(), then binds the exports by name
 * through DllImport("FuckThisJIT.Native").
 *
 * Threading: every export may be called from any thread. The Mono callbacks run on whichever thread compiles
 * the method. Threads with ftj_set_thread_suppressed(1) are ignored by both features.
 */

#include <stdint.h>

#define FTJ_ABI_VERSION 2

#ifdef __cplusplus
#define FTJ_EXTERN extern "C"
#else
#define FTJ_EXTERN
#endif

#ifdef FTJ_EXPORTS
#define FTJ_API FTJ_EXTERN __declspec(dllexport)
#else
#define FTJ_API FTJ_EXTERN __declspec(dllimport)
#endif

/* FtjRecord.flags */
#define FTJ_RECORD_MAIN_THREAD 0x1u /* compiled on the thread marked by ftj_mark_main_thread */
#define FTJ_RECORD_IN_RAID     0x2u /* the phase was FTJ_PHASE_RAID at jit_done */

#define FTJ_PHASE_MENU 0
#define FTJ_PHASE_RAID 1

typedef struct FtjRecord
{
    void* method; /* MonoMethod*, live at drain time */
    uint32_t flags;
    uint32_t reserved;
} FtjRecord;

#ifdef __cplusplus
static_assert(sizeof(FtjRecord) == 16, "FtjRecord must be 16 bytes");
#else
_Static_assert(sizeof(FtjRecord) == 16, "FtjRecord must be 16 bytes");
#endif

/* Returns FTJ_ABI_VERSION. */
FTJ_API int32_t ftj_abi_version(void);

/*
 * Binds the Mono exports of the already loaded mono-2.0-bdwgc.dll, creates a Mono profiler and registers the
 * jit_begin, jit_done, jit_failed and method_free callbacks. Idempotent. Returns 1 on success, 0 on failure
 * (see ftj_last_error).
 */
FTJ_API int32_t ftj_install(void);

/* UTF-8 text of the last failure; valid until the next failing call. Empty when nothing failed. */
FTJ_API const char* ftj_last_error(void);

/* Stores the calling OS thread as the main thread for FTJ_RECORD_MAIN_THREAD. */
FTJ_API void ftj_mark_main_thread(void);

/* 0 = callbacks ignore all events (default), non-zero = record. */
FTJ_API void ftj_set_recording(int32_t enabled);

/* FTJ_PHASE_MENU or FTJ_PHASE_RAID; stamped into the flags of every record at jit_done. */
FTJ_API void ftj_set_phase(int32_t phase);

/* While on, compiles on the calling thread are ignored (used by the prewarmer). */
FTJ_API void ftj_set_thread_suppressed(int32_t on);

/*
 * Moves up to capacity pending records into buffer, oldest first, and returns how many were written.
 * A method is queued at most once per process. Pointers are live at drain time: method_free removes a
 * method from the pending queue.
 */
FTJ_API int32_t ftj_drain(FtjRecord* buffer, int32_t capacity);

/* MonoType* of the method's declaring class (the RuntimeTypeHandle value), or NULL. */
FTJ_API void* ftj_method_declaring_type(void* method);

/* FtjJitEvent.flags */
#define FTJ_EVENT_MAIN_THREAD 0x1u /* compiled on the thread marked by ftj_mark_main_thread */
#define FTJ_EVENT_FAILED      0x2u /* ended in jit_failed instead of jit_done */
#define FTJ_EVENT_FREED       0x4u /* method_free fired for this MonoMethod after the event: never dereference `method` */
#define FTJ_EVENT_UNTIMED     0x8u /* no matching jit_begin on this thread (stack overflow or started mid-compile): times are 0 */

typedef struct FtjJitEvent
{
    void* method;        /* MonoMethod*; valid only while FTJ_EVENT_FREED is clear */
    int64_t start;       /* QPC ticks at jit_begin, relative to the ftj_telemetry_start call */
    int64_t inclusive;   /* QPC ticks from jit_begin to jit_done/jit_failed */
    int64_t exclusive;   /* inclusive minus the inclusive time of compiles nested inside it on the same thread */
    uint32_t token;      /* mono_method_get_token; 0 for wrappers and dynamic methods */
    uint32_t flags;      /* FTJ_EVENT_* */
    uint32_t threadId;   /* GetCurrentThreadId() of the compiling thread */
    int32_t stage;       /* value last passed to ftj_telemetry_set_stage when the compile ended */
    uint32_t nameOffset; /* byte offset of the UTF-8 name in ftj_telemetry_names() */
    uint32_t nameLength; /* name length in bytes, no terminator; 0 when no name was available */
} FtjJitEvent;

#ifdef __cplusplus
static_assert(sizeof(FtjJitEvent) == 56, "FtjJitEvent must be 56 bytes");
#else
_Static_assert(sizeof(FtjJitEvent) == 56, "FtjJitEvent must be 56 bytes");
#endif

/*
 * JIT telemetry. Events are appended in the order the compiles end (jit_done / jit_failed), under a mutex that
 * is separate from the recorder's. Every compile is an event (no de-duplication). An event's name is the Mono
 * full name with signature, taken in the callback with mono_method_full_name (the same call Mono's own log
 * profiler makes at that point). An allocation failure drops the event; nothing here throws.
 */

/* Clears all events and names, takes the QPC base, sets stage 0 and starts collecting. Returns 1. */
FTJ_API int32_t ftj_telemetry_start(void);

/* Stops collecting. When it returns, no further event is appended (callbacks append under the telemetry mutex). */
FTJ_API void ftj_telemetry_stop(void);

/* Stamped into events whose compile ends afterwards. Managed uses 0 = loading, 1 = gameplay, 2 = ending. */
FTJ_API void ftj_telemetry_set_stage(int32_t stage);

/* Number of events collected since the last start. */
FTJ_API int32_t ftj_telemetry_count(void);

/* Copies events [first, first + capacity) into buffer; returns how many were written. */
FTJ_API int32_t ftj_telemetry_copy(FtjJitEvent* buffer, int32_t first, int32_t capacity);

/* Base of the UTF-8 name arena; valid until the next ftj_telemetry_start or ftj_telemetry_clear. Read only after stop. */
FTJ_API const char* ftj_telemetry_names(void);

/* QueryPerformanceFrequency. */
FTJ_API int64_t ftj_telemetry_frequency(void);

/* Current QPC ticks relative to the last ftj_telemetry_start. */
FTJ_API int64_t ftj_telemetry_now(void);

/* Frees event and name storage (call after the report is written). */
FTJ_API void ftj_telemetry_clear(void);

#endif
