using System;
using System.Globalization;

namespace OpenClipboard.Core;

// Numbers address a single local history, never a remote resource. A sample
// link must not select the real clip with the same row number (or vice versa).
internal sealed class ClipLink
{
    private const string Prefix = "openclipboard://clip/", Sample = "openclipboard://demo/";
    internal long Id { get; }
    internal bool Demo { get; }
    internal string Address => (Demo ? Sample : Prefix) + Id.ToString(CultureInfo.InvariantCulture);
    internal string Query => "id:" + Id.ToString(CultureInfo.InvariantCulture);

    internal ClipLink(long id, bool demo)
    {
        if (id < 1) throw new InvalidOperationException(Words.UnsavedClip);
        Id = id;
        Demo = demo;
    }

    private static long? Number(string digits)
    {
        if (digits.Length is 0 or > 19) return null;
        foreach (char c in digits) if (c is < '0' or > '9') return null;
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    internal static ClipLink? Parse(string value)
    {
        // Do not use URI normalization here. Refuse escapes, authority
        // decorations, fragments, parameters, dot segments or trailing text.
        if (value.Length > Prefix.Length + 19) return null;
        bool sample = value.StartsWith(Sample, StringComparison.OrdinalIgnoreCase);
        if (!sample && !value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return Number(value.Substring((sample ? Sample : Prefix).Length)) is long id ? new ClipLink(id, sample) : null;
    }

    internal static ClipLink? FromArguments(string[] args) =>
        args.Length == 2 && args[0] == "--open-link" ? Parse(args[1]) : null;

    // null means ordinary text. Zero is deliberately unmatchable when the
    // query is a link for a different history.
    internal static long? Exact(string value, bool demo)
    {
        if (value.Length > 48) return null;
        if (value.StartsWith("id:", StringComparison.OrdinalIgnoreCase)) return Number(value.Substring(3));
        var link = Parse(value);
        return link == null ? null : link.Demo == demo ? link.Id : 0;
    }
}
