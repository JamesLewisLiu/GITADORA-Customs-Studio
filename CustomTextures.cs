using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomTextures
    {
        internal static BitmapSource Image(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes))
                return BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        }

        internal static byte[] Png(BitmapSource image)
        {
            var writer = new PngBitmapEncoder();
            writer.Frames.Add(BitmapFrame.Create(image));
            using (var output = new MemoryStream()) { writer.Save(output); return output.ToArray(); }
        }

        internal static byte[] Encode(BitmapSource image, bool reverse, bool alpha)
        {
            int width = image.PixelWidth, height = image.PixelHeight, bpp = alpha ? 4 : 3;
            if (width > 4096 || height > 4096) throw new InvalidDataException("TXDT 图像尺寸超出范围。");
            var converted = new FormatConvertedBitmap(image, alpha ? PixelFormats.Bgra32 : PixelFormats.Bgr24, null, 0);
            int stride = (width * bpp + 3) & ~3;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int at = y * stride + x * bpp;
                    byte t = pixels[at]; pixels[at] = pixels[at + 2]; pixels[at + 2] = t;
                }
            var header = new byte[64];
            Encoding.ASCII.GetBytes(reverse ? "TDXT" : "TXDT").CopyTo(header, 0);
            var magic = reverse ? new byte[] { 0, 0, 1, 0, 0, 1, 1, 0 } : new byte[] { 0, 1, 2, 0, 0, 1, 2, 0 };
            magic.CopyTo(header, 4);
            byte type = alpha ? (byte)0x10 : (byte)0x0e;
            var format = reverse ? new byte[] { type, 0x10, 0x22, 0x11 } : new byte[] { 0x11, 0x11, 0x10, type };
            format.CopyTo(header, 20);
            Sequence.Write(header, 12, (uint)(64 + pixels.Length));
            Sequence.WriteShort(header, 16, (uint)width);
            Sequence.WriteShort(header, 18, (uint)height);
            Sequence.Write(header, 44, alpha ? 3u : 1u);
            if (reverse)
            {
                Array.Reverse(header, 12, 4); Array.Reverse(header, 16, 2); Array.Reverse(header, 18, 2); Array.Reverse(header, 44, 4);
            }
            return header.Concat(pixels).ToArray();
        }

        static bool Reverse(byte[] bytes)
        {
            if (bytes.Length < 64) throw new InvalidDataException("纹理文件头不完整。");
            if (Bin.Is(bytes, 0, "TDXT")) return true;
            if (Bin.Is(bytes, 0, "TXDT")) return false;
            throw new InvalidDataException("纹理需要 TXDT 或 TDXT 文件头。");
        }

        static int Dimension(byte[] bytes, int at, bool reverse) { return reverse ? 256 * bytes[at] + bytes[at + 1] : Bin.Short(bytes, at); }

        internal static BitmapSource Decode(byte[] bytes)
        {
            bool reverse = Reverse(bytes);
            int type = bytes[reverse ? 20 : 23];
            int width = Dimension(bytes, 16, reverse), height = Dimension(bytes, 18, reverse);
            if (width == 0 || width > 4096 || height == 0 || height > 4096) throw new InvalidDataException("TXDT 图像尺寸超出范围。");
            int bpp = type == 0x0e ? 3 : type == 0x10 ? 4 : 0;
            if (bpp == 0) throw new InvalidDataException("此 TXDT 使用暂未支持的像素格式 0x" + type.ToString("X2"));
            int stride = (width * bpp + 3) & ~3;
            if (bytes.Length - 64 == width * height * bpp) stride = width * bpp;
            if (bytes.Length - 64 < stride * height) throw new InvalidDataException("TXDT 像素数据不完整。");
            var pixels = new byte[stride * height];
            Buffer.BlockCopy(bytes, 64, pixels, 0, pixels.Length);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int at = y * stride + x * bpp;
                    byte t = pixels[at]; pixels[at] = pixels[at + 2]; pixels[at + 2] = t;
                }
            return BitmapSource.Create(width, height, 96, 96, bpp == 3 ? PixelFormats.Bgr24 : PixelFormats.Bgra32, null, pixels, stride);
        }

        internal sealed class TexBin
        {
            internal sealed class Region
            {
                public string Name, Image;
                public int X, Y, Right, Bottom;
            }
            public readonly Dictionary<string, byte[]> Textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            public readonly List<Region> Regions = new List<Region>();

            static void Check(byte[] data, int offset, long length)
            {
                if (offset < 0 || length < 0 || length > data.Length - (long)offset)
                    throw new InvalidDataException("TEXBIN 数据超出文件范围。");
            }

            static string[] Names(byte[] bytes, int offset)
            {
                Check(bytes, offset, 28);
                if (!Bin.Is(bytes, offset, "PMAN")) throw new InvalidDataException("TEXBIN 缺少名称表。");
                int size = Bin.Int(bytes, offset + 4), count = Bin.Int(bytes, offset + 16);
                Check(bytes, offset, size);
                if (count < 0 || count > 65535 || 28 + count * 12 > size) throw new InvalidDataException("TEXBIN 名称表长度无效。");
                var names = new string[count];
                for (int i = 0; i < count; i++)
                {
                    int row = offset + 28 + i * 12, id = Bin.Int(bytes, row + 4), start = Bin.Int(bytes, row + 8);
                    if (id < 0 || id >= count || names[id] != null || start < 28 + count * 12 || start >= size)
                        throw new InvalidDataException("TEXBIN 名称索引无效。");
                    int end = Array.IndexOf(bytes, (byte)0, offset + start, size - start);
                    if (end < 0) throw new InvalidDataException("TEXBIN 名称没有结束标记。");
                    names[id] = Encoding.ASCII.GetString(bytes, offset + start, end - offset - start);
                }
                return names;
            }

            static byte[] Expand(byte[] bytes, int p)
            {
                Check(bytes, p, 8);
                int size = Bin.Big(bytes, p), encoded = Bin.Big(bytes, p + 4);
                if (size < 0 || size > 64 * 1024 * 1024 || encoded < 0) throw new InvalidDataException("TEXBIN 纹理长度无效。");
                p += 8;
                Check(bytes, p, encoded == 0 ? size : encoded);
                var result = new byte[size];
                if (encoded == 0) { Buffer.BlockCopy(bytes, p, result, 0, size); return result; }
                int end = p + encoded, cursor = 0, ringCursor = 4078;
                var ring = new byte[4096];
                while (cursor < size && p < end)
                {
                    int flags = bytes[p++];
                    for (int bit = 0; bit < 8 && cursor < size && p < end; bit++)
                    {
                        if ((flags & (1 << bit)) != 0)
                        {
                            byte value = bytes[p++];
                            ring[ringCursor++ & 4095] = result[cursor++] = value;
                        }
                        else
                        {
                            if (p + 1 >= end) break;
                            int a = bytes[p++], b = bytes[p++], from = a | ((b & 0xf0) << 4);
                            int length = Math.Min((b & 15) + 3, size - cursor);
                            for (int i = 0; i < length; i++)
                                ring[ringCursor++ & 4095] = result[cursor++] = ring[from++ & 4095];
                        }
                    }
                }
                if (cursor < size - 1) throw new InvalidDataException("TEXBIN 压缩纹理没有完整数据。");
                return result;
            }

            internal static TexBin Read(byte[] bytes)
            {
                Check(bytes, 0, 64);
                if (!Bin.Is(bytes, 0, "PXET")) throw new InvalidDataException("TEXBIN 缺少 PXET 文件头。");
                int count = Bin.Int(bytes, 20), rect = Bin.Int(bytes, 32), table = Bin.Int(bytes, 60);
                string[] names = Names(bytes, Bin.Int(bytes, 52));
                if (count != names.Length || Bin.Int(bytes, 24) != 0) throw new InvalidDataException("TEXBIN 文件数目无效。");
                Check(bytes, table, count * 12);
                var archive = new TexBin();
                for (int i = 0; i < count; i++) archive.Textures.Add(names[i], Expand(bytes, Bin.Int(bytes, table + i * 12 + 8)));
                if (rect != 0)
                {
                    Check(bytes, rect, 28);
                    if (!Bin.Is(bytes, rect, "TCER")) throw new InvalidDataException("TEXBIN 缺少裁切表。");
                    var regions = Names(bytes, checked(rect + Bin.Int(bytes, rect + 20)));
                    if (regions.Length != Bin.Int(bytes, rect + 16)) throw new InvalidDataException("TEXBIN 裁切数目无效。");
                    int offset = checked(rect + Bin.Int(bytes, rect + 24));
                    Check(bytes, offset, regions.Length * 12);
                    for (int i = 0; i < regions.Length; i++)
                    {
                        int at = offset + i * 12, id = Bin.Int(bytes, at);
                        if (id < 0 || id >= names.Length) throw new InvalidDataException("TEXBIN 裁切索引无效。");
                        archive.Regions.Add(new Region { Name = regions[i], Image = names[id], X = Bin.Short(bytes, at + 4),
                            Right = Bin.Short(bytes, at + 6), Y = Bin.Short(bytes, at + 8), Bottom = Bin.Short(bytes, at + 10) });
                    }
                }
                return archive;
            }

            static uint Hash(string name)
            {
                uint hash = 0;
                foreach (char c in name)
                    for (int bit = 0; bit < 6; bit++)
                    {
                        uint carry = (hash & 0x80000000) == 0 ? 0u : 0x04c11db7;
                        hash = carry ^ ((hash << 1) | (uint)((c >> bit) & 1));
                    }
                return hash;
            }

            static byte[] NameTable(string[] names)
            {
                if (names.Length > 65535 || names.Any(n => String.IsNullOrEmpty(n) || n.Any(c => c < 32 || c > 126)))
                    throw new InvalidDataException("TEXBIN 需要 ASCII 成员名称。");
                int size = 28 + names.Length * 12, bucket = 1;
                var entries = new List<Tuple<uint, int, int>>();
                for (int i = 0; i < names.Length; i++)
                {
                    entries.Add(Tuple.Create(Hash(names[i]), i, size));
                    size += names[i].Length + 1;
                }
                while (bucket <= names.Length / 4) bucket *= 2;
                using (var stream = new MemoryStream())
                using (var records = new BinaryWriter(stream))
                {
                    records.Write(Encoding.ASCII.GetBytes("PMAN"));
                    records.Write((size + 3) & ~3);
                    records.Write(0x30000);
                    records.Write(0x10000);
                    records.Write(names.Length);
                    records.Write((ushort)bucket);
                    records.Write((ushort)(2 * bucket - 1));
                    records.Write(28);
                    foreach (var entry in entries.OrderBy(x => x.Item1).ThenBy(x => x.Item2))
                    { records.Write(entry.Item1); records.Write(entry.Item2); records.Write(entry.Item3); }
                    foreach (string name in names) records.Write(Encoding.ASCII.GetBytes(name + '\0'));
                    BinaryXml.Pad(stream, 4);
                    return stream.ToArray();
                }
            }

            internal void Set(string name, byte[] texture, bool rect)
            {
                Textures[name] = texture;
                if (!rect) return;
                Regions.RemoveAll(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                bool reverse = Reverse(texture);
                Regions.Add(new Region { Name = name, Image = name, Right = Dimension(texture, 16, reverse), Bottom = Dimension(texture, 18, reverse) });
            }

            internal byte[] Encode()
            {
                string[] names = Textures.Keys.OrderBy(p => p, StringComparer.Ordinal).ToArray();
                byte[] table = NameTable(names);
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream))
                {
                    int tableOffset = 64 + table.Length, dataOffset = tableOffset + names.Length * 12;
                    stream.Position = dataOffset;
                    var offsets = new List<int>();
                    foreach (string name in names)
                    {
                        var data = Textures[name];
                        offsets.Add((int)stream.Position);
                        BinaryXml.Big(stream, (uint)data.Length, 4);
                        writer.Write(0);
                        writer.Write(data);
                    }
                    BinaryXml.Pad(stream, 4);
                    int rect = 0;
                    if (Regions.Count != 0)
                    {
                        rect = (int)stream.Position;
                        var rectNames = NameTable(Regions.Select(r => r.Name).ToArray());
                        writer.Write(Encoding.ASCII.GetBytes("TCER"));
                        writer.Write(0x10000); writer.Write(0x10000);
                        writer.Write(28 + rectNames.Length + Regions.Count * 12);
                        writer.Write(Regions.Count);
                        writer.Write(28); writer.Write(28 + rectNames.Length);
                        writer.Write(rectNames);
                        foreach (var item in Regions)
                        {
                            int id = Array.IndexOf(names, item.Image);
                            if (id < 0) throw new InvalidDataException("TEXBIN 裁切区域缺少纹理 " + item.Image);
                            writer.Write(id); writer.Write((ushort)item.X); writer.Write((ushort)item.Right);
                            writer.Write((ushort)item.Y); writer.Write((ushort)item.Bottom);
                        }
                    }
                    int size = (int)stream.Length;
                    stream.Position = 0;
                    writer.Write(Encoding.ASCII.GetBytes("PXET"));
                    writer.Write(0x10000); writer.Write(0x10100); writer.Write(size); writer.Write(1);
                    writer.Write((long)names.Length); writer.Write(dataOffset); writer.Write(rect);
                    writer.Write(new byte[16]); writer.Write(64); writer.Write(0); writer.Write(tableOffset);
                    writer.Write(table);
                    for (int i = 0; i < offsets.Count; i++)
                    { writer.Write(0); writer.Write(Textures[names[i]].Length + 8); writer.Write(offsets[i]); }
                    return stream.ToArray();
                }
            }

            internal static void Pack(string directory, string output, bool rect)
            {
                var archive = new TexBin();
                foreach (string path in Directory.GetFiles(directory))
                {
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    if (ext != ".tex" && ext != ".png" && ext != ".jpg" && ext != ".bmp") continue;
                    byte[] bytes = File.ReadAllBytes(path);
                    archive.Set(Path.GetFileNameWithoutExtension(path), ext == ".tex" ? bytes : CustomTextures.Encode(Image(bytes), true, true), rect);
                }
                string metadata = Path.Combine(directory, "regions.xml");
                if (rect && File.Exists(metadata))
                {
                    archive.Regions.Clear();
                    foreach (var r in XElement.Load(metadata).Elements("region"))
                        archive.Regions.Add(new Region { Name = (string)r.Attribute("name"), Image = (string)r.Attribute("image"),
                            X = (int)r.Attribute("x"), Y = (int)r.Attribute("y"), Right = (int)r.Attribute("right"), Bottom = (int)r.Attribute("bottom") });
                }
                Editor.WriteFileAtomically(output, archive.Encode());
            }

            internal void Unpack(string directory)
            {
                Directory.CreateDirectory(directory);
                foreach (var item in Textures)
                    Editor.WriteFileAtomically(CustomArchives.SafePath(directory, item.Key + ".tex"), item.Value);
                new XElement("regions", Regions.Select(r => new XElement("region", new XAttribute("name", r.Name), new XAttribute("image", r.Image),
                    new XAttribute("x", r.X), new XAttribute("y", r.Y), new XAttribute("right", r.Right), new XAttribute("bottom", r.Bottom))))
                    .Save(Path.Combine(directory, "regions.xml"));
            }
        }
    }
}
