using System;
using System.Text;

namespace FuckThisJIT;

/// <summary>
/// Build-independent identity of a compiled method: assembly simple name, module MVID and metadata token of the method
/// definition, plus the generic arguments of the declaring type and of the method itself. Immutable; the text form is
/// round-trippable and TSV-safe.
/// </summary>
/// <remarks>
/// Grammar: <c>asm ';' mvid32 ';' token8 ['&lt;' types '&gt;'] ['!&lt;' types '&gt;']</c>; the first list holds the
/// declaring type's generic arguments, the second the method's. Component rules are those of <see cref="TypeKey"/>.
/// </remarks>
internal sealed class MethodKey : IEquatable<MethodKey>
{
    private static readonly TypeKey[] NoArguments = [];

    private string _text;

    /// <summary>Creates a method key. Null argument arrays mean "none".</summary>
    internal MethodKey(string assemblyName, Guid mvid, int token, TypeKey[] typeArguments = null, TypeKey[] methodArguments = null)
    {
        if (string.IsNullOrEmpty(assemblyName))
        {
            throw new ArgumentException("Assembly name is required.", nameof(assemblyName));
        }

        AssemblyName = assemblyName;
        Mvid = mvid;
        Token = token;
        TypeArguments = typeArguments ?? NoArguments;
        MethodArguments = methodArguments ?? NoArguments;
    }

    /// <summary>Assembly simple name of the defining assembly.</summary>
    internal string AssemblyName { get; }

    /// <summary>Module version id of the defining module.</summary>
    internal Guid Mvid { get; }

    /// <summary>Metadata token of the method definition.</summary>
    internal int Token { get; }

    /// <summary>Generic arguments of the declaring type, including those inherited by nested types.</summary>
    internal TypeKey[] TypeArguments { get; }

    /// <summary>Generic arguments of the method.</summary>
    internal TypeKey[] MethodArguments { get; }

    /// <summary>Parses a complete method key; returns false for any malformed or trailing text.</summary>
    internal static bool TryParse(string text, out MethodKey key)
    {
        key = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var separator = text.IndexOf(';');
        if (separator <= 0 || !KeyText.TryUnescape(text.Substring(0, separator), out var assemblyName))
        {
            return false;
        }

        var cursor = separator + 1;
        if (cursor + KeyText.MvidLength > text.Length
            || !Guid.TryParseExact(text.Substring(cursor, KeyText.MvidLength), "N", out var mvid))
        {
            return false;
        }

        cursor += KeyText.MvidLength;
        if (cursor >= text.Length || text[cursor] != ';')
        {
            return false;
        }

        cursor++;
        if (!KeyText.TryParseToken(text, cursor, out var token))
        {
            return false;
        }

        cursor += KeyText.TokenLength;
        var typeArguments = NoArguments;
        var methodArguments = NoArguments;
        if (cursor < text.Length && text[cursor] == '<')
        {
            cursor++;
            if (!TypeKey.TryParseList(text, ref cursor, 0, out typeArguments))
            {
                return false;
            }
        }

        if (cursor + 1 < text.Length && text[cursor] == '!' && text[cursor + 1] == '<')
        {
            cursor += 2;
            if (!TypeKey.TryParseList(text, ref cursor, 0, out methodArguments))
            {
                return false;
            }
        }

        if (cursor != text.Length)
        {
            return false;
        }

        key = new MethodKey(assemblyName, mvid, token, typeArguments, methodArguments);
        return true;
    }

    /// <inheritdoc />
    public override string ToString()
    {
        if (_text == null)
        {
            var builder = new StringBuilder();
            builder.Append(KeyText.Escape(AssemblyName)).Append(';').Append(Mvid.ToString("N")).Append(';').Append(KeyText.FormatToken(Token));
            if (TypeArguments.Length > 0)
            {
                builder.Append('<');
                TypeKey.AppendList(builder, TypeArguments);
                builder.Append('>');
            }

            if (MethodArguments.Length > 0)
            {
                builder.Append("!<");
                TypeKey.AppendList(builder, MethodArguments);
                builder.Append('>');
            }

            _text = builder.ToString();
        }

        return _text;
    }

    /// <inheritdoc />
    public bool Equals(MethodKey other) => other is not null && ToString() == other.ToString();

    /// <inheritdoc />
    public override bool Equals(object obj) => Equals(obj as MethodKey);

    /// <inheritdoc />
    public override int GetHashCode() => ToString().GetHashCode();
}
