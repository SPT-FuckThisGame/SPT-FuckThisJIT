using System.Diagnostics;

namespace FuckThisJIT;

/// <summary>
/// A per-frame time allowance measured in <see cref="Stopwatch"/> ticks. The recorder and the prewarmer draw from the same
/// slice: the recorder gets a <see cref="Portion"/> of it, the prewarmer the whole (so it uses what the recorder left).
/// </summary>
internal readonly struct TimeSlice
{
    private readonly long _start;
    private readonly long _deadline;

    private TimeSlice(long start, long deadline)
    {
        _start = start;
        _deadline = deadline;
    }

    /// <summary>Starts a slice of <paramref name="milliseconds"/> now.</summary>
    internal static TimeSlice Start(double milliseconds) => FromTicks(Stopwatch.GetTimestamp(), (long)(milliseconds * Stopwatch.Frequency / 1000d));

    /// <summary>Creates a slice from explicit ticks (deterministic for tests).</summary>
    internal static TimeSlice FromTicks(long startTicks, long budgetTicks) => new(startTicks, startTicks + budgetTicks);

    /// <summary>A slice that starts together with this one and ends after <paramref name="fraction"/> (0..1) of its length.</summary>
    internal TimeSlice Portion(double fraction) => new(_start, _start + (long)((_deadline - _start) * fraction));

    /// <summary>True once <paramref name="nowTicks"/> has reached the end of the slice.</summary>
    internal bool IsExpired(long nowTicks) => nowTicks >= _deadline;

    /// <summary>True once the slice has run out, measured now.</summary>
    internal bool IsExpired() => IsExpired(Stopwatch.GetTimestamp());
}
