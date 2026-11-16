using System;

namespace FuckThisJIT.Tests;

/// <summary>Builders for synthetic keys used by the store and key tests.</summary>
internal static class TestKeys
{
    internal static readonly Guid Mvid = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    internal static TypeKey Type(string assembly, int token, params TypeKey[] arguments) =>
        TypeKey.Definition(assembly, Mvid, token, arguments);

    /// <summary>Text of a plain method key; distinct <paramref name="token"/> values give distinct keys.</summary>
    internal static string Method(int token) => new MethodKey("Assembly-CSharp", Mvid, token).ToString();
}
