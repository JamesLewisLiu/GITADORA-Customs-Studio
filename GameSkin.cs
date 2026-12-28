using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    sealed class GameSkin
    {
        static readonly int[] DrumSprite = { 1, 3, 5, 4, 6, 8, 0, 7, 2 };
        readonly BitmapSource[] guitar = new BitmapSource[5], drum = new BitmapSource[9];
        readonly BitmapSource[] guitarHeaders = new BitmapSource[5], drumHeaders = new BitmapSource[9];
        public ImageSource Open { get; private set; }
        public ImageSource Wail { get; private set; }

        public ImageSource Note(bool strings, int lane) { return From(strings ? guitar : drum, lane); }
        public ImageSource Header(bool strings, int lane) { return From(strings ? guitarHeaders : drumHeaders, lane); }
        static BitmapSource From(BitmapSource[] images, int lane)
        { return lane >= 0 && lane < images.Length ? images[lane] : null; }

        static readonly Lazy<GameSkin> embeddedClassic = new Lazy<GameSkin>(() => ReadEmbedded("sq2"));
        static readonly Lazy<GameSkin> embeddedModern = new Lazy<GameSkin>(() => ReadEmbedded("sq3"));

        public static GameSkin Embedded(bool modern) { return modern ? embeddedModern.Value : embeddedClassic.Value; }

        public static BitmapSource EmbeddedImage(string group, string name)
        {
            using (var stream = typeof(GameSkin).Assembly.GetManifestResourceStream("skin." + group + "." + name + ".png"))
            {
                if (stream == null) return null;
                var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                image.Freeze();
                return image;
            }
        }

        static GameSkin ReadEmbedded(string group)
        {
            var skin = new GameSkin();
            ReadEmbedded(group, "gf-note-", skin.guitar);
            ReadEmbedded(group, "gf-header-", skin.guitarHeaders);
            ReadEmbedded(group, "dm-note-", skin.drum);
            ReadEmbedded(group, "dm-header-", skin.drumHeaders);
            skin.Open = EmbeddedImage(group, "gf-open");
            skin.Wail = EmbeddedImage(group, "gf-wail");
            return skin;
        }

        static void ReadEmbedded(string group, string prefix, BitmapSource[] images)
        {
            for (int i = 0; i < images.Length; i++)
                images[i] = EmbeddedImage(group, prefix + i.ToString("00"));
        }

        public static GameSkin TryLoadClassic(Catalog catalog)
        {
            var asset = catalog.Find("/data/product/d3/model/tex_gf_game2.bin");
            if (asset == null) return null;
            try
            {
                var skin = new GameSkin();
                var names = new[] { "GAM_GFTIPR00", "GAM_GFTIPG00", "GAM_GFTIPB00", "GAM_GFTIPO00" };
                var drums = Names("GAM_DMCHIP", 6);
                var sprites = ReadClassicAtlas(asset.Read(), new HashSet<string>(names.Concat(drums), StringComparer.Ordinal));
                for (int i = 0; i < 3; i++) skin.guitar[i] = Find(sprites, names[i]);
                for (int i = 0; i < drums.Length; i++) skin.drum[i] = Find(sprites, drums[i]);
                skin.Open = Find(sprites, names[3]);
                return sprites.Count > 0 ? skin : null;
            }
            catch (IOException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (CryptographicException) { return null; }
        }

        public static GameSkin TryLoadModern(string nearbyPath)
        {
            try { return LoadModern(nearbyPath); }
            catch (Exception e)
            {
                if (!(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException ||
                    e is ArgumentException || e is CryptographicException)) throw;
                return null;
            }
        }

        public static GameSkin LoadModern(string gamePath)
        {
            if (String.IsNullOrWhiteSpace(gamePath)) return null;
            var folder = Directory.Exists(gamePath) ? new DirectoryInfo(gamePath) : new FileInfo(gamePath).Directory;
            for (int depth = 0; folder != null && depth < 8; folder = folder.Parent, depth++)
            {
                foreach (string subpath in new[] { "", "product/afp", "data/product/afp", "contents/data/product/afp" })
                {
                    string path = Path.Combine(folder.FullName, subpath);
                    if (File.Exists(Path.Combine(path, "afp_skn_nts_gf100.ifs")) ||
                        File.Exists(Path.Combine(path, "afp_skn_nts_dm100.ifs")))
                    {
                        var skin = FromModern(path);
                        if (skin != null) return skin;
                    }
                }
                foreach (string subpath in new[] { "", "product/d3/model", "data/product/d3/model", "contents/data/product/d3/model" })
                {
                    string path = Path.Combine(folder.FullName, subpath);
                    if (File.Exists(Path.Combine(path, "tex_skn_nts_gf00.bin")) ||
                        File.Exists(Path.Combine(path, "tex_skn_nts_dm00.bin")))
                    {
                        var skin = FromModernPxet(path);
                        if (skin != null) return skin;
                    }
                }
            }
            return null;
        }

        static GameSkin FromModern(string directory)
        {
            return BuildModern("ggm_notes100_", "dgm_note100_", "ggm_waicon100_00", "ggm_lanehd_00_00", "dgm_padicn",
                (part, header, names) => ReadSprites(directory,
                    header ? (part ? "afp_game_gf_10.ifs" : "afp_game_dm_10.ifs") :
                    (part ? "afp_skn_nts_gf100.ifs" : "afp_skn_nts_dm100.ifs"), names));
        }

        static GameSkin FromModernPxet(string directory)
        {
            return BuildModern("GGM_NOTES00_", "DGM_NOTE00_", "GGM_WAICON00_00", "GGM_LANEHD_00_00", "DGM_PADICN",
                (part, header, names) =>
                {
                    string path = Path.Combine(directory, header ? (part ? "tex_c1_game_gf_9.bin" : "tex_c1_game_dm_9.bin") :
                        (part ? "tex_skn_nts_gf00.bin" : "tex_skn_nts_dm00.bin"));
                    return File.Exists(path) ? ReadClassicAtlas(GitadoraAudio.Asset.Loose(path).Read(),
                        new HashSet<string>(names, StringComparer.Ordinal)) : new Dictionary<string, BitmapSource>();
                });
        }

        static GameSkin BuildModern(string guitarPrefix, string drumPrefix, string wail, string stringsHead, string drumHead,
            Func<bool, bool, IEnumerable<string>, Dictionary<string, BitmapSource>> read)
        {
            var skin = new GameSkin();
            string[] guitarNotes = Names(guitarPrefix, 6), drumNotes = Names(drumPrefix, 9), drumHeaders = Names(drumHead, 9);
            var strings = read(true, false, guitarNotes.Concat(new[] { wail }));
            var drums = read(false, false, drumNotes);
            var drumsHeader = read(false, true, drumHeaders);
            BitmapSource header = Find(read(true, true, new[] { stringsHead }), stringsHead);
            for (int i = 0; i < skin.guitar.Length; i++)
            {
                skin.guitar[i] = Find(strings, guitarNotes[i]);
                if (header != null)
                {
                    int left = header.PixelWidth * i / 5;
                    int right = header.PixelWidth * (i + 1) / 5;
                    skin.guitarHeaders[i] = Crop(header, left, 0, right - left, header.PixelHeight);
                }
            }
            for (int i = 0; i < skin.drum.Length; i++)
            {
                int index = DrumSprite[i];
                skin.drum[i] = Find(drums, drumNotes[index]);
                skin.drumHeaders[i] = Find(drumsHeader, drumHeaders[index]);
            }
            skin.Open = Find(strings, guitarNotes[5]);
            skin.Wail = TrimAlpha(Find(strings, wail));
            return skin.guitar.Any(x => x != null) || skin.drum.Any(x => x != null) ? skin : null;
        }

        static string[] Names(string prefix, int count)
        { return Enumerable.Range(0, count).Select(i => prefix + i.ToString("00")).ToArray(); }

        static BitmapSource Find(Dictionary<string, BitmapSource> images, string name)
        {
            BitmapSource image;
            return images.TryGetValue(name, out image) ? image : null;
        }
        static BitmapSource Crop(BitmapSource source, int x, int y, int width, int height)
        {
            var cropped = new CroppedBitmap(source, new Int32Rect(x, y, width, height));
            cropped.Freeze();
            return cropped;
        }

        static BitmapSource TrimAlpha(BitmapSource image)
        {
            if (image == null) return null;
            int width = image.PixelWidth, height = image.PixelHeight;
            var pixels = new byte[width * height * 4];
            image.CopyPixels(pixels, width * 4, 0);
            int left = width, top = height, right = -1, bottom = -1;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (pixels[(y * width + x) * 4 + 3] != 0)
                    { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
            return right < 0 ? null : Crop(image, left, top, right - left + 1, bottom - top + 1);
        }

        static Dictionary<string, BitmapSource> ReadSprites(string directory, string archive, IEnumerable<string> wanted)
        {
            string source = Path.Combine(directory, archive);
            var remaining = new HashSet<string>(wanted, StringComparer.Ordinal);
            var found = new Dictionary<string, BitmapSource>(StringComparer.Ordinal);
            // Locally modified packs can keep the original atlas metadata with differently sized payloads.
            foreach (var path in new[] { source, source + ".bak" })
            {
                if (!File.Exists(path) || remaining.Count == 0) continue;
                try { ReadSprites(path, remaining, found); }
                catch (InvalidDataException) { }
                catch (IOException) { }
            }
            return found;
        }

        static void ReadSprites(string path, HashSet<string> wanted, Dictionary<string, BitmapSource> found)
        {
            var files = Ifs.Members(path).ToDictionary(file => file.Name, StringComparer.Ordinal);
            GitadoraAudio.Asset metadata;
            if (!files.TryGetValue("tex/texturelist.xml", out metadata)) return;
            byte[] xml = metadata.Read();
            string image = null, compression = "", format = "";
            using (var md5 = MD5.Create())
                Kbin.Walk(xml, (entry, level) =>
                {
                    if (level == 1 && entry.Name == "texture") format = "";
                    if (level == 2 && entry.Name == "image") image = null;
                    if (level != 3 || entry.Name != "imgrect" || entry.Size != 8 ||
                        image == null || !wanted.Contains(image) || format != "argb8888rev") return;
                    int width = RectSide(xml, entry.Offset), height = RectSide(xml, entry.Offset + 4);
                    if (width <= 0 || height <= 0 || width > 2048 || height > 2048) return;
                    string key = "tex/" + Hex.Bytes(md5.ComputeHash(Encoding.UTF8.GetBytes(image)), 0, 16);
                    GitadoraAudio.Asset member;
                    if (!files.TryGetValue(key, out member)) return;
                    byte[] pixels = member.Read();
                    if (compression == "avslz") pixels = Expand(pixels, checked(width * height * 4));
                    if (pixels == null || pixels.Length != width * height * 4) return;
                    var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
                    source.Freeze();
                    found[image] = source;
                    wanted.Remove(image);
                }, (entry, level) =>
                {
                    if (level == 1 && entry.Name == "compress") compression = Kbin.Text(xml, entry);
                    if (level == 2 && entry.Name == "format") format = Kbin.Text(xml, entry);
                    if (level == 3 && entry.Name == "name") image = Kbin.Text(xml, entry);
                });
        }

        static int RectSide(byte[] data, int offset)
        {
            int low = (data[offset] * 256 + data[offset + 1]) / 2;
            int high = (data[offset + 2] * 256 + data[offset + 3]) / 2;
            return high - low;
        }

        static Dictionary<string, BitmapSource> ReadClassicAtlas(byte[] atlas, HashSet<string> wanted)
        {
            var found = new Dictionary<string, BitmapSource>(StringComparer.Ordinal);
            if (atlas.Length < 64 || !Bin.Is(atlas, 0, "PXET")) return found;
            int pages = Bin.Int(atlas, 20), rectHeader = Bin.Int(atlas, 32), pageTable = Bin.Int(atlas, 60);
            if (pages < 0 || !InRange(atlas, pageTable, pages * 12L) || !InRange(atlas, rectHeader, 28)) return found;
            int count = Bin.Int(atlas, rectHeader + 16);
            long nameTable = rectHeader + (long)Bin.Int(atlas, rectHeader + 20);
            long rectTable = rectHeader + (long)Bin.Int(atlas, rectHeader + 24);
            if (count < 0 || !InRange(atlas, nameTable, 28 + 12L * count)) return found;
            var loaded = new Dictionary<int, BitmapSource>();
            for (int i = 0; i < count && wanted.Count > 0; i++)
            {
                int entry = (int)nameTable + 28 + 12 * i;
                long nameOffset = nameTable + Bin.Int(atlas, entry + 8);
                if (!InRange(atlas, nameOffset, 1)) continue;
                int nameEnd = Array.IndexOf(atlas, (byte)0, (int)nameOffset, Math.Min(48, atlas.Length - (int)nameOffset));
                if (nameEnd < 0) continue;
                string name = Encoding.ASCII.GetString(atlas, (int)nameOffset, nameEnd - (int)nameOffset);
                if (!wanted.Contains(name)) continue;
                long rect = rectTable + 12L * Bin.Int(atlas, entry + 4);
                if (!InRange(atlas, rect, 12)) continue;
                int at = (int)rect;
                int page = Bin.Short(atlas, at);
                if (page >= pages) continue;
                BitmapSource texture;
                if (!loaded.TryGetValue(page, out texture))
                {
                    int record = pageTable + 12 * page;
                    int length = Bin.Int(atlas, record + 4), offset = Bin.Int(atlas, record + 8);
                    texture = ReadClassicPage(atlas, offset, length);
                    loaded.Add(page, texture);
                }
                if (texture == null) continue;
                int left = Bin.Short(atlas, at + 4), right = Bin.Short(atlas, at + 6);
                int top = Bin.Short(atlas, at + 8), bottom = Bin.Short(atlas, at + 10);
                if (left >= right || top >= bottom || right > texture.PixelWidth || bottom > texture.PixelHeight) continue;
                found.Add(name, Crop(texture, left, top, right - left, bottom - top));
                wanted.Remove(name);
            }
            return found;
        }

        static bool InRange(byte[] data, long start, long length)
        { return start >= 0 && length >= 0 && start + length <= data.Length; }

        static BitmapSource ReadClassicPage(byte[] atlas, int start, int length)
        {
            if (length < 8 || !InRange(atlas, start, length)) return null;
            int size = Bin.Big(atlas, start), packed = Bin.Big(atlas, start + 4);
            if (size < 64 || size > 16 * 1024 * 1024 || packed < 0 || packed > length - 8) return null;
            var data = new byte[size];
            if (packed == 0)
            {
                if (size > length - 8) return null;
                Buffer.BlockCopy(atlas, start + 8, data, 0, size);
            }
            else
            {
                // PXET pages use the classic 4096-byte ring with initial write index 4078.
                var ring = new byte[4096];
                int write = 4078, cursor = start + 8, end = cursor + packed, output = 0;
                while (cursor < end && output < size)
                {
                    int flags = atlas[cursor++];
                    for (int bit = 0; bit < 8 && output < size; bit++)
                    {
                        if ((flags & (1 << bit)) != 0)
                        {
                            if (cursor == end) return null;
                            data[output++] = ring[write] = atlas[cursor++];
                            write = (write + 1) & 4095;
                            continue;
                        }
                        if (cursor > end - 2) return null;
                        int low = atlas[cursor++], high = atlas[cursor++];
                        int read = low | ((high & 240) << 4), count = (high & 15) + 3;
                        if (count > size - output) return null;
                        for (int i = 0; i < count; i++)
                        {
                            data[output++] = ring[write] = ring[read];
                            read = (read + 1) & 4095;
                            write = (write + 1) & 4095;
                        }
                    }
                }
                if (output != size) return null;
            }
            if (!Bin.Is(data, 0, "TDXT")) return null;
            int w = Bin.Short(data, 16), h = Bin.Short(data, 18), type = data[20];
            int stride = type == 16 ? 4 : type == 14 ? 3 : type == 13 ? 2 : 0;
            if (w <= 0 || h <= 0 || stride == 0 || !InRange(data, 64, w * (long)h * stride)) return null;
            var pixels = new byte[checked(w * h * 4)];
            for (int src = 64, dst = 0; dst < pixels.Length; src += stride, dst += 4)
            {
                if (type == 13)
                {
                    int word = Bin.Short(data, src);
                    pixels[dst] = (byte)(((word >> 4) & 15) * 17);
                    pixels[dst + 1] = (byte)(((word >> 8) & 15) * 17);
                    pixels[dst + 2] = (byte)(((word >> 12) & 15) * 17);
                    pixels[dst + 3] = (byte)((word & 15) * 17);
                }
                else
                {
                    pixels[dst] = data[src + 2];
                    pixels[dst + 1] = data[src + 1];
                    pixels[dst + 2] = data[src];
                    pixels[dst + 3] = type == 16 ? data[src + 3] : (byte)255;
                }
            }
            var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            image.Freeze();
            return image;
        }

        static byte[] Expand(byte[] data, int length)
        {
            if (data.Length < 8) return null;
            int expected = Bin.Big(data, 0), compressed = Bin.Big(data, 4);
            if (compressed != data.Length - 8)
            {
                if (data.Length != length) return null;
                var rotated = new byte[length];
                Buffer.BlockCopy(data, 8, rotated, 0, length - 8);
                Buffer.BlockCopy(data, 0, rotated, length - 8, 8);
                return rotated;
            }
            if (expected != length) return null;
            var raw = new byte[length];
            int input = 8, output = 0;
            while (input < data.Length)
            {
                int flags = data[input++];
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((flags & (1 << bit)) != 0)
                    {
                        if (input == data.Length || output == length) return null;
                        raw[output++] = data[input++];
                        continue;
                    }
                    if (input > data.Length - 2) return null;
                    int code = (data[input] << 8) | data[input + 1];
                    input += 2;
                    int distance = code >> 4;
                    if (distance == 0) return output == length ? raw : null;
                    int count = (code & 15) + 3;
                    if (count > length - output) return null;
                    for (int j = 0; j < count; j++, output++)
                        if (output >= distance) raw[output] = raw[output - distance];
                }
            }
            return null;
        }
    }
}
