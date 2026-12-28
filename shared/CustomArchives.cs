using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using GfdmAudio;

namespace GitadoraAudio
{
    static class CustomArchives
    {
        static string[] Segments(string name)
        {
            var parts = name.Replace('\\', '/').Split('/');
            if (parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                p.EndsWith(".") || p.EndsWith(" ") || System.Text.RegularExpressions.Regex.IsMatch(p,
                    @"^(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                throw new InvalidDataException("档案成员路径无效 " + name);
            return parts;
        }

        internal static string MemberName(string name) { return String.Join("/", Segments(name)); }

        internal static string SafePath(string root, string name)
        {
            string path = Path.GetFullPath(root);
            foreach (string segment in Segments(name))
            {
                path = Path.Combine(path, segment);
                if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("档案成员指向重解析点 " + name);
            }
            return path;
        }

        static string Escape(string name)
        {
            string token = name.Replace("_", "__").Replace(".", "_E");
            if (Char.IsDigit(token[0])) token = "_" + token;
            if (token == "_info_" || token == "_super_") throw new InvalidDataException("IFS 保留名称 " + name);
            return token;
        }

        internal static byte[] CreateIfs(IDictionary<string, byte[]> files)
        {
            using (var md5 = MD5.Create())
            {
                var info = new XElement("_info_");
                var root = new XElement("imgfs", info);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var members = files.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
                var padding = new byte[16];
                int payloadSize = 0;
                foreach (var pair in members)
                {
                    var parts = Segments(pair.Key).Select(Escape).ToArray();
                    if (!names.Add(String.Join("/", parts))) throw new InvalidDataException("IFS 成员重名 " + pair.Key);
                    var folder = root;
                    foreach (string part in parts.Take(parts.Length - 1))
                    {
                        var child = folder.Element(part);
                        if (child == null) folder.Add(child = new XElement(part));
                        if (child.Attribute("__type") != null) throw new InvalidDataException("IFS 文件和目录重名 " + pair.Key);
                        folder = child;
                    }
                    if (folder.Element(parts.Last()) != null) throw new InvalidDataException("IFS 文件和目录重名 " + pair.Key);
                    folder.Add(BinaryXml.Typed(parts.Last(), "3s32", String.Format(CultureInfo.InvariantCulture, "{0} {1} 0", payloadSize, pair.Value.Length)));
                    int size = pair.Value.Length;
                    int pad = (16 - (size & 15)) & 15;
                    payloadSize = checked(payloadSize + size + pad);
                    md5.TransformBlock(pair.Value, 0, size, null, 0);
                    if (pad != 0) md5.TransformBlock(padding, 0, pad, null, 0);
                }
                md5.TransformFinalBlock(padding, 0, 0);
                info.Add(BinaryXml.Typed("md5", "bin", BitConverter.ToString(md5.Hash).Replace("-", "").ToLowerInvariant()),
                    BinaryXml.Typed("size", "u32", payloadSize));
                byte[] table = BinaryXml.Encode(root);
                md5.Initialize();
                byte[] digest = md5.ComputeHash(table);
                // Offsets and padding are relative to the payload, independent of the directory size.
                int headerSize = checked(36 + table.Length);
                var archive = new byte[checked(headerSize + payloadSize)];
                using (var output = new MemoryStream(archive, 0, headerSize, true))
                {
                    BinaryXml.Big(output, 0x6cad8f89, 4);
                    BinaryXml.Big(output, 3, 2);
                    BinaryXml.Big(output, 0xfffc, 2);
                    BinaryXml.Big(output, 0, 4);
                    BinaryXml.Big(output, (uint)(52 * root.DescendantsAndSelf().Count() + files.Count * 12 + 16 + 630), 4);
                    BinaryXml.Big(output, (uint)headerSize, 4);
                    output.Write(digest, 0, digest.Length);
                    output.Write(table, 0, table.Length);
                }
                int position = headerSize;
                foreach (var pair in members)
                {
                    Buffer.BlockCopy(pair.Value, 0, archive, position, pair.Value.Length);
                    position += (pair.Value.Length + 15) & ~15;
                }
                return archive;
            }
        }

        internal static void Extract(string input, string output)
        {
            var members = Path.GetExtension(input).Equals(".ifs", StringComparison.OrdinalIgnoreCase)
                ? Ifs.Members(input) : ReadFcn(input);
            var destinations = members.Select(m => SafePath(output, m.Name)).ToArray();
            if (destinations.Distinct(StringComparer.OrdinalIgnoreCase).Count() != members.Count || destinations.Any(File.Exists))
                throw new IOException("档案存在重复成员，或输出文件已存在。");
            for (int i = 0; i < members.Count; i++)
            {
                string target = destinations[i];
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var source = File.OpenRead(input))
                using (var file = new FileStream(target, FileMode.CreateNew))
                {
                    source.Position = members[i].Offset;
                    long remaining = members[i].Length;
                    var buffer = new byte[81920];
                    while (remaining > 0)
                    {
                        int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (read == 0) throw new EndOfStreamException(input);
                        file.Write(buffer, 0, read);
                        remaining -= read;
                    }
                }
            }
        }

        static List<Asset> ReadFcn(string path)
        {
            var result = new List<Asset>();
            using (var file = File.OpenRead(path))
            using (var stream = new BinaryReader(file))
            {
                uint first = stream.ReadUInt32(), second = stream.ReadUInt32(), third = stream.ReadUInt32();
                stream.ReadUInt32();
                bool modern = (first & 0x08000000) != 0;
                long table = modern ? second & 0x00ffffff : third;
                long count = modern ? first & 0x00ffffff : table / 40;
                if (count * 40 > table || table > file.Length - 16) throw new InvalidDataException("FCN 成员表超出范围。");
                for (int i = 0; i < count; i++)
                {
                    string name = Encoding.GetEncoding(932).GetString(stream.ReadBytes(32)).TrimEnd('\0', ' ');
                    long offset = 16 + table + stream.ReadUInt32(), size = stream.ReadUInt32();
                    if (offset > file.Length || size > file.Length - offset) throw new InvalidDataException("FCN 成员超出范围 " + name);
                    result.Add(new Asset(path, name, offset, size));
                }
            }
            return result;
        }
    }
}
