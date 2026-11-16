using System;
using System.Runtime.InteropServices;

namespace FuckThisJIT;

/// <summary>
/// One compiled method reported by FuckThisJIT.Native (ABI version 1): 16 bytes, layout identical to the C
/// <c>FtjRecord</c> in <c>native/include/ftj_api.h</c>.
/// </summary>
#pragma warning disable 0649
[StructLayout(LayoutKind.Sequential)]
internal struct FtjRecord
{
    /// <summary>Flag: compiled on the thread marked by <c>ftj_mark_main_thread</c>.</summary>
    internal const uint MainThread = 0x1;

    /// <summary>Flag: the phase was RAID when the compile finished.</summary>
    internal const uint InRaid = 0x2;

    /// <summary>The <c>MonoMethod*</c>, valid at drain time.</summary>
    internal IntPtr Method;

    /// <summary>Combination of <see cref="MainThread"/> and <see cref="InRaid"/>.</summary>
    internal uint Flags;

    /// <summary>Reserved by the ABI.</summary>
    internal uint Reserved;

    /// <summary>Prewarm tier: 0 when compiled on the main thread during a raid, otherwise 1.</summary>
    internal readonly int Tier => (Flags & (MainThread | InRaid)) == (MainThread | InRaid) ? 0 : 1;
}
#pragma warning restore 0649
