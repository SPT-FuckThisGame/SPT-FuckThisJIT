using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace FuckThisJIT;

/// <summary>
/// The persisted set of recorded methods, keyed by <see cref="MethodKey"/> text. Pure logic: no game types, no file access
/// (see <see cref="MethodStoreFile"/>). Single-threaded.
/// </summary>
/// <remarks>
/// Text format (UTF-8, LF): a header line <c>#ftj-methods&lt;TAB&gt;1</c>, then <c>#</c> comment lines, then one entry per line:
/// <c>key&lt;TAB&gt;tier&lt;TAB&gt;sequence&lt;TAB&gt;quarantined</c> with tier 0/1 and quarantined 0/1. Malformed lines are dropped on read.
/// </remarks>
internal sealed class MethodStore
{
    /// <summary>Version written in the header; a file with another version is refused, never overwritten blindly.</summary>
    internal const int FormatVersion = 1;

    /// <summary>Tag that starts the header line.</summary>
    internal const string HeaderTag = "#ftj-methods";

    private const string ColumnsComment = "#key\ttier\tsequence\tquarantined";

    // An explicit array keeps the call on the classic String.Split(params char[]); Split(char) exists only on newer runtimes.
    private static readonly char[] TabSeparator = ['\t'];

    private readonly Dictionary<string, MethodEntry> _entries = new(StringComparer.Ordinal);
    private long _nextSequence;

    /// <summary>Number of entries.</summary>
    internal int Count => _entries.Count;

    /// <summary>True when the in-memory set differs from what was last read or written.</summary>
    internal bool Dirty { get; private set; }

    /// <summary>
    /// Records a key. A new key is appended with the next sequence; a known key keeps its sequence and only moves to a lower
    /// (more urgent) tier. Returns true when the set changed.
    /// </summary>
    internal bool Add(string key, int tier)
    {
        if (tier is not (0 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(tier));
        }

        if (_entries.TryGetValue(key, out var existing))
        {
            if (tier >= existing.Tier)
            {
                return false;
            }

            existing.Tier = tier;
            Dirty = true;
            return true;
        }

        _entries.Add(key, new MethodEntry(key, tier, _nextSequence++, false));
        Dirty = true;
        return true;
    }

    /// <summary>Looks up an entry by key text.</summary>
    internal bool TryGet(string key, out MethodEntry entry) => _entries.TryGetValue(key, out entry);

    /// <summary>Marks an entry quarantined (kept, never prewarmed). Returns true when the flag changed.</summary>
    internal bool Quarantine(MethodEntry entry)
    {
        if (entry.Quarantined || entry.Evicted)
        {
            return false;
        }

        entry.Quarantined = true;
        Dirty = true;
        return true;
    }

    /// <summary>Removes an entry. Returns true when it was present.</summary>
    internal bool Evict(MethodEntry entry)
    {
        if (entry.Evicted || !_entries.Remove(entry.Key))
        {
            return false;
        }

        entry.Evicted = true;
        Dirty = true;
        return true;
    }

    /// <summary>
    /// Snapshot of the entries to prewarm: tier 0 by first-seen sequence, then tier 1 by first-seen sequence. Quarantined
    /// entries are left out and counted in <paramref name="quarantined"/>.
    /// </summary>
    internal MethodEntry[] BuildPrewarmOrder(out int quarantined)
    {
        quarantined = 0;
        var order = new List<MethodEntry>(_entries.Count);
        foreach (var entry in _entries.Values)
        {
            if (entry.Quarantined)
            {
                quarantined++;
            }
            else
            {
                order.Add(entry);
            }
        }

        order.Sort(static (a, b) =>
        {
            var byTier = a.Tier.CompareTo(b.Tier);
            return byTier != 0 ? byTier : a.Sequence.CompareTo(b.Sequence);
        });
        return order.ToArray();
    }

    /// <summary>Forgets pending changes; call after the contents were written durably.</summary>
    internal void MarkClean() => Dirty = false;

    /// <summary>Writes the store in text format, entries ordered by first-seen sequence.</summary>
    internal void Write(TextWriter writer)
    {
        var ordered = new List<MethodEntry>(_entries.Values);
        ordered.Sort(static (a, b) => a.Sequence.CompareTo(b.Sequence));

        writer.Write(HeaderTag + "\t" + FormatVersion.ToString(CultureInfo.InvariantCulture) + "\n");
        writer.Write(ColumnsComment + "\n");
        foreach (var entry in ordered)
        {
            writer.Write(entry.Key);
            writer.Write('\t');
            writer.Write(entry.Tier == 0 ? '0' : '1');
            writer.Write('\t');
            writer.Write(entry.Sequence.ToString(CultureInfo.InvariantCulture));
            writer.Write('\t');
            writer.Write(entry.Quarantined ? '1' : '0');
            writer.Write('\n');
        }
    }

    /// <summary>
    /// Reads a store. An empty input is an empty store. Malformed entry lines (wrong field count, invalid key, tier, sequence
    /// or flag) are dropped and counted; duplicate keys are merged (lowest tier and sequence, quarantine wins); either case
    /// leaves the store dirty so the next save rewrites the file clean.
    /// </summary>
    /// <exception cref="InvalidDataException">The header is missing or names an unsupported format version.</exception>
    internal static MethodStore Read(TextReader reader, out int malformedLines)
    {
        malformedLines = 0;
        var store = new MethodStore();
        string line;
        do
        {
            line = reader.ReadLine();
        }
        while (line != null && line.Length == 0);

        if (line == null)
        {
            return store;
        }

        var header = line.Split(TabSeparator);
        if (header.Length != 2 || header[0] != HeaderTag)
        {
            throw new InvalidDataException("Not a Fuck This JIT method cache (missing '" + HeaderTag + "' header).");
        }

        if (!int.TryParse(header[1], NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version != FormatVersion)
        {
            throw new InvalidDataException("Unsupported method cache format version '" + header[1] + "' (this build reads " + FormatVersion + ").");
        }

        var merged = false;
        long maxSequence = -1;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (!TryParseEntry(line, out var entry))
            {
                malformedLines++;
                continue;
            }

            if (entry.Sequence > maxSequence)
            {
                maxSequence = entry.Sequence;
            }

            if (store._entries.TryGetValue(entry.Key, out var existing))
            {
                existing.Tier = Math.Min(existing.Tier, entry.Tier);
                existing.Sequence = Math.Min(existing.Sequence, entry.Sequence);
                existing.Quarantined |= entry.Quarantined;
                merged = true;
            }
            else
            {
                store._entries.Add(entry.Key, entry);
            }
        }

        store._nextSequence = maxSequence + 1;
        store.Dirty = malformedLines > 0 || merged;
        return store;
    }

    private static bool TryParseEntry(string line, out MethodEntry entry)
    {
        entry = null;
        var fields = line.Split(TabSeparator);
        if (fields.Length != 4
            || !MethodKey.TryParse(fields[0], out _)
            || fields[1] is not ("0" or "1")
            || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            || fields[3] is not ("0" or "1"))
        {
            return false;
        }

        entry = new MethodEntry(fields[0], fields[1] == "0" ? 0 : 1, sequence, fields[3] == "1");
        return true;
    }
}
