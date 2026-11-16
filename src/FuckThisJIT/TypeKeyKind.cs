namespace FuckThisJIT;

/// <summary>Shape of a <see cref="TypeKey"/>.</summary>
internal enum TypeKeyKind
{
    /// <summary>A type definition, optionally instantiated with generic arguments.</summary>
    Definition,

    /// <summary>A zero-based single-dimension array (<c>T[]</c>).</summary>
    SzArray,

    /// <summary>Any other array (<c>T[,]</c>, or a rank-one array with arbitrary bounds).</summary>
    Array,

    /// <summary>A managed reference (<c>T&amp;</c>).</summary>
    ByRef,

    /// <summary>An unmanaged pointer (<c>T*</c>).</summary>
    Pointer
}
