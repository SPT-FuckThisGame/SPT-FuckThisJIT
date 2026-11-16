using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace FuckThisJIT.Tests;

[TestFixture]
public sealed class MethodStoreTests
{
    private static string Key(int token) => TestKeys.Method(token);

    private static string Serialize(MethodStore store)
    {
        using var writer = new StringWriter();
        store.Write(writer);
        return writer.ToString();
    }

    private static MethodStore Parse(string text, out int malformed)
    {
        using var reader = new StringReader(text);
        return MethodStore.Read(reader, out malformed);
    }

    private static string Header => MethodStore.HeaderTag + "\t" + MethodStore.FormatVersion + "\n";

    [Test]
    public void Add_DedupesByKeyAndKeepsFirstSequence()
    {
        var store = new MethodStore();

        Assert.That(store.Add(Key(1), 1), Is.True);
        Assert.That(store.Add(Key(2), 1), Is.True);
        Assert.That(store.Add(Key(1), 1), Is.False);

        Assert.That(store.Count, Is.EqualTo(2));
        store.TryGet(Key(1), out var first);
        store.TryGet(Key(2), out var second);
        Assert.That(first.Sequence, Is.LessThan(second.Sequence));
    }

    [Test]
    public void Add_PromotesToTheMoreUrgentTierButNeverDemotes()
    {
        var store = new MethodStore();
        store.Add(Key(1), 1);
        store.MarkClean();

        Assert.That(store.Add(Key(1), 0), Is.True);
        Assert.That(store.Dirty, Is.True);
        store.MarkClean();
        Assert.That(store.Add(Key(1), 1), Is.False);
        Assert.That(store.Dirty, Is.False);

        store.TryGet(Key(1), out var entry);
        Assert.That(entry.Tier, Is.EqualTo(0));
    }

    [Test]
    public void Add_RejectsUnknownTier()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MethodStore().Add(Key(1), 2));
    }

    [Test]
    public void BuildPrewarmOrder_ListsTierZeroFirstThenTierOneEachByFirstSeen()
    {
        var store = new MethodStore();
        store.Add(Key(1), 1);
        store.Add(Key(2), 0);
        store.Add(Key(3), 1);
        store.Add(Key(4), 0);
        store.Add(Key(1), 0);

        var order = store.BuildPrewarmOrder(out var quarantined);

        Assert.That(quarantined, Is.EqualTo(0));
        Assert.That(order.Select(e => e.Key), Is.EqualTo(new[] { Key(1), Key(2), Key(4), Key(3) }));
    }

    [Test]
    public void BuildPrewarmOrder_LeavesOutQuarantinedEntriesAndCountsThem()
    {
        var store = new MethodStore();
        store.Add(Key(1), 0);
        store.Add(Key(2), 1);
        store.TryGet(Key(1), out var bad);
        store.Quarantine(bad);

        var order = store.BuildPrewarmOrder(out var quarantined);

        Assert.That(order.Select(e => e.Key), Is.EqualTo(new[] { Key(2) }));
        Assert.That(quarantined, Is.EqualTo(1));
        Assert.That(store.Count, Is.EqualTo(2), "a quarantined entry is kept");
    }

    [Test]
    public void Quarantine_IsIdempotentAndMarksDirtyOnce()
    {
        var store = new MethodStore();
        store.Add(Key(1), 1);
        store.MarkClean();
        store.TryGet(Key(1), out var entry);

        Assert.That(store.Quarantine(entry), Is.True);
        Assert.That(store.Dirty, Is.True);
        store.MarkClean();
        Assert.That(store.Quarantine(entry), Is.False);
        Assert.That(store.Dirty, Is.False);
    }

    [Test]
    public void Evict_RemovesTheEntryAndFlagsTheHeldSnapshotInstance()
    {
        var store = new MethodStore();
        store.Add(Key(1), 1);
        store.Add(Key(2), 1);
        var order = store.BuildPrewarmOrder(out _);
        store.MarkClean();

        Assert.That(store.Evict(order[0]), Is.True);

        Assert.That(order[0].Evicted, Is.True);
        Assert.That(store.Count, Is.EqualTo(1));
        Assert.That(store.TryGet(Key(1), out _), Is.False);
        Assert.That(store.Dirty, Is.True);
        Assert.That(store.Evict(order[0]), Is.False, "evicting twice is a no-op");
        Assert.That(store.Quarantine(order[0]), Is.False, "an evicted entry cannot be quarantined");
    }

    [Test]
    public void ReAddingAnEvictedKey_CreatesAFreshEntryWithANewSequence()
    {
        var store = new MethodStore();
        store.Add(Key(1), 1);
        store.TryGet(Key(1), out var old);
        store.Evict(old);

        store.Add(Key(1), 1);

        store.TryGet(Key(1), out var fresh);
        Assert.That(fresh, Is.Not.SameAs(old));
        Assert.That(fresh.Sequence, Is.GreaterThan(old.Sequence));
    }

    [Test]
    public void WriteThenRead_PreservesEntriesTiersSequencesAndQuarantine()
    {
        var store = new MethodStore();
        store.Add(Key(1), 1);
        store.Add(Key(2), 0);
        store.Add(Key(3), 1);
        store.TryGet(Key(3), out var bad);
        store.Quarantine(bad);

        var text = Serialize(store);
        var loaded = Parse(text, out var malformed);

        Assert.That(malformed, Is.EqualTo(0));
        Assert.That(loaded.Dirty, Is.False);
        Assert.That(loaded.Count, Is.EqualTo(3));
        Assert.That(Serialize(loaded), Is.EqualTo(text));
        loaded.TryGet(Key(3), out var reloaded);
        Assert.That(reloaded.Quarantined, Is.True);
        loaded.TryGet(Key(2), out var urgent);
        Assert.That(urgent.Tier, Is.EqualTo(0));
    }

    [Test]
    public void Write_UsesTheVersionedHeaderLfNewlinesAndTabSeparatedColumns()
    {
        var store = new MethodStore();
        store.Add(Key(7), 0);

        var text = Serialize(store);

        Assert.That(text, Does.StartWith("#ftj-methods\t1\n"));
        Assert.That(text, Does.Not.Contain("\r"));
        Assert.That(text, Does.EndWith(Key(7) + "\t0\t0\t0\n"));
    }

    [Test]
    public void Read_ContinuesTheSequenceAfterTheHighestLoadedOne()
    {
        var loaded = Parse(Header + Key(1) + "\t1\t41\t0\n" + Key(2) + "\t1\t7\t0\n", out _);

        loaded.Add(Key(3), 1);

        loaded.TryGet(Key(3), out var added);
        Assert.That(added.Sequence, Is.EqualTo(42));
    }

    [Test]
    public void Read_DropsMalformedLinesCountsThemAndMarksTheStoreDirty()
    {
        var text = Header
            + "# comment\n"
            + "\n"
            + Key(1) + "\t1\t0\t0\n"
            + "not a key\t1\t1\t0\n"
            + Key(2) + "\t2\t2\t0\n"
            + Key(3) + "\t1\t-1\t0\n"
            + Key(4) + "\t1\t3\t7\n"
            + Key(5) + "\t1\t4\n"
            + Key(6) + "\t1\t5\t0\textra\n"
            + Key(7) + "\t1\t6\t1\n";

        var loaded = Parse(text, out var malformed);

        Assert.That(malformed, Is.EqualTo(6));
        Assert.That(loaded.Count, Is.EqualTo(2));
        Assert.That(loaded.Dirty, Is.True);
        Assert.That(loaded.TryGet(Key(7), out var kept) && kept.Quarantined, Is.True);
    }

    [Test]
    public void Read_ToleratesCrLfLineEndings()
    {
        var loaded = Parse(Header.Replace("\n", "\r\n") + Key(1) + "\t0\t0\t0\r\n", out var malformed);

        Assert.That(malformed, Is.EqualTo(0));
        Assert.That(loaded.Count, Is.EqualTo(1));
    }

    [Test]
    public void Read_MergesDuplicateKeysKeepingTheMostUrgentTierEarliestSequenceAndQuarantine()
    {
        var text = Header + Key(1) + "\t1\t5\t0\n" + Key(1) + "\t0\t9\t1\n" + Key(1) + "\t1\t2\t0\n";

        var loaded = Parse(text, out var malformed);

        Assert.That(malformed, Is.EqualTo(0));
        Assert.That(loaded.Count, Is.EqualTo(1));
        Assert.That(loaded.Dirty, Is.True);
        loaded.TryGet(Key(1), out var entry);
        Assert.That(entry.Tier, Is.EqualTo(0));
        Assert.That(entry.Sequence, Is.EqualTo(2));
        Assert.That(entry.Quarantined, Is.True);
    }

    [TestCase("")]
    [TestCase("\n\n")]
    public void Read_TreatsEmptyInputAsAnEmptyStore(string text)
    {
        var loaded = Parse(text, out var malformed);

        Assert.That(loaded.Count, Is.EqualTo(0));
        Assert.That(malformed, Is.EqualTo(0));
    }

    [TestCase("random text\n")]
    [TestCase("#ftj-methods\n")]
    [TestCase("#ftj-methods\tx\n")]
    [TestCase("#ftj-methods\t2\n")]
    [TestCase("#ftj-methods\t0\n")]
    [TestCase("#ftj-other\t1\n")]
    public void Read_RefusesAMissingOrUnsupportedHeader(string text)
    {
        Assert.Throws<InvalidDataException>(() => Parse(text, out _));
    }
}
