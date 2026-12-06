using System;
using System.Runtime.InteropServices;

namespace FuckThisJIT;

/// <summary>
/// One JIT compile reported by the raid telemetry of FuckThisJIT.Native (ABI version 2): 56 bytes, layout identical to the
/// C <c>FtjJitEvent</c> in <c>native/include/ftj_api.h</c>.
/// </summary>
#pragma warning disable 0649
[StructLayout(LayoutKind.Sequential)]
internal struct FtjJitEvent
{
    /// <summary>Flag: compiled on the thread marked by <c>ftj_mark_main_thread</c>.</summary>
    internal const uint MainThread = 0x1;

    /// <summary>Flag: the compile ended in <c>jit_failed</c> instead of <c>jit_done</c>.</summary>
    internal const uint Failed = 0x2;

    /// <summary>Flag: <c>method_free</c> fired for the <c>MonoMethod</c> after the event; <see cref="Method"/> must not be dereferenced.</summary>
    internal const uint Freed = 0x4;

    /// <summary>Flag: no matching <c>jit_begin</c> on the thread (stack overflow or started mid-compile); the times are 0.</summary>
    internal const uint Untimed = 0x8;

    /// <summary>The <c>MonoMethod*</c>; valid only while <see cref="Freed"/> is clear.</summary>
    internal IntPtr Method;

    /// <summary>QPC ticks at <c>jit_begin</c>, relative to <c>ftj_telemetry_start</c>.</summary>
    internal long Start;

    /// <summary>QPC ticks from <c>jit_begin</c> to <c>jit_done</c>/<c>jit_failed</c>.</summary>
    internal long Inclusive;

    /// <summary><see cref="Inclusive"/> minus the inclusive time of compiles nested inside it on the same thread.</summary>
    internal long Exclusive;

    /// <summary><c>mono_method_get_token</c>; 0 for wrappers and dynamic methods.</summary>
    internal uint Token;

    /// <summary>Combination of the flag constants.</summary>
    internal uint Flags;

    /// <summary><c>GetCurrentThreadId()</c> of the compiling thread.</summary>
    internal uint ThreadId;

    /// <summary>Value last passed to <c>ftj_telemetry_set_stage</c> when the compile ended.</summary>
    internal int Stage;

    /// <summary>Byte offset of the UTF-8 name in the arena returned by <c>ftj_telemetry_names</c>.</summary>
    internal uint NameOffset;

    /// <summary>Name length in bytes without terminator; 0 when no name was available.</summary>
    internal uint NameLength;
}
#pragma warning restore 0649
