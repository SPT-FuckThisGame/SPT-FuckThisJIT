using System;
using EFT;
using HarmonyLib;

namespace FuckThisJIT;

/// <summary>
/// Harmony hooks that drive the menu/raid phase. Both targets are public methods of <c>EFT.TarkovApplication</c>
/// (EFT 0.16.9.40743, see docs/research/lifecycle-hooks.md):
/// <list type="bullet">
/// <item><c>LocalGameMatching(TimeAndWeatherSettings, bool)</c> prefix: raid loading starts. Every SPT raid (vanilla, Fika
/// client/host, Fika headless, transit) enters through it; the prefix never skips the original.</item>
/// <item><c>OnApplicationLoaded()</c> postfix: the end of <c>TarkovApplication.MainMenu</c>, i.e. the main menu is shown. It
/// runs for the first menu and again for every return from a raid.</item>
/// </list>
/// </summary>
internal static class LifecyclePatches
{
    private static JitSession _session;

    /// <summary>Patches both methods with <paramref name="harmony"/> and routes the events to <paramref name="session"/>.</summary>
    /// <exception cref="MissingMethodException">A target method is not present in this EFT build.</exception>
    internal static void Install(Harmony harmony, JitSession session)
    {
        var matching = AccessTools.Method(typeof(TarkovApplication), nameof(TarkovApplication.LocalGameMatching), [typeof(TimeAndWeatherSettings), typeof(bool)])
            ?? throw new MissingMethodException("EFT.TarkovApplication.LocalGameMatching(EFT.TimeAndWeatherSettings, System.Boolean)");
        var loaded = AccessTools.Method(typeof(TarkovApplication), nameof(TarkovApplication.OnApplicationLoaded), Type.EmptyTypes)
            ?? throw new MissingMethodException("EFT.TarkovApplication.OnApplicationLoaded()");

        _session = session;

        // First, so a skipping prefix from another mod cannot hide the raid start from us.
        harmony.Patch(matching, prefix: new HarmonyMethod(typeof(LifecyclePatches), nameof(RaidStarting)) { priority = Priority.First });
        harmony.Patch(loaded, postfix: new HarmonyMethod(typeof(LifecyclePatches), nameof(MenuReached)));
    }

    private static void RaidStarting()
    {
        try
        {
            _session?.OnRaidStarting();
        }
        catch (Exception exception)
        {
            Plugin.Log.LogError("Raid start hook failed: " + exception);
        }
    }

    private static void MenuReached()
    {
        try
        {
            _session?.OnMenuReached();
        }
        catch (Exception exception)
        {
            Plugin.Log.LogError("Main menu hook failed: " + exception);
        }
    }
}
