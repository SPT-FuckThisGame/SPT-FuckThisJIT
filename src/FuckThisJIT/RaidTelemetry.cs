using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Comfort.Common;
using EFT;

namespace FuckThisJIT;

/// <summary>
/// One raid's JIT telemetry: starts the native collection when raid loading begins, follows the raid stage per frame, and
/// at the end turns the native events into <c>compiles.tsv</c> and <c>summary.txt</c>. Main thread only; owned by
/// <see cref="JitSession"/>.
/// </summary>
internal sealed class RaidTelemetry
{
    private readonly MethodStore _store;
    private readonly ReflectionKeys _keys;
    private readonly RaidRunInfo _info = new();
    private bool _running;
    private int _stage;
    private double _ticksPerMs = 1d;

    internal RaidTelemetry(MethodStore store, ReflectionKeys keys)
    {
        _store = store;
        _keys = keys;
    }

    /// <summary>True from <see cref="Start"/> until <see cref="Finish"/> or <see cref="Discard"/>.</summary>
    internal bool Running => _running;

    /// <summary>Snapshots the prewarm and store state, then starts collecting every JIT compile in the process.</summary>
    /// <exception cref="InvalidOperationException">The native side refused to start.</exception>
    internal void Start(Prewarmer prewarmer)
    {
        _info.PluginVersion = PluginInfo.Version;
        _info.StartedAt = DateTime.Now;
        _info.GameplayStartMs = -1;
        _info.EndingStartMs = -1;
        _info.PrewarmStarted = prewarmer.Started;
        _info.PrewarmDone = prewarmer.Done;
        _info.PrewarmTotal = prewarmer.Total;
        _info.PrewarmCompiled = prewarmer.Compiled;
        _info.PrewarmSkipped = prewarmer.Skipped;
        _info.StoredMethods = _store.Count;

        Native.TelemetryStart();
        _ticksPerMs = Math.Max(Native.TelemetryFrequency(), 1L) / 1000d;
        _stage = RaidSummary.StageLoading;
        _running = true;
    }

    /// <summary>
    /// Advances the stage from the game state: gameplay while the singleton <see cref="AbstractGame"/> is a started local game,
    /// ending once it no longer is. Allocation-free; call once per frame.
    /// </summary>
    internal void PollStage()
    {
        if (!_running || _stage == RaidSummary.StageEnding)
        {
            return;
        }

        var playing = IsGameplay();
        if (_stage == RaidSummary.StageLoading && playing)
        {
            _info.GameplayStartMs = Advance(RaidSummary.StageGameplay);
        }
        else if (_stage == RaidSummary.StageGameplay && !playing)
        {
            _info.EndingStartMs = Advance(RaidSummary.StageEnding);
        }
    }

    /// <summary>
    /// Stops the collection and writes the report. Runs under thread suppression so the work is not recorded. An error while
    /// building or writing is logged once and costs only this raid's report.
    /// </summary>
    /// <param name="endedBy">What ended the raid, printed in the summary.</param>
    internal void Finish(string endedBy)
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        Native.SetThreadSuppressed(true);
        try
        {
            var endMs = Native.TelemetryNow() / _ticksPerMs;
            Native.TelemetryStop();
            _info.DurationMs = endMs;
            _info.EndedBy = endedBy;

            var compiles = ReadCompiles();
            var folder = ModPaths.NewRun(ModPaths.Captures, "raid");
            WriteFile(Path.Combine(folder, "compiles.tsv"), writer => RaidReportWriter.WriteCompiles(writer, compiles));
            WriteFile(Path.Combine(folder, "summary.txt"), writer => RaidReportWriter.WriteSummary(writer, _info, compiles));

            Plugin.Log.LogInfo("Raid JIT report: " + compiles.Count + " compile(s), main-thread exclusive "
                + (RaidSummary.MainThreadExclusiveUs(compiles, RaidSummary.StageGameplay) / 1000d).ToString("F1", CultureInfo.InvariantCulture) + " ms in gameplay, "
                + (RaidSummary.MainThreadExclusiveUs(compiles, -1) / 1000d).ToString("F1", CultureInfo.InvariantCulture) + " ms total; written to " + folder);
        }
        catch (Exception exception)
        {
            Plugin.Log.LogError("Writing the raid JIT report failed; this raid's telemetry is discarded: " + exception);
        }
        finally
        {
            Native.TelemetryClear();
            Native.SetThreadSuppressed(false);
        }
    }

    /// <summary>Stops the collection without a report (the session faulted).</summary>
    internal void Discard()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        Native.TelemetryStop();
        Native.TelemetryClear();
    }

    private static bool IsGameplay()
    {
        if (!Singleton<AbstractGame>.Instantiated)
        {
            return false;
        }

        var game = Singleton<AbstractGame>.Instance;
        return game.Status == GameStatus.Started && game is BaseLocalGame<EftGamePlayerOwner>;
    }

    private double Advance(int stage)
    {
        _stage = stage;
        Native.TelemetrySetStage(stage);
        return Native.TelemetryNow() / _ticksPerMs;
    }

    private List<JitCompile> ReadCompiles()
    {
        var count = Native.TelemetryCount();
        var events = new FtjJitEvent[count];
        var copied = count > 0 ? Native.TelemetryCopy(events, 0, count) : 0;
        var names = Native.TelemetryNames();

        var compiles = new List<JitCompile>(copied);
        for (var i = 0; i < copied; i++)
        {
            compiles.Add(Build(events[i], names));
        }

        return compiles;
    }

    private JitCompile Build(in FtjJitEvent e, IntPtr names)
    {
        var name = e.NameLength == 0 || names == IntPtr.Zero
            ? string.Empty
            : Marshal.PtrToStringUTF8(IntPtr.Add(names, (int)e.NameOffset), (int)e.NameLength);

        var cache = JitCompile.NotApplicable;
        var key = string.Empty;
        if ((e.Flags & FtjJitEvent.Failed) != 0)
        {
            cache = JitCompile.Failed;
        }
        else if (e.Token != 0)
        {
            cache = (e.Flags & FtjJitEvent.Freed) != 0 ? JitCompile.Freed : ResolveCache(e.Method, out key);
        }

        return new JitCompile
        {
            StartMs = e.Start / _ticksPerMs,
            Stage = e.Stage,
            MainThread = (e.Flags & FtjJitEvent.MainThread) != 0,
            ThreadId = e.ThreadId,
            InclusiveUs = (long)Math.Round(e.Inclusive / _ticksPerMs * 1000d),
            ExclusiveUs = (long)Math.Round(e.Exclusive / _ticksPerMs * 1000d),
            Category = JitCategory.Parse(name, e.Token),
            CacheStatus = cache,
            Token = e.Token,
            Name = name,
            Key = key,
        };
    }

    /// <summary>Looks the method up in the store, which is unchanged since the raid started because nothing drains in a raid.</summary>
    private string ResolveCache(IntPtr method, out string key)
    {
        try
        {
            key = _keys.KeyOf(NativeMethodResolver.Resolve(method)).ToString();
        }
        catch (Exception exception) when (exception is NotSupportedException or ArgumentException)
        {
            key = string.Empty;
            return JitCompile.Unkeyable;
        }

        if (!_store.TryGet(key, out var entry))
        {
            return JitCompile.New;
        }

        return entry.Quarantined ? JitCompile.CachedQuarantined : JitCompile.Cached;
    }

    private static void WriteFile(string path, Action<TextWriter> write)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.NewLine = "\n";
        write(writer);
    }
}
