using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace OpenClipboard.Core;

internal static partial class PropertyList
{
    // Reference for the binary layout and object markers
    // https://github.com/apple-oss-distributions/CF/blob/main/CFBinaryPList.c
    // bplist00 object table. Refer only to the numeric offsets in this byte
    // array. Every object has an upper bound independent of its size marker.
    private sealed class BinaryReader(byte[] data, Budget budget)
    {
        private int[] offsets = [], ends = [];
        private int reference;
        private readonly HashSet<int> path = [];

        private static void Require(int position, int length, int limit)
        {
            if (length < 0 || position < 0 || position > limit - length) throw Invalid();
        }

        private ulong Unsigned(int position, int width, int limit)
        {
            if (width is < 1 or > 8) throw Invalid();
            Require(position, width, limit);
            ulong value = 0;
            for (int i = 0; i < width; ++i) value = (value << 8) | data[position + i];
            return value;
        }

        private int Index(int position, int width, int limit) => checked((int)Unsigned(position, width, limit));

        internal object Read()
        {
            if (data.Length < 42 || !Binary(data) || data[6] != '0' || data[7] != '0') throw Invalid();
            // Accept up to one allocator alignment unit of zero padding,
            // only if the offset table still ends exactly at the trailer.
            for (int end = data.Length; end >= Math.Max(42, data.Length - 16); --end)
            {
                if (end < data.Length && data[end] != 0) break;
                int trailer = end - 32;
                int width = data[trailer + 6];
                reference = data[trailer + 7];
                if (width is < 1 or > 8 || reference is < 1 or > 8) continue;
                ulong size = Unsigned(trailer + 8, 8, end);
                ulong root = Unsigned(trailer + 16, 8, end);
                ulong table = Unsigned(trailer + 24, 8, end);
                if (table < 9 || table >= (ulong)trailer || size == 0 || size > table - 8 ||
                    root >= size || table + size * (ulong)width != (ulong)trailer ||
                    reference < 8 && size > 1UL << (reference * 8)) continue;

                // A large image usually has only a handful of objects.
                // Bound storage by object count, independent of blob sizes.
                if (size > (ulong)budget.MaxObjects) throw Invalid();
                offsets = new int[(int)size];
                ends = new int[offsets.Length];
                var indices = new int[offsets.Length];
                for (int i = 0; i < offsets.Length; ++i)
                {
                    int offset = Index((int)table + i * width, width, trailer);
                    if (offset < 8 || offset >= (int)table) throw Invalid();
                    offsets[i] = offset;
                    indices[i] = i;
                }
                Array.Sort(indices, (a, b) => offsets[a].CompareTo(offsets[b]));
                int next = (int)table;
                for (int i = indices.Length - 1; i >= 0; --i)
                {
                    int index = indices[i];
                    if (offsets[index] >= next) throw Invalid();
                    ends[index] = next;
                    next = offsets[index];
                }
                return Value((int)root, 0);
            }
            throw Invalid();
        }

        private int Length(int small, ref int position, int end)
        {
            if (small < 15) return small;
            Require(position, 1, end);
            int code = data[position++];
            if (code is < 0x10 or > 0x13) throw Invalid();
            int width = 1 << (code & 15);
            int length = Index(position, width, end);
            position += width;
            return length;
        }

        private int Reference(int position, int end)
        {
            int index = Index(position, reference, end);
            if (index >= offsets.Length) throw Invalid();
            return index;
        }

        private object StringAt(int index)
        {
            int offset = offsets[index], end = ends[index], code = data[offset], position = offset + 1;
            int type = code >> 4;
            if (type is not (5 or 6 or 7)) throw Invalid();
            int length = Length(code & 15, ref position, end);
            int bytes = type == 6 ? checked(length * 2) : length;
            Require(position, bytes, end);
            if (!budget.Charge(length)) return End;
            if (type == 5)
            {
                for (int i = 0; i < bytes; ++i)
                    if (data[position + i] > 127) throw Invalid();
                return Encoding.ASCII.GetString(data, position, bytes);
            }
            return (type == 6 ? Big : Utf8).GetString(data, position, bytes);
        }

        private object Value(int index, int depth)
        {
            if (!budget.Enter(depth)) return End;
            int offset = offsets[index], end = ends[index], position = offset + 1;
            int code = data[offset], type = code >> 4, small = code & 15;
            switch (code)
            {
                case 0x00: return new Scalar("null");
                case 0x08: return Boolean(false);
                case 0x09: return Boolean(true);
                case 0x22:
                    float number = BitConverter.ToSingle(BitConverter.GetBytes((uint)Unsigned(position, 4, end)), 0);
                    if (float.IsNaN(number) || float.IsInfinity(number)) throw Invalid();
                    return new Scalar(number.ToString("R", Stable));
                case 0x23: case 0x33:
                    double value = BitConverter.Int64BitsToDouble(unchecked((long)Unsigned(position, 8, end)));
                    return code == 0x23 ? Real(value) : Date(new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(value));
            }
            if (type == 1 && small <= 4)
            {
                int width = 1 << small;
                Require(position, width, end);
                if (width == 16)
                {
                    byte[] reversed = new byte[16];
                    for (int i = 0; i < 16; ++i) reversed[i] = data[position + 15 - i];
                    return new Scalar(new BigInteger(reversed).ToString(Stable), integer: true);
                }
                var n = Unsigned(position, width, end);
                return new Scalar(width == 8 ? unchecked((long)n).ToString(Stable) : n.ToString(Stable), integer: true);
            }
            if (type == 8)
            {
                ulong uid = Unsigned(position, small + 1, end);
                return new Scalar("UID(" + uid.ToString(Stable) + ")", uid: uid);
            }
            if (type is 5 or 6 or 7) return StringAt(index);
            int length = Length(small, ref position, end);
            if (type == 4)
            {
                Require(position, length, end);
                return budget.Data(data, position, length);
            }
            if (type is not (10 or 13) || !path.Add(index)) throw Invalid();
            try
            {
                int span = checked(length * reference);
                Require(position, type == 10 ? span : checked(2 * span), end);
                if (type == 10)
                {
                    var array = new List<object>();
                    for (int i = 0; i < length && !budget.Cut; ++i)
                        array.Add(Value(Reference(position + i * reference, end), depth + 1));
                    return array;
                }
                var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
                for (int i = 0; i < length && !budget.Cut; ++i)
                {
                    int key = Reference(position + i * reference, end);
                    if (StringAt(key) is not string name) break;
                    int child = Reference(position + span + i * reference, end);
                    fields.Add(name, Value(child, depth + 1));
                }
                return fields;
            }
            finally { path.Remove(index); }
        }
    }
}
