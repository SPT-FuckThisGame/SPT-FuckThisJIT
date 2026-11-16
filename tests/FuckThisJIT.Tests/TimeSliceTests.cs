using NUnit.Framework;

namespace FuckThisJIT.Tests;

[TestFixture]
public sealed class TimeSliceTests
{
    [Test]
    public void IsExpired_IsFalseBeforeTheDeadlineAndTrueFromIt()
    {
        var slice = TimeSlice.FromTicks(1000, 400);

        Assert.That(slice.IsExpired(1000), Is.False);
        Assert.That(slice.IsExpired(1399), Is.False);
        Assert.That(slice.IsExpired(1400), Is.True);
        Assert.That(slice.IsExpired(9000), Is.True);
    }

    [Test]
    public void Portion_EndsEarlierThanTheWholeButStartsAtTheSamePoint()
    {
        var whole = TimeSlice.FromTicks(1000, 400);

        var half = whole.Portion(0.5);

        Assert.That(half.IsExpired(1199), Is.False);
        Assert.That(half.IsExpired(1200), Is.True);
        Assert.That(whole.IsExpired(1200), Is.False, "the prewarmer keeps what the recorder did not use");
    }

    [Test]
    public void Portion_OfAZeroFraction_IsExpiredImmediately()
    {
        Assert.That(TimeSlice.FromTicks(1000, 400).Portion(0).IsExpired(1000), Is.True);
    }

    [Test]
    public void Start_GivesARealSliceThatIsNotYetExpired()
    {
        var slice = TimeSlice.Start(60_000);

        Assert.That(slice.IsExpired(), Is.False);
    }
}
