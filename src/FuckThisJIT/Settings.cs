using BepInEx.Configuration;

namespace FuckThisJIT;

// All BepInEx settings live here. The persisted section and key are short and stable: never rename them
// once shipped, or users lose their saved values. Everything the user sees (category, name, order,
// description) is display metadata supplied through Describe and may change freely.
internal static class Settings
{
    private const string GeneralCategory = "1. General";
    private const string DebugCategory = "9. Debug";

    internal static ConfigEntry<bool> Enabled;
    internal static ConfigEntry<bool> Record;
    internal static ConfigEntry<float> FrameBudgetMs;
    internal static ConfigEntry<bool> ShowCounter;
    internal static ConfigEntry<bool> DebugLogging;
    internal static ConfigEntry<bool> RaidReport;
    // Hotkeys are unbound by default and may only toggle a setting or trigger an action that also exists
    // as a button in the config menu.
    internal static ConfigEntry<KeyboardShortcut> DebugLoggingHotkey;

    // ConfigurationManager lists categories in bind order and sorts settings by descending Order,
    // so bind categories in display order and give the first setting in a category the highest Order.
    internal static void Bind(ConfigFile config)
    {
        Enabled = config.Bind("General", "Enabled", true,
            Describe(GeneralCategory, "Prewarm methods", 100,
                "Compile the methods recorded in earlier sessions in small time slices while you are in the menu or hideout, so the JIT does not stall raids. Pauses when a raid starts and resumes back in the menu."));
        Record = config.Bind("General", "Record", true,
            Describe(GeneralCategory, "Record methods", 90,
                "Learn which methods the JIT compiles after the first main menu (including during raids) and remember them for the next launches."));
        FrameBudgetMs = config.Bind("General", "FrameBudgetMs", 8f,
            Describe(GeneralCategory, "Frame budget (ms)", 80,
                "Main-thread time per frame that recording and prewarming may use together. Lower is smoother, higher finishes the pass sooner.",
                new AcceptableValueRange<float>(0.5f, 16f)));
        ShowCounter = config.Bind("General", "ShowCounter", true,
            Describe(GeneralCategory, "Show progress counter", 70,
                "Show 'FuckThisJIT done/total' in the top-left corner while a prewarm pass is running. Never shown in a raid."));

        DebugLogging = config.Bind("Debug", "Logging", false,
            Describe(DebugCategory, "Debug logging", 100, "Write extra diagnostics to BepInEx/LogOutput.log.", advanced: true));
        DebugLoggingHotkey = config.Bind("Debug", "LoggingHotkey", KeyboardShortcut.Empty,
            Describe(DebugCategory, "Toggle debug logging hotkey", 90, "Toggles Debug logging on and off. Unbound by default.", advanced: true));
        RaidReport = config.Bind("Debug", "RaidReport", false,
            Describe(DebugCategory, "Write raid JIT report", 80,
                "Record every JIT compile during a raid and write a report (compiles.tsv and summary.txt) to BepInEx/config/FuckThisJIT/captures/<timestamp>-raid/ when you are back in the menu. Takes effect from the next raid.",
                advanced: true));
    }

    private static ConfigDescription Describe(string category, string displayName, int order, string description,
        AcceptableValueBase range = null, bool advanced = false)
    {
        return new ConfigDescription(description, range, new ConfigurationManagerAttributes
        {
            Category = category,
            DispName = displayName,
            Order = order,
            Description = description,
            IsAdvanced = advanced
        });
    }
}
