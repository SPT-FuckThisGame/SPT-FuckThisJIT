using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace FuckThisJIT;

[BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
[BepInDependency("com.SPT.core")]
public sealed class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log;
    private Harmony _harmony;
    private JitSession _session;

    private void Awake()
    {
        Log = Logger;
        Settings.Bind(Config);
        _harmony = new Harmony(PluginInfo.Guid);
        // One feature: the native bridge, the cache and the raid lifecycle hooks stand or fall together.
        TryStart("JIT recording and prewarming", StartSession);
    }

    private void Update()
    {
        // Hotkeys are unbound by default; poll only when the user bound one.
        var hotkey = Settings.DebugLoggingHotkey.Value;
        if (hotkey.MainKey != UnityEngine.KeyCode.None && hotkey.IsDown())
        {
            Settings.DebugLogging.Value = !Settings.DebugLogging.Value;
        }

        _session?.Update();
    }

    private void OnGUI()
    {
        _session?.OnGUI();
    }

    private void OnApplicationQuit()
    {
        _session?.Quit();
    }

    private void OnDestroy()
    {
        _harmony?.UnpatchSelf();
        _harmony = null;
    }

    private void StartSession()
    {
        var session = JitSession.Create();
        try
        {
            LifecyclePatches.Install(_harmony, session);
        }
        catch
        {
            // A half-installed set of hooks would drive a session nobody updates.
            _harmony.UnpatchSelf();
            throw;
        }

        _session = session;
        Log.LogInfo(PluginInfo.Name + " " + PluginInfo.Version + " loaded: native ABI " + Native.ExpectedAbiVersion + ", "
            + session.CachedMethods + " cached method(s); recording starts at the first main menu.");
    }

    // Runs one feature's start-up. On failure the feature stays off, one error is logged, and the plugin keeps running.
    internal static bool TryStart(string feature, Action start)
    {
        try
        {
            start();
            return true;
        }
        catch (Exception exception)
        {
            Log.LogError("Feature '" + feature + "' failed to start and is disabled: " + exception);
            return false;
        }
    }

    // Debug output only, gated on the Debug logging setting. Rate-limit callers that run often; never log per frame.
    internal static void LogDebug(string message)
    {
        if (Settings.DebugLogging != null && Settings.DebugLogging.Value)
        {
            Log.LogInfo("[debug] " + message);
        }
    }
}
