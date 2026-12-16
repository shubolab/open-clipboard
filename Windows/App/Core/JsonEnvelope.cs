using System;
using System.IO;
using System.Text;

namespace OpenClipboard.Core;

internal static class JsonEnvelope
{
    // The .NET Framework JSON reader stops after the first document and
    // reports EOF even for "{}{}". Check framing on the same bounded bytes
    // before deserializing. Strings may contain escaped quotes and brackets.
    internal static int Start(byte[] data)
    {
        new UTF8Encoding(false, true).GetCharCount(data);
        int start = data.Length >= 3 && data[0] == 0xef && data[1] == 0xbb && data[2] == 0xbf ? 3 : 0;
        var ends = new char[12];
        int level = 0;
        bool quoted = false, complete = false;
        for (int i = start; i < data.Length; i++)
        {
            char c = (char)data[i];
            if (quoted)
            {
                if (c == '\\') i++;
                else if (c == '"') quoted = false;
                else if (c < 32) throw Invalid();
                continue;
            }
            if (c is ' ' or '\t' or '\r' or '\n') continue;
            if (complete || level == 0 && c != '{') throw Invalid();
            switch (c)
            {
                case '"': quoted = true; break;
                case '{':
                case '[':
                    if (level == ends.Length) throw Invalid();
                    ends[level++] = c == '{' ? '}' : ']';
                    break;
                case '}':
                case ']':
                    if (ends[--level] != c) throw Invalid();
                    complete = level == 0;
                    break;
            }
        }
        if (!complete) throw Invalid();
        return start;
    }

    private static InvalidDataException Invalid() => new("请选择完整、仅包含一份数据的 UTF-8 JSON 文件。");
}
