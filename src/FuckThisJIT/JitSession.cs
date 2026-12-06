using System;
using System.Diagnostics;
using System.IO;
using BepInEx.Bootstrap;
using UnityEngine;

namespace FuckThisJIT;

/// <summary>
/// Owns the menu/raid phase, the method store and the per-frame work of the recorder and prewarmer. Everything runs on the
/// Unity main thread: lifecycle events from the Harmony hooks, <see cref="Update"/> and <see cref="OnGUI"/> from the plugin.
/// </summary>
internal sealed class JitSession
{
    /// <summary>Plugin GUID of Fika's headless client; its presence marks a headless host.</summary>
    private const string FikaHeadlessGuid = "com.fika.headless";

    /// <summary>Share of the frame budget the recorder may use; the prewarmer gets the whole budget, so it uses the rest.</summary>
    private const double RecorderShare = 0.5;

    private const double SaveIntervalSeconds = 10d;

    private static readonly string CachePath = Path.Combine(ModPaths.Root, ModPaths.Cache, "methods.tsv");

    private readonly MethodStore _store;
    private readonly ReflectionKeys _keys = new();
    private readonly Recorder _recorder;
    private readonly Prewarmer _prewarmer;
    private readonly RaidTelemetry _raidTelemetry;
    private readonly CounterOverlay _overlay = new();
    private RaidPhase _phase = RaidPhase.Startup;
    private bool _armed;
    private bool _recordingOn;
    private bool _headless;
    private long _lastSaveTicks;
    private bool _saveFailureLogged;
    private bool _faulted;

    private JitSession(MethodStore store)
    {
        _store = store;
        _recorder = new Recorder(store, _keys);
        _prewarmer = new Prewarmer(store, _keys);
        _raidTelemetry = new RaidTelemetry(store, _keys);
    }

    /// <summary>Number of methods in the cache at start.</summary>
    internal int CachedMethods => _store.Count;

    /// <summary>
    /// Loads the native library, verifies the handle round trip and reads the cache. Throws when any of that fails, so the
    /// plugin's feature start leaves the whole mod off with one error.
    /// </summary>
    internal static JitSession Create()
    {
        Native.Load();
        NativeMethodResolver.SelfTest();

        var session = new JitSession(MethodStoreFile.Load(CachePath, out var malformed));
        if (malformed > 0)
        {
            Plugin.Log.LogWarning("Dropped " + malformed + " malformed line(s) from the method cache; they are removed at the next save.");
        }

        return session;
    }

    #region Lifecycle events

    /// <summary>The main menu is shown (first launch or return from a raid): enter the menu phase and, the first time, arm recording and the prewarm pass.</summary>
    internal void OnMenuReached()
    {
        // The report is built before the recorder drains this raid's records, so the store still holds what the raid started with.
        _raidTelemetry.Finish("main menu");
        var first = !_armed;
        _armed = true;
        _phase = RaidPhase.Menu;
        Native.SetPhase(RaidPhase.Menu);
        if (first)
        {
            _headless = Application.isBatchMode || Chainloader.PluginInfos.ContainsKey(FikaHeadlessGuid);
            Plugin.LogDebug("First main menu reached" + (_headless ? " (headless)" : string.Empty) + "; recording is armed.");
        }
        else
        {
            Plugin.LogDebug("Back in the menu.");
        }

        ApplyRecording();
    }

    /// <summary>Raid loading starts: enter the raid phase and persist what was learned in the menu.</summary>
    internal void OnRaidStarting()
    {
        if (_phase == RaidPhase.Raid)
        {
            return;
        }

        var fromMenu = _phase == RaidPhase.Menu;
        _phase = RaidPhase.Raid;
        Native.SetPhase(RaidPhase.Raid);
        Plugin.LogDebug("Raid loading started; prewarming and draining paused.");
        Save(force: true);

        // Only the real menu-to-raid transition counts: a raid entered from the startup phase has no armed session around it.
        if (fromMenu && Settings.RaidReport.Value)
        {
            _raidTelemetry.Start(_prewarmer);
            Plugin.LogDebug("Raid JIT telemetry started.");
        }
    }

    #endregion

    #region Frame work

    /// <summary>Per-frame work, called from the plugin's Update.</summary>
    internal void Update()
    {
        if (_faulted)
        {
            return;
        }

        try
        {
            ApplyRecording();
            _raidTelemetry.PollStage();
            if (_phase != RaidPhase.Menu)
            {
                return;
            }

            var prewarm = Settings.Enabled.Value;
            var record = Settings.Record.Value;
            if (prewarm && !_prewarmer.Started)
            {
                BeginPass();
            }

            var prewarmActive = prewarm && _prewarmer.Active;
            if (record || prewarmActive)
            {
                RunSlice(record, prewarmActive);
            }

            Save(force: false);
        }
        catch (Exception exception)
        {
            Fault(exception);
        }
    }

    /// <summary>Draws the progress counter, called from the plugin's OnGUI.</summary>
    internal void OnGUI()
    {
        if (_faulted)
        {
            return;
        }

        var wanted = Settings.ShowCounter.Value && Settings.Enabled.Value && !_headless
            && _phase == RaidPhase.Menu && _prewarmer.Active;
        _overlay.OnGUI(wanted, _prewarmer.Done, _prewarmer.Total);
    }

    /// <summary>Application quit: resolve whatever the native side still holds and write the cache.</summary>
    internal void Quit()
    {
        if (_faulted)
        {
            return;
        }

        try
        {
            _raidTelemetry.Finish("application quit");
            if (_recordingOn)
            {
                Native.SetThreadSuppressed(true);
                _recorder.Flush();
            }

            Save(force: true);
        }
        catch (Exception exception)
        {
            Fault(exception);
        }
    }

    private void RunSlice(bool record, bool prewarmActive)
    {
        var slice = TimeSlice.Start(Settings.FrameBudgetMs.Value);

        // Our own resolving and compiling must not show up as recorded methods.
        Native.SetThreadSuppressed(true);
        try
        {
            if (record)
            {
                _recorder.Step(slice.Portion(RecorderShare));
            }

            if (prewarmActive && _prewarmer.Step(slice))
            {
                LogPassSummary();
                Save(force: true);
            }
        }
        finally
        {
            Native.SetThreadSuppressed(false);
        }
    }

    private void BeginPass()
    {
        _prewarmer.Begin();
        Plugin.LogDebug("Prewarm pass started: " + _prewarmer.Total + " method(s), " + _prewarmer.Skipped + " quarantined.");
    }

    private void LogPassSummary()
    {
        Plugin.LogDebug("Prewarm pass finished: compiled " + _prewarmer.Compiled + ", skipped " + _prewarmer.Skipped
            + ", evicted " + _prewarmer.Evicted + ", quarantined " + _prewarmer.Quarantined
            + ", " + _prewarmer.ElapsedMilliseconds.ToString("F0") + " ms"
            + (_prewarmer.FirstFailure == null ? string.Empty : "; first failure " + _prewarmer.FirstFailure) + ".");
    }

    private void ApplyRecording()
    {
        var want = _armed && Settings.Record.Value;
        if (want == _recordingOn)
        {
            return;
        }

        _recordingOn = want;
        Native.SetRecording(want);
    }

    #endregion

    #region Persistence

    private void Save(bool force)
    {
        if (!_store.Dirty)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        if (!force && (_recorder.HasPending || (now - _lastSaveTicks) < SaveIntervalSeconds * Stopwatch.Frequency))
        {
            return;
        }

        _lastSaveTicks = now;
        try
        {
            ModPaths.Dir(ModPaths.Cache);
            MethodStoreFile.Save(CachePath, _store);
            Plugin.LogDebug("Saved " + _store.Count + " method(s) to the cache.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!_saveFailureLogged)
            {
                _saveFailureLogged = true;
                Plugin.Log.LogError("Cannot write the method cache '" + CachePath + "'; will keep retrying: " + exception.Message);
            }
        }
    }

    private void Fault(Exception exception)
    {
        _faulted = true;
        _raidTelemetry.Discard();
        if (_recordingOn)
        {
            Native.SetRecording(false);
            _recordingOn = false;
        }

        Plugin.Log.LogError("Fuck This JIT stopped after an unexpected error: " + exception);
    }

    #endregion
}
