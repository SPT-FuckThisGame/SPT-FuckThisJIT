namespace FuckThisJIT;

/// <summary>One persisted method: its key, prewarm tier, first-seen sequence and quarantine flag. Owned by <see cref="MethodStore"/>.</summary>
internal sealed class MethodEntry
{
    internal MethodEntry(string key, int tier, long sequence, bool quarantined)
    {
        Key = key;
        Tier = tier;
        Sequence = sequence;
        Quarantined = quarantined;
    }

    /// <summary>Text form of the <see cref="MethodKey"/>.</summary>
    internal string Key { get; }

    /// <summary>0 = compiled on the main thread during a raid (a raid stall), 1 = any other compile.</summary>
    internal int Tier { get; set; }

    /// <summary>Order in which the key was first recorded; lower is older.</summary>
    internal long Sequence { get; set; }

    /// <summary>True when compiling the method threw; the entry is kept but never prewarmed again.</summary>
    internal bool Quarantined { get; set; }

    /// <summary>True once the store dropped the entry; lets a held prewarm snapshot skip it.</summary>
    internal bool Evicted { get; set; }
}
