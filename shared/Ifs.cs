using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GfdmAudio;

namespace GitadoraAudio
{
    sealed class Asset
    {
        public readonly string FilePath, Name;
        public readonly long Offset, Length;
        public Asset(string path, string name, long offset, long length)
        {
            FilePath = path; Name = name; Offset = offset; Length = length;
        }
        public static Asset Loose(string path) { return new Asset(path, Path.GetFileName(path), 0, -1); }
        public string Source { get { return Length < 0 ? FilePath : Path.GetFileName(FilePath) + "  ›  " + Name; } }
        int SeekToData(FileStream stream)
        {
            long length = Length < 0 ? stream.Length : Length;
            if (Offset < 0 || length > 64L * 1024 * 1024 || length > stream.Length - Offset)
                throw new InvalidDataException("文件或成员长度超出范围：" + Source);
            stream.Position = Offset;
            return (int)length;
        }

        // Verify an on-disk member without allocating a second copy of an entire bank.
        internal bool ContentEquals(byte[] expected)
        {
            using (var stream = File.OpenRead(FilePath))
            {
                int length = SeekToData(stream);
                if (length != expected.Length) return false;
                var buffer = new byte[Math.Min(length, 65536)];
                int offset = 0;
                while (offset < length)
                {
                    int read = stream.Read(buffer, 0, Math.Min(buffer.Length, length - offset));
                    if (read == 0) throw new EndOfStreamException(Source);
                    for (int i = 0; i < read; i++)
                        if (buffer[i] != expected[offset + i]) return false;
                    offset += read;
                }
                return true;
            }
        }

        public byte[] Read()
        {
            using (var stream = File.OpenRead(FilePath))
            using (var reader = new BinaryReader(stream))
            {
                int length = SeekToData(stream);
                byte[] bytes = reader.ReadBytes(length);
                if (bytes.Length != length) throw new EndOfStreamException(Source);
                return bytes;
            }
        }
    }

    static class Ifs
    {
        public static bool Placeholder(string path)
        {
            if (new FileInfo(path).Length != 1024) return false;
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream))
                return reader.ReadUInt64() == 0x5704892357084932UL;
        }

        public static List<Asset> Members(string path)
        {
            var members = new List<Asset>();
            long limit;
            byte[] content;
            int payload;
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream))
            {
                limit = stream.Length;
                var header = reader.ReadBytes(20);
                if (header.Length < 20 || Bin.Big(header, 0) != 0x6cad8f89 ||
                    (header[4] ^ header[6]) != 255 || (header[5] ^ header[7]) != 255)
                    throw new InvalidDataException("无法读取 IFS 文件头：" + Path.GetFileName(path));
                int start = ((header[4] << 8) | header[5]) > 1 ? 36 : 20;
                payload = Bin.Big(header, 16);
                if (payload <= start || payload > Math.Min(16 * 1024 * 1024, limit))
                    throw new InvalidDataException("IFS 成员目录超出范围。");
                stream.Position = start;
                content = reader.ReadBytes(payload - start);
            }
            var stack = new List<string>();
            Asset pending = null;
            int pendingLevel = 0;
            Action addLocal = () =>
            {
                if (pending.Offset < payload || pending.Length < 0 || pending.Length > limit - pending.Offset)
                    throw new InvalidDataException("IFS 成员超出文件范围：" + pending.Name);
                members.Add(pending);
            };
            Kbin.Walk(content, (entry, level) =>
            {
                // A tuple with a child is not a local member. Split archives use a child
                // named "i" to refer to the corresponding entry in their main archive.
                if (pending != null && level <= pendingLevel) addLocal();
                pending = null;
                while (stack.Count > level) stack.RemoveAt(stack.Count - 1);
                string name = Unescape(entry.Name);
                stack.Add(name);
                if (level < 1 || stack[1] == "_info_" || stack[1] == "_super_" ||
                    entry.Array || (entry.Type != 20 && entry.Type != 30)) return;
                int offset = Bin.Big(content, entry.Offset);
                int length = Bin.Big(content, entry.Offset + 4);
                pending = new Asset(path, String.Join("/", stack.GetRange(1, level)), payload + (long)offset, length);
                pendingLevel = level;
            });
            if (pending != null) addLocal();
            return members;
        }

        static string Unescape(string name)
        {
            var result = new StringBuilder();
            int start = name.Length > 1 && name[0] == '_' && Char.IsDigit(name[1]) ? 1 : 0;
            for (int i = start; i < name.Length; i++)
            {
                if (name[i] == '_' && i + 1 < name.Length && (name[i + 1] == '_' || name[i + 1] == 'E'))
                    result.Append(name[++i] == 'E' ? '.' : '_');
                else result.Append(name[i]);
            }
            return result.ToString();
        }
    }

    sealed class Kbin
    {
        const string NameAlphabet = "0123456789:ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz";
        static readonly int[] Widths = { 0, 0, 1, 1, 2, 2, 4, 4, 8, 8, 0, 0, 4, 4, 4, 8,
            2, 2, 4, 4, 8, 8, 16, 16, 8, 16, 3, 3, 6, 6, 12, 12, 24, 24, 12, 24,
            4, 4, 8, 8, 16, 16, 32, 32, 16, 32, 0, 0, 16, 16, 16, 16, 1, 2, 3, 4, 16 };
        readonly byte[] bytes;
        readonly int nodeEnd, bodyEnd;
        readonly Encoding encoding;
        readonly bool compressed;
        int node = 8, body, byteLane, wordLane;

        public struct Entry
        {
            public string Name;
            public int Type, Offset, Size;
            public bool Array;
        }

        Kbin(byte[] data)
        {
            bytes = data;
            if (data.Length < 12 || data[0] != 0xa0 || (data[1] != 0x42 && data[1] != 0x45) ||
                (data[2] ^ data[3]) != 255) throw Invalid();
            int nodes = Bin.Big(data, 4);
            if (nodes < 0 || nodes > data.Length - 12) throw Invalid();
            nodeEnd = nodes + 8;
            int size = Bin.Big(data, nodeEnd);
            body = byteLane = wordLane = nodeEnd + 4;
            if (size < 0 || size > data.Length - body) throw Invalid();
            bodyEnd = body + size;
            compressed = data[1] == 0x42;
            encoding = GetEncoding(data[2]);
        }

        static Encoding GetEncoding(int kind)
        {
            switch (kind)
            {
                case 0: case 0x80: return Encoding.GetEncoding(932);
                case 0x20: return Encoding.ASCII;
                case 0x40: return Encoding.GetEncoding(28591);
                case 0x60: return Encoding.GetEncoding(51932);
                case 0xa0: return Encoding.UTF8;
                default: throw Invalid();
            }
        }

        public static string Text(byte[] data, Entry entry)
        {
            return GetEncoding(data[2]).GetString(data, entry.Offset, entry.Size).TrimEnd('\0');
        }

        static InvalidDataException Invalid() { return new InvalidDataException("无法解析 IFS 或曲库的二进制 XML。"); }
        static int Align(int position) { return (position + 3) & ~3; }
        int NodeByte()
        {
            if (node >= nodeEnd) throw Invalid();
            return bytes[node++];
        }
        string ReadName()
        {
            int count = NodeByte();
            if (!compressed)
            {
                count = (count & ~64) + 1;
                if (count > nodeEnd - node) throw Invalid();
                string name = encoding.GetString(bytes, node, count);
                node += count;
                return name;
            }
            var chars = new char[count];
            int bits = 0, value = 0;
            for (int i = 0; i < count; i++)
            {
                if (bits < 6) { value = (value << 8) | NodeByte(); bits += 8; }
                bits -= 6;
                chars[i] = NameAlphabet[(value >> bits) & 63];
            }
            return new string(chars);
        }
        void ReadValue(ref Entry entry)
        {
            int type = entry.Type;
            if (type == 1) return;
            if (entry.Array || type == 10 || type == 11 || type == 46)
            {
                if (body > bodyEnd - 4) throw Invalid();
                entry.Size = Bin.Big(bytes, body);
                entry.Offset = body + 4;
                if (entry.Size < 0 || entry.Size > bodyEnd - entry.Offset) throw Invalid();
                body = Align(entry.Offset + entry.Size);
                return;
            }
            if (type >= Widths.Length || Widths[type] == 0) throw Invalid();
            int size = entry.Size = Widths[type];
            if ((byteLane & 3) == 0) byteLane = body;
            if ((wordLane & 3) == 0) wordLane = body;
            if (size == 1) { entry.Offset = byteLane; byteLane += 1; }
            else if (size == 2) { entry.Offset = wordLane; wordLane += 2; }
            else { entry.Offset = body; body = Align(body + size); }
            if (entry.Offset > bodyEnd - size) throw Invalid();
            body = Math.Max(body, Align(Math.Max(byteLane, wordLane)));
        }

        public static void Walk(byte[] bytes, Action<Entry, int> onEntry, Action<Entry, int> onAttribute = null)
        {
            var input = new Kbin(bytes);
            int depth = 0;
            while (input.node < input.nodeEnd)
            {
                int raw = input.NodeByte();
                if (raw == 0) continue;
                int type = raw & ~64;
                if (type == 191) { if (depth != 0) throw Invalid(); return; }
                if (type == 190) { if (--depth < 0) throw Invalid(); continue; }
                if (depth > 128) throw Invalid();
                var entry = new Entry { Name = input.ReadName(), Type = type, Array = (raw & 64) != 0 };
                input.ReadValue(ref entry);
                if (type != 46) onEntry(entry, depth++);
                else if (onAttribute != null) onAttribute(entry, depth);
            }
            throw Invalid();
        }
    }
}
