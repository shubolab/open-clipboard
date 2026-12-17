using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpenClipboard.Core;

internal sealed partial class StyledText
{
    private enum Destination { Body, Fonts, Colors, Omit }

    private struct RtfState
    {
        internal LetterStyle Style;
        internal int Fallback, Font;
        internal Destination Target;
        internal bool Hidden;
    }

    // Consume the small text subset of RTF directly. In particular, do not
    // call TextRange.Load or RichEdit on data copied from another process.
    private static StyledText ParseRtf(byte[] data, bool strict = false, EmbeddedPictures? pictures = null)
    {
        if (strict && (data.Length < 8 || data[5] != '1' || data[6] is >= 48 and <= 57))
            throw new InvalidDataException();
        var output = new Builder();
        var stack = new Stack<RtfState>();
        var state = new RtfState { Fallback = 1 };
        var colors = new List<int?>();
        var fonts = new Dictionary<int, TypefaceKind>();
        var name = new StringBuilder();
        int r = -1, g = -1, b = -1, skip = 0, tokens = 0;
        Encoding Page(int number) => strict
            ? Encoding.GetEncoding(number, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
            : Encoding.GetEncoding(number);
        Encoding codepage = Page(1252);
        var buffer = new byte[4096];
        int size = 0;

        void Literal(char c)
        {
            switch (state.Target)
            {
                case Destination.Colors when c == ';':
                    if (colors.Count > 512) throw new InvalidDataException();
                    colors.Add(r is >= 0 and <= 255 && g is >= 0 and <= 255 && b is >= 0 and <= 255 ? (r << 16 | g << 8 | b) : null);
                    r = g = b = -1;
                    break;
                case Destination.Fonts:
                    if (c == ';')
                    {
                        if (fonts.Count > 512) throw new InvalidDataException();
                        fonts[state.Font] = LetterStyle.Family(name.ToString());
                        name.Clear();
                    }
                    else if (name.Length < 128) name.Append(c);
                    break;
                case Destination.Body when !state.Hidden: output.Add(c, state.Style); break;
            }
        }

        void Flush()
        {
            if (size == 0) return;
            if (state.Target != Destination.Omit)
                foreach (char c in codepage.GetString(buffer, 0, size)) Literal(c);
            size = 0;
        }

        void Byte(byte value)
        {
            if (skip > 0) { skip--; return; }
            if (state.Target == Destination.Omit) return;
            // Do not split a DBCS or UTF-8 code point at a fixed buffer
            // boundary. Input has already passed the text attachment cap.
            if (size == buffer.Length) Array.Resize(ref buffer, Math.Min(buffer.Length * 2, data.Length));
            buffer[size++] = value;
        }

        int? ColorAt(int n) => n >= 0 && n < colors.Count ? colors[n] : null;
        int last = data.Length;
        while (last > 0 && data[last - 1] is 0 or 9 or 10 or 13 or 32) last--;
        for (int i = 0; i < last;)
        {
            char c = (char)data[i++];
            if (c is '\r' or '\n') continue;
            if (c is '{' or '}')
            {
                Flush();
                skip = 0;
                if (c == '{')
                {
                    if (stack.Count >= 96) throw new InvalidDataException();
                    stack.Push(state);
                }
                else
                {
                    if (stack.Count == 0) throw new InvalidDataException();
                    state = stack.Pop();
                    if (stack.Count == 0 && i < last) throw new InvalidDataException();
                }
                continue;
            }
            if (c != '\\') { Byte((byte)c); continue; }
            if (i >= last) throw new InvalidDataException();
            c = (char)data[i++];
            if (c == '\'')
            {
                if (i + 2 > last || !byte.TryParse(Encoding.ASCII.GetString(data, i, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
                    throw new InvalidDataException();
                Byte(value);
                i += 2;
                continue;
            }
            if (c is '\\' or '{' or '}') { Byte((byte)c); continue; }
            Flush();
            if (++tokens > 262144) throw new InvalidDataException();
            if (!IsLetter(c))
            {
                if (c == '*') state.Target = Destination.Omit;
                else if (skip > 0) skip--;
                else if (c == '~') Literal('\u00A0');
                else if (c == '_') Literal('\u2011');
                else if (c == '-') Literal('\u00AD');
                else if (c is '\r' or '\n') Literal('\n');
                continue;
            }

            int from = i - 1;
            while (i < last && IsLetter((char)data[i])) i++;
            if (i - from > 64) throw new InvalidDataException();
            string word = Encoding.ASCII.GetString(data, from, i - from);
            bool negative = i < last && data[i] == '-';
            if (negative) i++;
            int n = 0;
            bool number = i < last && data[i] is >= 48 and <= 57;
            while (i < last && data[i] is >= 48 and <= 57)
            {
                if (n > 100000000) throw new InvalidDataException();
                n = n * 10 + data[i++] - 48;
            }
            if (negative) n = -n;
            if (i < last && data[i] == ' ') i++;
            if (word == "bin") throw new InvalidDataException();
            if (state.Target == Destination.Omit) continue;
            if (skip > 0) { skip--; continue; }
            bool on = !number || n != 0;
            if (pictures != null && state.Target == Destination.Body && !state.Hidden)
            {
                if (word == "pict")
                {
                    if (number || negative || stack.Count < 2 || from < 2 || data[from - 2] != '{')
                        throw ImageGroup.Invalid();
                    pictures.Pict(data, ref i, last, output.Length);
                }
                else if (word is "object" or "shp" or "shppict" or "nonshppict" or "objdata")
                    throw ImageGroup.Invalid();
            }
            switch (word)
            {
                case "fonttbl": state.Target = Destination.Fonts; break;
                case "colortbl": state.Target = Destination.Colors; break;
                case "stylesheet": case "info": case "generator": case "header": case "footer": case "headerl":
                case "headerr": case "footerl": case "footerr": case "filetbl": case "listtable": case "listoverridetable":
                case "object": case "pict": case "shp": case "shppict": case "nonshppict": case "fldinst":
                case "themedata": case "datastore": case "xmlnstbl": case "annotation": case "footnote":
                case "pntext": case "listtext": case "headerf": case "footerf": case "objdata":
                    state.Target = Destination.Omit;
                    break;
                case "v": state.Hidden = on; break;
                case "red": r = n; break;
                case "green": g = n; break;
                case "blue": b = n; break;
                case "ansicpg":
                    if (n is 874 or 932 or 936 or 949 or 950 or 65001 or >= 1250 and <= 1258)
                        codepage = Page(n);
                    else if (strict) throw new InvalidDataException();
                    break;
                case "uc": if (n is < 0 or > 16) throw new InvalidDataException(); state.Fallback = n; break;
                case "u":
                    if (n is < -32768 or > 65535) throw new InvalidDataException();
                    Literal(unchecked((char)n));
                    skip = state.Fallback;
                    break;
                case "f":
                    if (state.Target == Destination.Fonts) { state.Font = n; name.Clear(); }
                    else state.Style.Face = fonts.TryGetValue(n, out var face) ? face : default;
                    break;
                case "fs": if (n > 0) state.Style.HalfPoints = LetterStyle.ClampSize(n); break;
                case "cf": state.Style.Ink = ColorAt(n); break;
                case "highlight": case "cb": case "chcbpat": state.Style.Paper = ColorAt(n); break;
                case "b": state.Style.Bold = on; break;
                case "i": state.Style.Italic = on; break;
                case "ul": case "uldb": case "uld": case "ulwave": state.Style.Underline = on; break;
                case "ulnone": state.Style.Underline = false; break;
                case "strike": state.Style.Strike = on; break;
                case "plain": state.Style = default; state.Hidden = false; break;
                case "line": case "par": case "row": Literal('\r'); Literal('\n'); break;
                case "tab": case "cell": Literal('\t'); break;
                case "emdash": Literal('—'); break;
                case "endash": Literal('–'); break;
                case "lquote": Literal('‘'); break;
                case "rquote": Literal('’'); break;
                case "ldblquote": Literal('“'); break;
                case "rdblquote": Literal('”'); break;
                case "bullet": Literal('•'); break;
            }
        }
        if (stack.Count != 0 || size > 0) throw new InvalidDataException();
        return output.Build();
    }

    private static bool IsLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
}
