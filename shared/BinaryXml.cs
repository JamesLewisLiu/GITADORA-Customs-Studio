using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using GfdmAudio;

namespace GitadoraAudio
{
    static class BinaryXml
    {
        const string Alphabet = "0123456789:ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz";
        const string Names = "void s8 u8 s16 u16 s32 u32 s64 u64 bin str ip4 time float double 2s8 2u8 2s16 2u16 2s32 2u32 2s64 2u64 2f 2d 3s8 3u8 3s16 3u16 3s32 3u32 3s64 3u64 3f 3d 4s8 4u8 4s16 4u16 4s32 4u32 4s64 4u64 4f 4d attr ? vs8 vu8 vs16 vu16 bool 2b 3b 4b vb";
        const string Layout = "x b B h H i I q Q x x I I f d bb BB hh HH ii II qq QQ ff dd bbb BBB hhh HHH iii III qqq QQQ fff ddd bbbb BBBB hhhh HHHH iiii IIII qqqq QQQQ ffff dddd x x bbbbbbbbbbbbbbbb BBBBBBBBBBBBBBBB hhhhhhhh HHHHHHHH b bb bbb bbbb bbbbbbbbbbbbbbbb";
        static readonly string[] Types = ("? " + Names).Split(' ');
        static readonly string[] Formats = ("x " + Layout).Split(' ');
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal static void Big(Stream output, ulong value, int size)
        {
            for (int i = size - 1; i >= 0; i--) output.WriteByte((byte)(value >> (i * 8)));
        }

        internal static void Pad(Stream stream, int alignment)
        {
            while (stream.Position % alignment != 0) stream.WriteByte(0);
        }

        internal static XElement Typed(string name, string type, object value)
        {
            return new XElement(name, new XAttribute("__type", type), value);
        }

        internal static byte[] Encode(XElement root)
        {
            using (var nodes = new MemoryStream())
            using (var data = new MemoryStream())
            using (var output = new MemoryStream())
            {
                var lanes = new long[3];
                EncodeElement(root, nodes, data, lanes);
                nodes.WriteByte(255);
                Pad(nodes, 4);
                output.Write(new byte[] { 0xa0, 0x42, 0xa0, 0x5f }, 0, 4);
                Big(output, (uint)nodes.Length, 4);
                nodes.WriteTo(output);
                Big(output, (uint)data.Length, 4);
                data.WriteTo(output);
                return output.ToArray();
            }
        }

        static void Name(Stream output, int type, string name)
        {
            if (name.Length > 255 || name.Any(c => Alphabet.IndexOf(c) < 0))
                throw new InvalidDataException("二进制 XML 不支持名称 " + name);
            output.WriteByte((byte)type);
            output.WriteByte((byte)name.Length);
            int bits = 0, buffer = 0;
            foreach (char c in name)
            {
                buffer = (buffer << 6) | Alphabet.IndexOf(c);
                bits += 6;
                if (bits >= 8) { bits -= 8; output.WriteByte((byte)(buffer >> bits)); }
            }
            if (bits != 0) output.WriteByte((byte)(buffer << (8 - bits)));
        }

        static void EncodeElement(XElement element, Stream nodes, Stream data, long[] lanes)
        {
            string typeName = (string)element.Attribute("__type");
            string value = String.Concat(element.Nodes().OfType<XText>().Select(t => t.Value));
            if (typeName == null) typeName = String.IsNullOrWhiteSpace(value) ? "void" : "str";
            int type = Array.IndexOf(Types, typeName);
            int count;
            var array = element.Attribute("__count");
            if (type <= 0 || type == 46 || (array != null && (!Int32.TryParse(array.Value, out count) || count < 0 || type == 1 || type == 10 || type == 11)))
                throw new InvalidDataException("未知或无效的二进制 XML 类型 " + typeName);
            Name(nodes, type | (array == null ? 0 : 64), element.Name.ToString());
            if (type != 1)
            {
                byte[] bytes = EncodeValue(type, value, array == null ? 1 : Int32.Parse(array.Value, Invariant));
                if (array == null && type != 10 && type != 11)
                {
                    int width = bytes.Length;
                    if (width <= 2)
                    {
                        long end = data.Length;
                        if ((lanes[width] & 3) == 0) lanes[width] = end;
                        data.Position = lanes[width];
                        data.Write(bytes, 0, width);
                        lanes[width] += width;
                        data.Position = data.Length;
                    }
                    else data.Write(bytes, 0, width);
                    Pad(data, 4);
                }
                else Variable(data, bytes);
            }
            foreach (var attribute in element.Attributes().Where(a => a.Name != "__type" && a.Name != "__count" && a.Name != "__size").OrderBy(a => a.Name.ToString(), StringComparer.Ordinal))
            {
                Name(nodes, 46, attribute.Name.ToString());
                Variable(data, Encoding.UTF8.GetBytes(attribute.Value + '\0'));
            }
            foreach (var child in element.Elements()) EncodeElement(child, nodes, data, lanes);
            nodes.WriteByte(254);
        }

        static void Variable(Stream output, byte[] data)
        {
            Big(output, (uint)data.Length, 4);
            output.Write(data, 0, data.Length);
            Pad(output, 4);
        }

        static int Width(char type)
        {
            switch (type)
            {
                case 'b': case 'B': return 1;
                case 'h': case 'H': return 2;
                case 'q': case 'Q': case 'd': return 8;
                default: return 4;
            }
        }

        static byte[] EncodeValue(int type, string value, int count)
        {
            if (type == 11) return Encoding.UTF8.GetBytes(value + '\0');
            if (type == 10)
            {
                string hex = String.Concat(value.Where(c => !Char.IsWhiteSpace(c)));
                if ((hex.Length & 1) != 0) throw new InvalidDataException("二进制 XML 十六进制值长度无效。");
                return Enumerable.Range(0, hex.Length / 2).Select(i => Byte.Parse(hex.Substring(2 * i, 2), NumberStyles.HexNumber, Invariant)).ToArray();
            }
            var values = value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            string format = Formats[type];
            if ((long)format.Length * count != values.Length) throw new InvalidDataException("二进制 XML 元素数目与类型不符。");
            using (var output = new MemoryStream())
            {
                for (int i = 0; i < values.Length; i++)
                {
                    char c = format[i % format.Length];
                    string item = values[i];
                    ulong bits;
                    if (type == 12)
                    {
                        var ip = System.Net.IPAddress.Parse(item).GetAddressBytes();
                        if (ip.Length != 4) throw new InvalidDataException("此字段只支持 IPv4。");
                        output.Write(ip, 0, 4);
                        continue;
                    }
                    if (c == 'f') bits = BitConverter.ToUInt32(BitConverter.GetBytes(Single.Parse(item, Invariant)), 0);
                    else if (c == 'd') bits = BitConverter.ToUInt64(BitConverter.GetBytes(Double.Parse(item, Invariant)), 0);
                    else if (c == 'b') bits = unchecked((ulong)(item == "true" ? 1 : item == "false" ? 0 : SByte.Parse(item, Invariant)));
                    else if (c == 'h') bits = unchecked((ulong)Int16.Parse(item, Invariant));
                    else if (c == 'i') bits = unchecked((ulong)Int32.Parse(item, Invariant));
                    else if (c == 'q') bits = unchecked((ulong)Int64.Parse(item, Invariant));
                    else if (c == 'B') bits = Byte.Parse(item, Invariant);
                    else if (c == 'H') bits = UInt16.Parse(item, Invariant);
                    else if (c == 'I') bits = UInt32.Parse(item, Invariant);
                    else bits = UInt64.Parse(item, Invariant);
                    Big(output, bits, Width(c));
                }
                return output.ToArray();
            }
        }

        internal static XElement Decode(byte[] bytes)
        {
            XElement root = null;
            var stack = new List<XElement>();
            Kbin.Walk(bytes, (e, level) =>
            {
                while (stack.Count > level) stack.RemoveAt(stack.Count - 1);
                var element = new XElement(e.Name);
                if (level == 0)
                {
                    if (root != null) throw new InvalidDataException("二进制 XML 包含多个根节点。");
                    root = element;
                }
                else stack[level - 1].Add(element);
                stack.Add(element);
                if (e.Type == 1) return;
                element.SetAttributeValue("__type", Types[e.Type]);
                if (e.Type == 11) { element.Value = Kbin.Text(bytes, e); return; }
                if (e.Type == 10)
                {
                    element.SetAttributeValue("__size", e.Size);
                    element.Value = BitConverter.ToString(bytes, e.Offset, e.Size).Replace("-", "").ToLowerInvariant();
                    return;
                }
                string format = Formats[e.Type];
                int width = format.Sum(c => Width(c));
                if (e.Size % width != 0) throw new InvalidDataException("二进制 XML 数组长度无效。");
                int count = e.Size / width;
                if (e.Array) element.SetAttributeValue("__count", count);
                var fields = new List<string>(count * format.Length);
                int offset = e.Offset;
                for (int i = 0; i < count; i++)
                    foreach (char c in format)
                    {
                        int size = Width(c);
                        ulong number = 0;
                        for (int j = 0; j < size; j++) number = (number << 8) | bytes[offset + j];
                        if (e.Type == 12) fields.Add(String.Join(".", bytes.Skip(offset).Take(4)));
                        else if (c == 'f') fields.Add(BitConverter.ToSingle(BitConverter.GetBytes((uint)number), 0).ToString("R", Invariant));
                        else if (c == 'd') fields.Add(BitConverter.ToDouble(BitConverter.GetBytes(number), 0).ToString("R", Invariant));
                        else if (c == 'b') fields.Add(unchecked((sbyte)number).ToString(Invariant));
                        else if (c == 'h') fields.Add(unchecked((short)number).ToString(Invariant));
                        else if (c == 'i') fields.Add(unchecked((int)number).ToString(Invariant));
                        else if (c == 'q') fields.Add(unchecked((long)number).ToString(Invariant));
                        else fields.Add(number.ToString(Invariant));
                        offset += size;
                    }
                element.Value = String.Join(" ", fields);
            }, (e, level) =>
            {
                if (level == 0) throw new InvalidDataException("二进制 XML 属性缺少所属节点。");
                stack[level - 1].SetAttributeValue(e.Name, Kbin.Text(bytes, e));
            });
            if (root == null) throw new InvalidDataException("二进制 XML 缺少根节点。");
            return root;
        }
    }
}
