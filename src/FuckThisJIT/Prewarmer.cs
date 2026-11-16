using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace FuckThisJIT;

/// <summary>
/// One time-sliced pass over the stored methods that compiles each on the main thread. The compile is
/// <c>RuntimeMethodHandle.GetFunctionPointer()</c>: in EFT's Unity Mono it is an icall implemented as
/// <c>mono_compile_method_checked</c>, while <c>RuntimeHelpers.PrepareMethod</c> is an empty method. Compiling can run static
/// constructors of beforefieldinit classes on the compiling thread, so this must stay on the Unity main thread. The caller
/// marks the thread as suppressed so these compiles are not recorded again.
/// </summary>
internal sealed class Prewarmer
{
    private readonly MethodStore _store;
    private readonly ReflectionKeys _keys;
    private MethodEntry[] _order;
    private int _index;
    private HashSet<IntPtr> _patched;
    private long _elapsedTicks;
    private string _firstFailure;

    internal Prewarmer(MethodStore store, ReflectionKeys keys)
    {
        _store = store;
        _keys = keys;
    }

    /// <summary>True once the pass has begun (it begins at most once per launch).</summary>
    internal bool Started => _order != null;

    /// <summary>True while the pass has entries left.</summary>
    internal bool Active => _order != null && _index < _order.Length;

    /// <summary>Entries handled so far (compiled, skipped, evicted or quarantined).</summary>
    internal int Done => _index;

    /// <summary>Entries in the pass snapshot.</summary>
    internal int Total => _order?.Length ?? 0;

    /// <summary>Entries whose compile was requested.</summary>
    internal int Compiled { get; private set; }

    /// <summary>Entries left alone: abstract, generic, not IL, quarantined at pass start, or Harmony-patched.</summary>
    internal int Skipped { get; private set; }

    /// <summary>Entries removed because their key no longer resolves in this build.</summary>
    internal int Evicted { get; private set; }

    /// <summary>Entries whose compile threw; they are quarantined and persisted.</summary>
    internal int Quarantined { get; private set; }

    /// <summary>Time spent in <see cref="Step"/> so far, in milliseconds.</summary>
    internal double ElapsedMilliseconds => _elapsedTicks * 1000d / Stopwatch.Frequency;

    /// <summary>Description of the first compile failure of the pass, or null.</summary>
    internal string FirstFailure => _firstFailure;

    /// <summary>Snapshots the store order and the Harmony-patched methods and arms the pass. Ignored once started.</summary>
    internal void Begin()
    {
        if (Started)
        {
            return;
        }

        _order = _store.BuildPrewarmOrder(out var quarantined);
        Skipped = quarantined;
        _patched = SnapshotPatchedMethods();
    }

    /// <summary>
    /// Handles entries until the slice is spent (at least one per call). Returns true when the pass finished during this call.
    /// </summary>
    internal bool Step(TimeSlice slice)
    {
        if (!Active)
        {
            return false;
        }

        var started = Stopwatch.GetTimestamp();
        var handled = 0;
        while (_index < _order.Length)
        {
            if (handled > 0 && slice.IsExpired())
            {
                break;
            }

            Handle(_order[_index++]);
            handled++;
        }

        _elapsedTicks += Stopwatch.GetTimestamp() - started;
        if (_index < _order.Length)
        {
            return false;
        }

        _patched = null;
        return true;
    }

    private void Handle(MethodEntry entry)
    {
        if (entry.Evicted || entry.Quarantined)
        {
            Skipped++;
            return;
        }

        if (!MethodKey.TryParse(entry.Key, out var key))
        {
            Evict(entry);
            return;
        }

        if (_keys.Resolve(key, out var method, out _) != ResolveStatus.Resolved)
        {
            Evict(entry);
            return;
        }

        if (!IsCompilable(method) || IsPatched(method))
        {
            Skipped++;
            return;
        }

        try
        {
            method.MethodHandle.GetFunctionPointer();
            Compiled++;
        }
        catch (Exception exception)
        {
            // A static constructor or the JIT itself threw. Keep the entry, never try it again, and keep going.
            _store.Quarantine(entry);
            Quarantined++;
            _firstFailure ??= entry.Key + ": " + exception.GetType().Name + ": " + exception.Message;
        }
    }

    private void Evict(MethodEntry entry)
    {
        _store.Evict(entry);
        Evicted++;
    }

    private bool IsPatched(MethodBase method) => _patched.Contains(method.MethodHandle.Value);

    /// <summary>Methods with an IL body that the JIT compiles on its own; abstract, open generic, P/Invoke, internal-call and runtime-implemented methods are not.</summary>
    private static bool IsCompilable(MethodBase method)
    {
        if (method.IsAbstract || method.ContainsGenericParameters || (method.Attributes & MethodAttributes.PinvokeImpl) != 0)
        {
            return false;
        }

        var flags = method.GetMethodImplementationFlags();
        return (flags & MethodImplAttributes.InternalCall) == 0 && (flags & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.IL;
    }

    private static HashSet<IntPtr> SnapshotPatchedMethods()
    {
        var patched = new HashSet<IntPtr>();
        foreach (var method in Harmony.GetAllPatchedMethods())
        {
            // A DynamicMethod has no runtime handle and is never a stored key.
            if (method is not DynamicMethod)
            {
                patched.Add(method.MethodHandle.Value);
            }
        }

        return patched;
    }
}
