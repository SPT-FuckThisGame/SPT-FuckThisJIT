namespace FuckThisJIT;

/// <summary>Outcome of turning a <see cref="MethodKey"/> or <see cref="TypeKey"/> back into a runtime object.</summary>
internal enum ResolveStatus
{
    /// <summary>The key resolved to a live method or type.</summary>
    Resolved,

    /// <summary>The assembly is not loaded and cannot be loaded by simple name.</summary>
    AssemblyUnavailable,

    /// <summary>The assembly is present but its module version id differs from the key (a different build).</summary>
    MvidMismatch,

    /// <summary>The token or generic arguments no longer resolve in the module.</summary>
    Unresolvable
}
