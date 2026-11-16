using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FuckThisJIT;

/// <summary>
/// Build-independent identity of a type: assembly simple name, module MVID and typedef token, plus the generic arguments
/// and array/by-ref/pointer wrappers. Immutable; the text form is round-trippable and TSV-safe.
/// </summary>
/// <remarks>
/// Grammar: <c>type := base suffix*</c>, <c>base := '(' asm ';' mvid32 ';' token8 ['&lt;' type {',' type} '&gt;'] ')'</c>,
/// <c>suffix := '[]' | '[' rank ']' | '&amp;' | '*'</c>. <c>asm</c> is escaped by <see cref="KeyText"/>.
/// </remarks>
internal sealed class TypeKey : IEquatable<TypeKey>
{
    private const int MaxDepth = 64;

    private static readonly TypeKey[] NoArguments = [];

    private string _text;

    private TypeKey(TypeKeyKind kind, string assemblyName, Guid mvid, int token, TypeKey[] arguments, TypeKey element, int rank)
    {
        Kind = kind;
        AssemblyName = assemblyName;
        Mvid = mvid;
        Token = token;
        Arguments = arguments;
        Element = element;
        Rank = rank;
    }

    /// <summary>Shape of this key.</summary>
    internal TypeKeyKind Kind { get; }

    /// <summary>Assembly simple name (definitions only).</summary>
    internal string AssemblyName { get; }

    /// <summary>Module version id of the defining module (definitions only).</summary>
    internal Guid Mvid { get; }

    /// <summary>Typedef metadata token (definitions only).</summary>
    internal int Token { get; }

    /// <summary>Generic arguments of a definition; empty when not instantiated.</summary>
    internal TypeKey[] Arguments { get; }

    /// <summary>Element type of an array, by-ref or pointer key.</summary>
    internal TypeKey Element { get; }

    /// <summary>Array rank (<see cref="TypeKeyKind.Array"/> only; at least one).</summary>
    internal int Rank { get; }

    /// <summary>Creates a type definition key. <paramref name="arguments"/> may be null for a non-instantiated type.</summary>
    internal static TypeKey Definition(string assemblyName, Guid mvid, int token, TypeKey[] arguments = null)
    {
        if (string.IsNullOrEmpty(assemblyName))
        {
            throw new ArgumentException("Assembly name is required.", nameof(assemblyName));
        }

        return new TypeKey(TypeKeyKind.Definition, assemblyName, mvid, token, arguments ?? NoArguments, null, 0);
    }

    /// <summary>Creates a zero-based single-dimension array key.</summary>
    internal static TypeKey SzArray(TypeKey element) => Wrap(TypeKeyKind.SzArray, element, 1);

    /// <summary>Creates a general array key of the given rank (at least one).</summary>
    internal static TypeKey MultiArray(TypeKey element, int rank)
    {
        if (rank < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(rank));
        }

        return Wrap(TypeKeyKind.Array, element, rank);
    }

    /// <summary>Creates a by-ref key.</summary>
    internal static TypeKey ByRef(TypeKey element) => Wrap(TypeKeyKind.ByRef, element, 0);

    /// <summary>Creates a pointer key.</summary>
    internal static TypeKey Pointer(TypeKey element) => Wrap(TypeKeyKind.Pointer, element, 0);

    /// <summary>Parses a complete type key; returns false for any malformed or trailing text.</summary>
    internal static bool TryParse(string text, out TypeKey key)
    {
        key = null;
        if (text == null)
        {
            return false;
        }

        var position = 0;
        if (TryParse(text, ref position, 0, out key) && position == text.Length)
        {
            return true;
        }

        key = null;
        return false;
    }

    /// <summary>Parses a type key starting at <paramref name="position"/> and advances it past the key.</summary>
    internal static bool TryParse(string text, ref int position, int depth, out TypeKey key)
    {
        key = null;
        if (depth > MaxDepth || !TryParseBase(text, ref position, depth, out var current))
        {
            return false;
        }

        while (position < text.Length)
        {
            var c = text[position];
            if (c == '&')
            {
                current = ByRef(current);
                position++;
            }
            else if (c == '*')
            {
                current = Pointer(current);
                position++;
            }
            else if (c == '[')
            {
                var close = text.IndexOf(']', position);
                if (close < 0)
                {
                    return false;
                }

                if (close == position + 1)
                {
                    current = SzArray(current);
                }
                else
                {
                    var digits = text.Substring(position + 1, close - position - 1);
                    if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var rank) || rank < 1)
                    {
                        return false;
                    }

                    current = MultiArray(current, rank);
                }

                position = close + 1;
            }
            else
            {
                break;
            }
        }

        key = current;
        return true;
    }

    /// <summary>Parses a comma-separated list of type keys up to (and including) the closing <c>&gt;</c>.</summary>
    internal static bool TryParseList(string text, ref int position, int depth, out TypeKey[] keys)
    {
        keys = null;
        var list = new List<TypeKey>();
        while (true)
        {
            if (!TryParse(text, ref position, depth + 1, out var item))
            {
                return false;
            }

            list.Add(item);
            if (position >= text.Length)
            {
                return false;
            }

            var c = text[position++];
            if (c == '>')
            {
                keys = list.ToArray();
                return true;
            }

            if (c != ',')
            {
                return false;
            }
        }
    }

    /// <summary>Appends a comma-separated list of keys (no brackets) to <paramref name="builder"/>.</summary>
    internal static void AppendList(StringBuilder builder, TypeKey[] keys)
    {
        for (var i = 0; i < keys.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            keys[i].AppendTo(builder);
        }
    }

    /// <summary>Appends the text form of this key to <paramref name="builder"/>.</summary>
    internal void AppendTo(StringBuilder builder)
    {
        switch (Kind)
        {
            case TypeKeyKind.Definition:
                builder.Append('(').Append(KeyText.Escape(AssemblyName)).Append(';')
                    .Append(Mvid.ToString("N")).Append(';').Append(KeyText.FormatToken(Token));
                if (Arguments.Length > 0)
                {
                    builder.Append('<');
                    AppendList(builder, Arguments);
                    builder.Append('>');
                }

                builder.Append(')');
                break;
            case TypeKeyKind.SzArray:
                Element.AppendTo(builder);
                builder.Append("[]");
                break;
            case TypeKeyKind.Array:
                Element.AppendTo(builder);
                builder.Append('[').Append(Rank.ToString(CultureInfo.InvariantCulture)).Append(']');
                break;
            case TypeKeyKind.ByRef:
                Element.AppendTo(builder);
                builder.Append('&');
                break;
            default:
                Element.AppendTo(builder);
                builder.Append('*');
                break;
        }
    }

    /// <inheritdoc />
    public override string ToString()
    {
        if (_text == null)
        {
            var builder = new StringBuilder();
            AppendTo(builder);
            _text = builder.ToString();
        }

        return _text;
    }

    /// <inheritdoc />
    public bool Equals(TypeKey other) => other is not null && ToString() == other.ToString();

    /// <inheritdoc />
    public override bool Equals(object obj) => Equals(obj as TypeKey);

    /// <inheritdoc />
    public override int GetHashCode() => ToString().GetHashCode();

    private static TypeKey Wrap(TypeKeyKind kind, TypeKey element, int rank)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        return new TypeKey(kind, null, Guid.Empty, 0, NoArguments, element, rank);
    }

    private static bool TryParseBase(string text, ref int position, int depth, out TypeKey key)
    {
        key = null;
        if (position >= text.Length || text[position] != '(')
        {
            return false;
        }

        var cursor = position + 1;
        var separator = text.IndexOf(';', cursor);
        if (separator <= cursor || !KeyText.TryUnescape(text.Substring(cursor, separator - cursor), out var assemblyName))
        {
            return false;
        }

        cursor = separator + 1;
        if (cursor + KeyText.MvidLength + 1 > text.Length || text[cursor + KeyText.MvidLength] != ';'
            || !Guid.TryParseExact(text.Substring(cursor, KeyText.MvidLength), "N", out var mvid))
        {
            return false;
        }

        cursor += KeyText.MvidLength + 1;
        if (!KeyText.TryParseToken(text, cursor, out var token))
        {
            return false;
        }

        cursor += KeyText.TokenLength;
        var arguments = NoArguments;
        if (cursor < text.Length && text[cursor] == '<')
        {
            cursor++;
            if (!TryParseList(text, ref cursor, depth, out arguments))
            {
                return false;
            }
        }

        if (cursor >= text.Length || text[cursor] != ')')
        {
            return false;
        }

        position = cursor + 1;
        key = new TypeKey(TypeKeyKind.Definition, assemblyName, mvid, token, arguments, null, 0);
        return true;
    }
}
