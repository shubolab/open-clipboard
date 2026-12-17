using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace OpenClipboard.Core;

internal static partial class PropertyList
{
    // Write the narrow Swift ClipboardPayload shape. Emit children before
    // their containers and reference only values within this object table.
    internal static byte[] EncodeClipboard((string Type, byte[] Data)[][] items, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (items.Length is < 1 or > 1024 || items.Any(item => item.Length is < 1 or > 128) ||
            items.Sum(item => item.Sum(value => (long)value.Data.Length)) > ArchiveLimit) throw Invalid();

        var nodes = new List<Action>();
        var literals = new Dictionary<string,int>(StringComparer.Ordinal);
        using var output = new MemoryStream();
        void Byte(int number) => output.WriteByte((byte)number);
        void BigEndian(int value, int bytes)
        {
            for (int i = bytes - 1; i >= 0; --i) Byte(i >= 4 ? 0 : value >> (8 * i));
        }
        void Header(int marker, int size)
        {
            Byte(marker | Math.Min(size, 15));
            if (size < 15) return;
            if (size < 256) { Byte(0x10); Byte(size); }
            else if (size < 65536) { Byte(0x11); BigEndian(size, 2); }
            else { Byte(0x12); BigEndian(size, 4); }
        }
        int Node(Action write)
        {
            if (nodes.Count >= 16384) throw Invalid();
            nodes.Add(write);
            return nodes.Count - 1;
        }
        int Literal(string value)
        {
            if (literals.TryGetValue(value, out int existing)) return existing;
            if (value.Length is 0 or > 512 || value.Any(c => c < 32 || c > 126)) throw Invalid();
            var ascii = Encoding.ASCII.GetBytes(value);
            return literals[value] = Node(() => { Header(0x50, ascii.Length); output.Write(ascii, 0, ascii.Length); });
        }
        int Blob(byte[] data) => Node(() => { Header(0x40, data.Length); output.Write(data, 0, data.Length); });
        int Container(int marker, int[] references) => Node(() =>
        {
            Header(marker, marker == 0xd0 ? references.Length / 2 : references.Length);
            foreach (int child in references) BigEndian(child, nodes.Count < 256 ? 1 : 2);
        });
        int Field(string name, int child) => Container(0xd0, [Literal(name), child]);
        int Item((string Type, byte[] Data)[] values) => Field("representations", Container(0xa0,
            values.Select(rep => Container(0xd0, [Literal("type"), Literal("data"), Literal(rep.Type), Blob(rep.Data)])).ToArray()));
        int root = Field("items", Container(0xa0, items.Select(Item).ToArray()));
        output.Write(Encoding.ASCII.GetBytes("bplist00"), 0, 8);
        var offsets = new int[nodes.Count];
        for (int i = 0; i < nodes.Count; ++i)
        {
            token.ThrowIfCancellationRequested();
            offsets[i] = (int)output.Position;
            nodes[i]();
        }
        int table = (int)output.Position;
        int width = table < 256 ? 1 : table < 65536 ? 2 : 4;
        foreach (int offset in offsets) BigEndian(offset, width);
        BigEndian(0, 6);
        Byte(width);
        Byte(nodes.Count < 256 ? 1 : 2);
        BigEndian(nodes.Count, 8);
        BigEndian(root, 8);
        BigEndian(table, 8);
        if (output.Length > ArchiveLimit) throw Invalid();
        return output.ToArray();
    }
}
