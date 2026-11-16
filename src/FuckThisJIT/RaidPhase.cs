namespace FuckThisJIT;

/// <summary>Where the game is in the menu/raid cycle, as far as JIT recording and prewarming are concerned.</summary>
internal enum RaidPhase
{
    /// <summary>Before the first main menu was reached; nothing is recorded or prewarmed yet.</summary>
    Startup,

    /// <summary>Main menu, stash, traders, hideout.</summary>
    Menu,

    /// <summary>From the start of raid loading until the main menu is shown again after the post-raid screens.</summary>
    Raid
}
