namespace FuckThisJIT;

/// <summary>
/// One JIT compile of a raid as it appears in the report: the native event with its name decoded, its category parsed and
/// its cache status resolved. Pure data, no game dependency.
/// </summary>
internal struct JitCompile
{
    /// <summary><see cref="CacheStatus"/> of compiles that are not methods (wrappers, dynamic methods): no cache lookup applies.</summary>
    internal const string NotApplicable = "-";

    /// <summary>The method is in the store: the prewarm pass had not reached it, or skipped it.</summary>
    internal const string Cached = "cached";

    /// <summary>The method is in the store but quarantined.</summary>
    internal const string CachedQuarantined = "cached-quarantined";

    /// <summary>The method is not in the store: a recorder would learn it.</summary>
    internal const string New = "new";

    /// <summary>The method has no stable key (generic parameters, dynamic or multi-module assemblies, invalid handle).</summary>
    internal const string Unkeyable = "unkeyable";

    /// <summary>The runtime freed the method before it could be resolved.</summary>
    internal const string Freed = "freed";

    /// <summary>The compile ended in jit_failed; the method is not resolved.</summary>
    internal const string Failed = "failed";

    /// <summary>Compile start in milliseconds since the raid telemetry started.</summary>
    internal double StartMs;

    /// <summary>0 = loading, 1 = gameplay, 2 = ending.</summary>
    internal int Stage;

    /// <summary>Compiled on the Unity main thread.</summary>
    internal bool MainThread;

    /// <summary>OS id of the compiling thread.</summary>
    internal uint ThreadId;

    /// <summary>Inclusive compile time in microseconds.</summary>
    internal long InclusiveUs;

    /// <summary>Compile time without nested compiles, in microseconds.</summary>
    internal long ExclusiveUs;

    /// <summary>The category from <see cref="JitCategory.Parse"/>.</summary>
    internal string Category;

    /// <summary>One of the cache status constants of this type.</summary>
    internal string CacheStatus;

    /// <summary>Metadata token; 0 for wrappers and dynamic methods.</summary>
    internal uint Token;

    /// <summary>Mono full name with signature; empty when none was available.</summary>
    internal string Name;

    /// <summary>Method key text when the method was resolved, else empty.</summary>
    internal string Key;
}
