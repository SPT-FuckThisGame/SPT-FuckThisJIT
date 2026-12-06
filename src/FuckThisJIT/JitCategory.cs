using System;

namespace FuckThisJIT;

/// <summary>Classifies a compile from its Mono full name. Pure logic.</summary>
internal static class JitCategory
{
    /// <summary>A normal or generic-instantiated method with a metadata token.</summary>
    internal const string Method = "method";

    /// <summary>The event carries neither a token nor a name.</summary>
    internal const string Unknown = "unknown";

    private const string WrapperPrefix = "(wrapper ";

    /// <summary>
    /// A compile with a token is a <see cref="Method"/>. Without a token, the name decides: Mono names wrappers
    /// <c>(wrapper &lt;kind&gt;) Type:name (args)</c>, which gives the category <c>wrapper &lt;kind&gt;</c> (dynamic methods
    /// are <c>wrapper dynamic-method</c>); any other name is a <see cref="Method"/>, no name is <see cref="Unknown"/>.
    /// </summary>
    internal static string Parse(string name, uint token)
    {
        if (token != 0)
        {
            return Method;
        }

        if (string.IsNullOrEmpty(name))
        {
            return Unknown;
        }

        if (!name.StartsWith(WrapperPrefix, StringComparison.Ordinal))
        {
            return Method;
        }

        var close = name.IndexOf(')', WrapperPrefix.Length);
        if (close <= WrapperPrefix.Length)
        {
            return Method;
        }

        return "wrapper " + name.Substring(WrapperPrefix.Length, close - WrapperPrefix.Length);
    }
}
