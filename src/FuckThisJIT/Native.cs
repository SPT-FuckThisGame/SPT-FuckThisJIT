using System;
using System.IO;
using System.Runtime.InteropServices;

namespace FuckThisJIT;

/// <summary>
/// P/Invoke surface of <c>FuckThisJIT.Native.dll</c>, ABI version <see cref="ExpectedAbiVersion"/>
/// (<c>native/include/ftj_api.h</c>). <see cref="Load"/> must succeed before any other member is used.
/// </summary>
internal static class Native
{
    /// <summary>ABI version this build of the plugin speaks (<c>FTJ_ABI_VERSION</c>).</summary>
    internal const int ExpectedAbiVersion = 2;

    private const string Library = "FuckThisJIT.Native";

    /// <summary>
    /// Loads the DLL from the plugin folder by full path, checks its ABI version, installs the Mono profiler hooks and marks
    /// the calling thread as the main thread. The later by-name DllImports bind to the module loaded here.
    /// </summary>
    /// <exception cref="FileNotFoundException">The DLL is not in the plugin folder.</exception>
    /// <exception cref="InvalidOperationException">The library cannot be loaded, the ABI version differs, or the native install failed.</exception>
    internal static void Load()
    {
        var path = Path.Combine(ModPaths.PluginDir, Library + ".dll");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Native library not found.", path);
        }

        if (LoadLibraryW(path) == IntPtr.Zero)
        {
            throw new InvalidOperationException("LoadLibrary failed for '" + path + "' (Win32 error " + Marshal.GetLastWin32Error() + ").");
        }

        var version = ftj_abi_version();
        if (version != ExpectedAbiVersion)
        {
            throw new InvalidOperationException("Native ABI version " + version + " does not match plugin ABI version " + ExpectedAbiVersion + ".");
        }

        if (ftj_install() != 1)
        {
            throw new InvalidOperationException("Native install failed: " + Marshal.PtrToStringUTF8(ftj_last_error()));
        }

        ftj_mark_main_thread();
    }

    /// <summary>Switches recording of compiled methods on or off.</summary>
    internal static void SetRecording(bool enabled) => ftj_set_recording(enabled ? 1 : 0);

    /// <summary>Tells the native side which phase new records are stamped with.</summary>
    internal static void SetPhase(RaidPhase phase) => ftj_set_phase(phase == RaidPhase.Raid ? 1 : 0);

    /// <summary>While on, compiles on the calling thread are not recorded.</summary>
    internal static void SetThreadSuppressed(bool suppressed) => ftj_set_thread_suppressed(suppressed ? 1 : 0);

    /// <summary>Moves up to <paramref name="capacity"/> pending records into <paramref name="buffer"/>; returns the count.</summary>
    internal static int Drain(FtjRecord[] buffer, int capacity) => ftj_drain(buffer, capacity);

    /// <summary>The <c>MonoType*</c> of the method's declaring class, usable as a <see cref="RuntimeTypeHandle"/> value.</summary>
    internal static IntPtr MethodDeclaringType(IntPtr method) => ftj_method_declaring_type(method);

    /// <summary>Clears the telemetry buffers, takes the time base, sets stage 0 and starts collecting every JIT compile.</summary>
    /// <exception cref="InvalidOperationException">The native side refused to start.</exception>
    internal static void TelemetryStart()
    {
        if (ftj_telemetry_start() != 1)
        {
            throw new InvalidOperationException("ftj_telemetry_start failed.");
        }
    }

    /// <summary>Stops collecting; no event is appended after this returns.</summary>
    internal static void TelemetryStop() => ftj_telemetry_stop();

    /// <summary>Stage stamped into events whose compile ends afterwards (0 = loading, 1 = gameplay, 2 = ending).</summary>
    internal static void TelemetrySetStage(int stage) => ftj_telemetry_set_stage(stage);

    /// <summary>Number of events collected since the last start.</summary>
    internal static int TelemetryCount() => ftj_telemetry_count();

    /// <summary>Copies events [<paramref name="first"/>, <paramref name="first"/> + <paramref name="capacity"/>) into <paramref name="buffer"/>; returns how many were written.</summary>
    internal static int TelemetryCopy(FtjJitEvent[] buffer, int first, int capacity) => ftj_telemetry_copy(buffer, first, capacity);

    /// <summary>Base of the UTF-8 name arena; valid until the next start or clear. Read only after <see cref="TelemetryStop"/>.</summary>
    internal static IntPtr TelemetryNames() => ftj_telemetry_names();

    /// <summary>QPC ticks per second.</summary>
    internal static long TelemetryFrequency() => ftj_telemetry_frequency();

    /// <summary>Current QPC ticks relative to the last <see cref="TelemetryStart"/>.</summary>
    internal static long TelemetryNow() => ftj_telemetry_now();

    /// <summary>Frees the event and name storage.</summary>
    internal static void TelemetryClear() => ftj_telemetry_clear();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ftj_abi_version();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ftj_install();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ftj_last_error();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ftj_mark_main_thread();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ftj_set_recording(int enabled);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ftj_set_phase(int phase);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ftj_set_thread_suppressed(int on);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ftj_drain([In, Out] FtjRecord[] buffer, int capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ftj_method_declaring_type(IntPtr method);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ftj_telemetry_start();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ftj_telemetry_stop();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ftj_telemetry_set_stage(int stage);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ftj_telemetry_count();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ftj_telemetry_copy([Out] FtjJitEvent[] buffer, int first, int capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ftj_telemetry_names();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern long ftj_telemetry_frequency();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern long ftj_telemetry_now();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void ftj_telemetry_clear();
}
