#ifndef FTJ_API_H
#define FTJ_API_H

/*
 * FuckThisJIT.Native public C ABI.
 *
 * Records which methods the Unity Mono JIT compiles after recording is switched on, and hands them to the
 * managed plugin. The managed side loads the DLL by full path, checks ftj_abi_version(), then binds the
 * exports by name through DllImport("FuckThisJIT.Native").
 *
 * Threading: every export may be called from any thread. The Mono callbacks run on whichever thread compiles
 * the method.
 */

#include <stdint.h>

#define FTJ_ABI_VERSION 1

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
 * jit_done and method_free callbacks. Idempotent. Returns 1 on success, 0 on failure (see ftj_last_error).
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

#endif
