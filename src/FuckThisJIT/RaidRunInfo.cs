using System;

namespace FuckThisJIT;

/// <summary>Facts about one raid that the summary prints besides the compile events. Pure data.</summary>
internal sealed class RaidRunInfo
{
    /// <summary>Plugin version that wrote the report.</summary>
    internal string PluginVersion { get; set; }

    /// <summary>Local wall-clock time when the telemetry started.</summary>
    internal DateTime StartedAt { get; set; }

    /// <summary>Telemetry duration in milliseconds, from raid loading to the report.</summary>
    internal double DurationMs { get; set; }

    /// <summary>Why the report was written: <c>main menu</c> or <c>application quit</c>.</summary>
    internal string EndedBy { get; set; }

    /// <summary>Milliseconds from the start until stage 1 (gameplay); negative when the raid never reached it.</summary>
    internal double GameplayStartMs { get; set; } = -1;

    /// <summary>Milliseconds from the start until stage 2 (ending); negative when the raid never reached it.</summary>
    internal double EndingStartMs { get; set; } = -1;

    /// <summary>The prewarm pass had begun when the raid started.</summary>
    internal bool PrewarmStarted { get; set; }

    /// <summary>Prewarm entries handled when the raid started.</summary>
    internal int PrewarmDone { get; set; }

    /// <summary>Prewarm entries in the pass.</summary>
    internal int PrewarmTotal { get; set; }

    /// <summary>Prewarm entries compiled when the raid started.</summary>
    internal int PrewarmCompiled { get; set; }

    /// <summary>Prewarm entries skipped when the raid started.</summary>
    internal int PrewarmSkipped { get; set; }

    /// <summary>Methods in the store when the raid started.</summary>
    internal int StoredMethods { get; set; }
}
