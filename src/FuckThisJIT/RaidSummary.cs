using System;
using System.Collections.Generic;

namespace FuckThisJIT;

/// <summary>Aggregations over the compiles of one raid. Pure logic; every result is ordered deterministically.</summary>
internal static class RaidSummary
{
    /// <summary>Stage numbers as stamped by the session.</summary>
    internal const int StageLoading = 0;

    /// <summary>Gameplay stage.</summary>
    internal const int StageGameplay = 1;

    /// <summary>Ending stage.</summary>
    internal const int StageEnding = 2;

    /// <summary>Compile count and exclusive time of one category label.</summary>
    internal readonly struct CategoryTotal
    {
        internal CategoryTotal(string label, int count, long exclusiveUs)
        {
            Label = label;
            Count = count;
            ExclusiveUs = exclusiveUs;
        }

        /// <summary>The category; methods are split by cache status as <c>method/&lt;status&gt;</c>.</summary>
        internal string Label { get; }

        /// <summary>Compiles in this category.</summary>
        internal int Count { get; }

        /// <summary>Summed exclusive time in microseconds.</summary>
        internal long ExclusiveUs { get; }
    }

    /// <summary>Compile count and exclusive time of one distinct name.</summary>
    internal readonly struct NameTotal
    {
        internal NameTotal(string category, string name, int count, long exclusiveUs)
        {
            Category = category;
            Name = name;
            Count = count;
            ExclusiveUs = exclusiveUs;
        }

        /// <summary>The category of the grouped compiles.</summary>
        internal string Category { get; }

        /// <summary>The Mono full name.</summary>
        internal string Name { get; }

        /// <summary>Compiles with this name.</summary>
        internal int Count { get; }

        /// <summary>Summed exclusive time in microseconds.</summary>
        internal long ExclusiveUs { get; }
    }

    /// <summary>The grouping label of a compile: methods split by cache status, everything else by category.</summary>
    internal static string Label(in JitCompile compile) =>
        compile.Category == JitCategory.Method ? JitCategory.Method + "/" + compile.CacheStatus : compile.Category;

    /// <summary>
    /// Totals per category label of the compiles in <paramref name="stage"/> on the main thread
    /// (<paramref name="mainThread"/> true) or on all other threads, largest exclusive time first, ties by label.
    /// </summary>
    internal static List<CategoryTotal> Totals(IReadOnlyList<JitCompile> compiles, int stage, bool mainThread)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var times = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var i = 0; i < compiles.Count; i++)
        {
            var compile = compiles[i];
            if (compile.Stage != stage || compile.MainThread != mainThread)
            {
                continue;
            }

            var label = Label(compile);
            counts.TryGetValue(label, out var count);
            times.TryGetValue(label, out var time);
            counts[label] = count + 1;
            times[label] = time + compile.ExclusiveUs;
        }

        var totals = new List<CategoryTotal>(counts.Count);
        foreach (var pair in counts)
        {
            totals.Add(new CategoryTotal(pair.Key, pair.Value, times[pair.Key]));
        }

        totals.Sort((a, b) =>
        {
            var byTime = b.ExclusiveUs.CompareTo(a.ExclusiveUs);
            return byTime != 0 ? byTime : string.CompareOrdinal(a.Label, b.Label);
        });
        return totals;
    }

    /// <summary>The <paramref name="count"/> main-thread compiles of <paramref name="stage"/> with the largest exclusive time, ties by start.</summary>
    internal static List<JitCompile> TopMainThread(IReadOnlyList<JitCompile> compiles, int stage, int count)
    {
        var selected = new List<JitCompile>();
        for (var i = 0; i < compiles.Count; i++)
        {
            if (compiles[i].Stage == stage && compiles[i].MainThread)
            {
                selected.Add(compiles[i]);
            }
        }

        selected.Sort((a, b) =>
        {
            var byTime = b.ExclusiveUs.CompareTo(a.ExclusiveUs);
            return byTime != 0 ? byTime : a.StartMs.CompareTo(b.StartMs);
        });
        if (selected.Count > count)
        {
            selected.RemoveRange(count, selected.Count - count);
        }

        return selected;
    }

    /// <summary>
    /// The <paramref name="count"/> most expensive distinct names among the main-thread compiles that are not
    /// <see cref="JitCategory.Method"/> (wrappers, dynamic methods), all stages, largest total exclusive time first,
    /// ties by count then name.
    /// </summary>
    internal static List<NameTotal> TopWrapperNames(IReadOnlyList<JitCompile> compiles, int count)
    {
        var groups = new Dictionary<string, (string Category, int Count, long Time)>(StringComparer.Ordinal);
        for (var i = 0; i < compiles.Count; i++)
        {
            var compile = compiles[i];
            if (!compile.MainThread || compile.Category == JitCategory.Method)
            {
                continue;
            }

            groups.TryGetValue(compile.Name, out var group);
            groups[compile.Name] = (compile.Category, group.Count + 1, group.Time + compile.ExclusiveUs);
        }

        var totals = new List<NameTotal>(groups.Count);
        foreach (var pair in groups)
        {
            totals.Add(new NameTotal(pair.Value.Category, pair.Key, pair.Value.Count, pair.Value.Time));
        }

        totals.Sort((a, b) =>
        {
            var byTime = b.ExclusiveUs.CompareTo(a.ExclusiveUs);
            if (byTime != 0)
            {
                return byTime;
            }

            var byCount = b.Count.CompareTo(a.Count);
            return byCount != 0 ? byCount : string.CompareOrdinal(a.Name, b.Name);
        });
        if (totals.Count > count)
        {
            totals.RemoveRange(count, totals.Count - count);
        }

        return totals;
    }

    /// <summary>Summed exclusive time in microseconds of the main-thread compiles; <paramref name="stage"/> negative means all stages.</summary>
    internal static long MainThreadExclusiveUs(IReadOnlyList<JitCompile> compiles, int stage)
    {
        var sum = 0L;
        for (var i = 0; i < compiles.Count; i++)
        {
            if (compiles[i].MainThread && (stage < 0 || compiles[i].Stage == stage))
            {
                sum += compiles[i].ExclusiveUs;
            }
        }

        return sum;
    }
}
