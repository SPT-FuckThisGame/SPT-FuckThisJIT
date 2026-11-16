using System;

namespace FuckThisJIT;

/// <summary>
/// Drains compiled-method records from the native side, resolves each pointer to a <see cref="System.Reflection.MethodBase"/>
/// on the main thread and merges its key into the <see cref="MethodStore"/>. Main thread only; the caller decides when it
/// may run (menu phase) and supplies the time slice.
/// </summary>
internal sealed class Recorder
{
    private const int BatchSize = 256;

    private readonly MethodStore _store;
    private readonly ReflectionKeys _keys;
    private readonly FtjRecord[] _batch = new FtjRecord[BatchSize];
    private int _count;
    private int _index;

    internal Recorder(MethodStore store, ReflectionKeys keys)
    {
        _store = store;
        _keys = keys;
    }

    /// <summary>True while drained records are waiting to be resolved.</summary>
    internal bool HasPending => _index < _count;

    /// <summary>Records that added or promoted a store entry.</summary>
    internal int Stored { get; private set; }

    /// <summary>Records without a stable key (generic parameters, dynamic or multi-module assemblies) or an invalid handle.</summary>
    internal int Skipped { get; private set; }

    /// <summary>Resolves pending records, draining more as needed, until the queue is empty or the slice is spent. Always handles at least one record.</summary>
    internal void Step(TimeSlice slice)
    {
        var handled = 0;
        while (true)
        {
            if (_index == _count && !Refill())
            {
                return;
            }

            if (handled > 0 && slice.IsExpired())
            {
                return;
            }

            Handle(_batch[_index++]);
            handled++;
        }
    }

    /// <summary>Resolves everything that is pending, ignoring time. Used at application quit.</summary>
    internal void Flush()
    {
        while (_index < _count || Refill())
        {
            Handle(_batch[_index++]);
        }
    }

    private bool Refill()
    {
        _index = 0;
        _count = Native.Drain(_batch, BatchSize);
        return _count > 0;
    }

    private void Handle(FtjRecord record)
    {
        string key;
        try
        {
            key = _keys.KeyOf(NativeMethodResolver.Resolve(record.Method)).ToString();
        }
        catch (Exception exception) when (exception is NotSupportedException or ArgumentException)
        {
            Skipped++;
            return;
        }

        if (_store.Add(key, record.Tier))
        {
            Stored++;
        }
    }
}
