using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace FuckThisJIT;

/// <summary>
/// Formats the raid report. Pure logic over <see cref="TextWriter"/>; the caller owns the file and sets <c>NewLine</c>.
/// </summary>
/// <remarks>
/// <c>compiles.tsv</c>: a header row, then one row per compile in event order with the columns
/// <c>start_ms stage thread inclusive_us exclusive_us category cache token name key</c>.
/// </remarks>
internal static class RaidReportWriter
{
    /// <summary>Rows of the gameplay main-thread ranking in the summary.</summary>
    internal const int TopCompiles = 50;

    /// <summary>Rows of the wrapper/dynamic-method ranking in the summary.</summary>
    internal const int TopWrappers = 30;

    private const string TsvHeader = "start_ms\tstage\tthread\tinclusive_us\texclusive_us\tcategory\tcache\ttoken\tname\tkey";

    private static readonly int[] Stages = [RaidSummary.StageLoading, RaidSummary.StageGameplay, RaidSummary.StageEnding];

    private static readonly char[] LineBreaks = ['\t', '\r', '\n'];

    /// <summary>The display name of a stage number.</summary>
    internal static string StageName(int stage) => stage switch
    {
        RaidSummary.StageLoading => "loading",
        RaidSummary.StageGameplay => "gameplay",
        RaidSummary.StageEnding => "ending",
        _ => "stage" + stage.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Writes the header row and one row per compile.</summary>
    internal static void WriteCompiles(TextWriter writer, IReadOnlyList<JitCompile> compiles)
    {
        writer.Write(TsvHeader);
        writer.Write('\n');
        for (var i = 0; i < compiles.Count; i++)
        {
            var c = compiles[i];
            writer.Write(c.StartMs.ToString("F3", CultureInfo.InvariantCulture));
            writer.Write('\t');
            writer.Write(StageName(c.Stage));
            writer.Write('\t');
            writer.Write(c.MainThread ? "main" : c.ThreadId.ToString(CultureInfo.InvariantCulture));
            writer.Write('\t');
            writer.Write(c.InclusiveUs.ToString(CultureInfo.InvariantCulture));
            writer.Write('\t');
            writer.Write(c.ExclusiveUs.ToString(CultureInfo.InvariantCulture));
            writer.Write('\t');
            writer.Write(c.Category);
            writer.Write('\t');
            writer.Write(c.CacheStatus);
            writer.Write('\t');
            writer.Write("0x" + c.Token.ToString("X8", CultureInfo.InvariantCulture));
            writer.Write('\t');
            writer.Write(Flatten(c.Name));
            writer.Write('\t');
            writer.Write(Flatten(c.Key));
            writer.Write('\n');
        }
    }

    /// <summary>Writes the human-readable summary.</summary>
    internal static void WriteSummary(TextWriter writer, RaidRunInfo info, IReadOnlyList<JitCompile> compiles)
    {
        var mainCount = 0;
        foreach (var compile in compiles)
        {
            if (compile.MainThread)
            {
                mainCount++;
            }
        }

        WriteHeader(writer, info, compiles, mainCount);
        foreach (var stage in Stages)
        {
            WriteStageTable(writer, compiles, stage, mainThread: true);
            WriteStageTable(writer, compiles, stage, mainThread: false);
        }

        WriteTopCompiles(writer, compiles);
        WriteTopWrappers(writer, compiles);
    }

    private static void WriteHeader(TextWriter writer, RaidRunInfo info, IReadOnlyList<JitCompile> compiles, int mainCount)
    {
        writer.Write("Fuck This JIT raid report " + info.PluginVersion + "\n");
        writer.Write("Raid started: " + info.StartedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " (local), report written at " + info.EndedBy + "\n");
        writer.Write("Raid wall time: " + Ms(info.DurationMs) + " ms\n");

        var gameplayStart = info.GameplayStartMs >= 0 ? info.GameplayStartMs : info.DurationMs;
        var endingStart = info.EndingStartMs >= 0 ? info.EndingStartMs : info.DurationMs;
        writer.Write("Stage durations: loading " + Ms(gameplayStart) + " ms, gameplay "
            + Ms(info.GameplayStartMs >= 0 ? endingStart - gameplayStart : 0) + " ms, ending "
            + Ms(info.EndingStartMs >= 0 ? info.DurationMs - info.EndingStartMs : 0) + " ms\n");

        writer.Write("Prewarm at raid start: " + (info.PrewarmStarted
            ? info.PrewarmDone + "/" + info.PrewarmTotal + " handled, " + info.PrewarmCompiled + " compiled, " + info.PrewarmSkipped + " skipped"
            : "pass not started") + "; " + info.StoredMethods + " method(s) in the store\n");

        writer.Write("Compiles: " + compiles.Count + " (" + mainCount + " on the main thread, " + (compiles.Count - mainCount) + " on other threads)\n");
        writer.Write("Main-thread exclusive time: " + Ms(RaidSummary.MainThreadExclusiveUs(compiles, -1) / 1000d) + " ms total, "
            + Ms(RaidSummary.MainThreadExclusiveUs(compiles, RaidSummary.StageGameplay) / 1000d) + " ms in gameplay\n");
    }

    private static void WriteStageTable(TextWriter writer, IReadOnlyList<JitCompile> compiles, int stage, bool mainThread)
    {
        writer.Write("\n== " + StageName(stage) + ", " + (mainThread ? "main thread" : "other threads") + " ==\n");
        var totals = RaidSummary.Totals(compiles, stage, mainThread);
        if (totals.Count == 0)
        {
            writer.Write("(no compiles)\n");
            return;
        }

        writer.Write("category".PadRight(32) + "count".PadLeft(8) + "excl_ms".PadLeft(12) + "\n");
        var count = 0;
        var time = 0L;
        foreach (var total in totals)
        {
            writer.Write(total.Label.PadRight(32) + total.Count.ToString(CultureInfo.InvariantCulture).PadLeft(8) + Ms(total.ExclusiveUs / 1000d).PadLeft(12) + "\n");
            count += total.Count;
            time += total.ExclusiveUs;
        }

        writer.Write("total".PadRight(32) + count.ToString(CultureInfo.InvariantCulture).PadLeft(8) + Ms(time / 1000d).PadLeft(12) + "\n");
    }

    private static void WriteTopCompiles(TextWriter writer, IReadOnlyList<JitCompile> compiles)
    {
        writer.Write("\n== Top " + TopCompiles + " main-thread compiles in gameplay by exclusive time ==\n");
        var top = RaidSummary.TopMainThread(compiles, RaidSummary.StageGameplay, TopCompiles);
        if (top.Count == 0)
        {
            writer.Write("(no compiles)\n");
            return;
        }

        writer.Write("excl_ms".PadLeft(10) + "incl_ms".PadLeft(10) + "start_ms".PadLeft(12) + "  " + "category / cache".PadRight(32) + "name\n");
        foreach (var c in top)
        {
            writer.Write(Ms(c.ExclusiveUs / 1000d).PadLeft(10) + Ms(c.InclusiveUs / 1000d).PadLeft(10) + Ms(c.StartMs).PadLeft(12) + "  "
                + RaidSummary.Label(c).PadRight(32) + Flatten(c.Name) + "\n");
        }
    }

    private static void WriteTopWrappers(TextWriter writer, IReadOnlyList<JitCompile> compiles)
    {
        writer.Write("\n== Top " + TopWrappers + " wrapper and dynamic-method names on the main thread (all stages) ==\n");
        var top = RaidSummary.TopWrapperNames(compiles, TopWrappers);
        if (top.Count == 0)
        {
            writer.Write("(no compiles)\n");
            return;
        }

        writer.Write("count".PadLeft(8) + "excl_ms".PadLeft(12) + "  " + "category".PadRight(32) + "name\n");
        foreach (var total in top)
        {
            writer.Write(total.Count.ToString(CultureInfo.InvariantCulture).PadLeft(8) + Ms(total.ExclusiveUs / 1000d).PadLeft(12) + "  "
                + total.Category.PadRight(32) + Flatten(total.Name) + "\n");
        }
    }

    private static string Ms(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    private static string Flatten(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.IndexOfAny(LineBreaks) < 0 ? text : text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }
}
