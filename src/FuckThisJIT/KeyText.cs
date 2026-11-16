using System.Globalization;
using System.Text;

namespace FuckThisJIT;

/// <summary>
/// Escaping and fixed-width field parsing shared by <see cref="TypeKey"/> and <see cref="MethodKey"/>. Escaped text uses
/// only <c>[A-Za-z0-9._-]</c> and <c>%XX</c> (UTF-8 bytes), so the structural characters of the key grammar
/// (<c>; , ( ) &lt; &gt; [ ] &amp; * !</c>) and TSV separators can never appear inside a component.
/// </summary>
internal static class KeyText
{
    internal const int MvidLength = 32;
    internal const int TokenLength = 8;

    /// <summary>Percent-encodes every UTF-8 byte of <paramref name="value"/> outside <c>[A-Za-z0-9._-]</c>.</summary>
    internal static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if (IsSafe(b))
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%').Append(HexDigit(b >> 4)).Append(HexDigit(b & 0xF));
            }
        }

        return builder.ToString();
    }

    /// <summary>Reverses <see cref="Escape"/>. Returns false for a truncated or non-hex escape, or for text that is not valid UTF-8.</summary>
    internal static bool TryUnescape(string value, out string result)
    {
        result = null;
        var bytes = new byte[value.Length];
        var count = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '%')
            {
                if (i + 2 >= value.Length)
                {
                    return false;
                }

                var high = HexValue(value[i + 1]);
                var low = HexValue(value[i + 2]);
                if (high < 0 || low < 0)
                {
                    return false;
                }

                bytes[count++] = (byte)((high << 4) | low);
                i += 2;
            }
            else if (c < 0x80 && IsSafe((byte)c))
            {
                bytes[count++] = (byte)c;
            }
            else
            {
                return false;
            }
        }

        try
        {
            result = new UTF8Encoding(false, true).GetString(bytes, 0, count);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        return true;
    }

    /// <summary>Parses exactly <see cref="TokenLength"/> hex digits at <paramref name="position"/> as a metadata token.</summary>
    internal static bool TryParseToken(string text, int position, out int token)
    {
        token = 0;
        if (position < 0 || position + TokenLength > text.Length)
        {
            return false;
        }

        if (!uint.TryParse(text.Substring(position, TokenLength), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        token = unchecked((int)parsed);
        return true;
    }

    /// <summary>Formats a metadata token as <see cref="TokenLength"/> lowercase hex digits.</summary>
    internal static string FormatToken(int token) => unchecked((uint)token).ToString("x8", CultureInfo.InvariantCulture);

    private static bool IsSafe(byte b) =>
        (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9') || b == '.' || b == '_' || b == '-';

    private static char HexDigit(int value) => (char)(value < 10 ? '0' + value : 'A' + value - 10);

    private static int HexValue(char c)
    {
        if (c >= '0' && c <= '9')
        {
            return c - '0';
        }

        if (c >= 'A' && c <= 'F')
        {
            return c - 'A' + 10;
        }

        return c >= 'a' && c <= 'f' ? c - 'a' + 10 : -1;
    }
}
