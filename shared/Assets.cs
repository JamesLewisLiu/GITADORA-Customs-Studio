using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace GfdmAudio
{
    sealed class Asset
    {
        public string Name, Path, Hash;
        public int Size;

        public byte[] Read()
        {
            if (Size > 64 * 1024 * 1024 || new FileInfo(Path).Length != Size)
                throw new InvalidDataException("资源大小异常：" + Name);
            byte[] bytes = File.ReadAllBytes(Path);
            using (var sha = SHA256.Create())
                if (bytes.Length != Size || Hex.Bytes(sha.ComputeHash(bytes), 0, 32) != Hash)
                    throw new InvalidDataException("资源校验失败：" + Name);
            return bytes;
        }
    }

    static class Hex
    {
        public static string Bytes(byte[] data, int offset, int count)
        {
            return BitConverter.ToString(data, offset, count).Replace("-", "").ToLowerInvariant();
        }
    }

    enum SessionRole { Solo, Local, Partner, Cpu }
    enum SessionListen { Full, Local, Partners }

    sealed class Part
    {
        public Asset Chart, Bank;
        public int Instrument;
        public SessionRole Role;
        public int Pan = 64;

        public Part SessionSeat(SessionRole role, int pan = 64)
        {
            return new Part { Chart = Chart, Bank = Bank, Instrument = Instrument, Role = role, Pan = pan };
        }
    }

    sealed class Track
    {
        public string Label;
        public Asset Bgm, Bank;
        public Part[] Parts;
        public int EffectInstrument = -1;
        public bool IsSession;
        public bool SupportsEffects { get { return EffectInstrument >= 0; } }
        public bool SupportsPartnerEffects
        {
            get { return IsSession && Parts.Any(p => p.Role == SessionRole.Partner && p.Instrument != 0); }
        }
        public override string ToString() { return Label; }
    }

    sealed class Song
    {
        public string Id, Title, ShortTitle;
        public readonly List<Track> Tracks = new List<Track>();
    }

    sealed class Catalog
    {
        const string Music = "/data/product/music/";
        static readonly byte[] TitleKey = { 0x32, 0x2b, 0x2e, 0x35, 0x38, 0x3e, 0x3b, 0x2e, 0x41 };
        static readonly Dictionary<string, string> FullTitles = ReadFullTitles();
        readonly Dictionary<ulong, Asset> entries = new Dictionary<ulong, Asset>();
        public readonly List<Song> Songs = new List<Song>();
        public readonly Song SystemSounds = new Song { Id = "—", Title = "系统音乐与音效" };

        static Dictionary<string, string> ReadFullTitles()
        {
            var titles = new Dictionary<string, string>(StringComparer.Ordinal);
            using (Stream stream = typeof(Catalog).Assembly.GetManifestResourceStream("full-titles.tsv"))
            {
                if (stream == null) return titles;
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        int separator = line.LastIndexOf('\t');
                        titles.Add(line.Substring(0, separator), line.Substring(separator + 1));
                    }
                }
            }
            return titles;
        }

        public static string DataDirectory(string path)
        {
            if (String.IsNullOrWhiteSpace(path))
                return null;
            string full = Path.GetFullPath(path);
            foreach (string candidate in new[] { full, Path.Combine(full, "data"), Path.Combine(full, "Shared", "data") })
                if (Directory.Exists(Path.Combine(candidate, "_loose", "objects")))
                    return candidate;
            return null;
        }

        public static int[] Versions(string root)
        {
            return Enumerable.Range(4, 5).Where(v =>
                File.Exists(Path.Combine(root, "_loose", "v" + v, "manifest.bin"))).ToArray();
        }

        public Catalog(string root, int version)
        {
            string loose = Path.Combine(root, "_loose");
            string versionDirectory = Path.Combine(loose, "v" + version);
            string manifest = Path.Combine(versionDirectory, "manifest.bin");
            if (new FileInfo(manifest).Length > 2 * 1024 * 1024)
                throw new InvalidDataException("资源清单过大。");
            byte[] data = File.ReadAllBytes(manifest);
            int count = data.Length >= 48 ? Bin.Int(data, 12) : 0;
            if (count <= 0 || 48L + count * 64L != data.Length ||
                Encoding.ASCII.GetString(data, 0, 8) != "GFDMLFS1" || Bin.Int(data, 8) != 1)
                throw new InvalidDataException("资源清单格式错误。");
            using (var sha = SHA256.Create())
            using (var packIndex = File.OpenRead(Path.Combine(versionDirectory, "packinfo.bin")))
                if (Hex.Bytes(sha.ComputeHash(packIndex), 0, 32) != Hex.Bytes(data, 16, 32))
                    throw new InvalidDataException("manifest.bin 与本版 packinfo.bin 不匹配。");
            for (int i = 48; i < data.Length; i += 64)
            {
                string hash = Hex.Bytes(data, i + 32, 32);
                entries.Add(Key(Bin.UInt(data, i + 16), Bin.Short(data, i + 20)), new Asset {
                    Path = Path.Combine(loose, "objects", hash + ".bin"), Hash = hash,
                    Size = Bin.Int(data, i + 28)
                });
            }
            Asset mdb = Find(Music + (version < 6 ? "mdb.bin" : "mdbe.bin"));
            if (mdb == null)
                throw new InvalidDataException("本版清单缺少曲库 MDB。");
            ReadSongs(mdb.Read(), version);
            ReadSystem();
        }

        static ulong Key(uint crc32, int crc16) { return ((ulong)crc32 << 16) | (uint)crc16; }

        Asset Find(uint crc32, int crc16, string name)
        {
            Asset stored;
            if (!entries.TryGetValue(Key(crc32, crc16), out stored))
                return null;
            return new Asset { Name = name, Path = stored.Path, Hash = stored.Hash, Size = stored.Size };
        }

        internal Asset Find(string path)
        {
            uint crc32 = 0xffffffff;
            int crc16 = 0xffff;
            foreach (char value in path)
            {
                crc32 ^= value;
                crc16 ^= value;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc32 = (crc32 >> 1) ^ ((crc32 & 1) == 0 ? 0u : 0xedb88320u);
                    crc16 = (crc16 >> 1) ^ ((crc16 & 1) == 0 ? 0 : 0x8408);
                }
            }
            return Find(~crc32, crc16 ^ 0xffff, path);
        }

        void ReadSongs(byte[] data, int version)
        {
            if (version >= 6)
            {
                Array.Reverse(data);
                for (int i = 0; i < data.Length; i++)
                {
                    int cycle = (i / 9) * 9;
                    data[i] ^= (byte)(i + 16 * (i % 8) + (TitleKey[i % 9] ^ (cycle - i + 127)) - cycle);
                }
            }
            if (data.Length < 64 || Encoding.ASCII.GetString(data, 0, 8) != "GF/DMmdb")
                throw new InvalidDataException("无法读取本版曲库 MDB。");
            int start = Bin.Short(data, 16), count = Bin.Short(data, 20);
            int stride = version == 4 ? 188 : 192;
            if (start < 64 || start + count * stride > data.Length)
                throw new InvalidDataException("曲库 MDB 长度错误。");
            for (int i = 0; i < count; i++)
            {
                int row = start + i * stride;
                int id = Bin.Int(data, row);
                if (id < 0 || id > 9999)
                    continue;
                string code = id.ToString("0000");
                string shortTitle = Bin.Name(data, row + 32, 16);
                string fullTitle;
                if (!FullTitles.TryGetValue(code + "\t" + shortTitle, out fullTitle)) fullTitle = shortTitle;
                var song = new Song { Id = code, Title = fullTitle, ShortTitle = shortTitle };
                string folder = Music + "m" + song.Id + "/";
                string bgm = folder + "bgm" + song.Id;
                Asset baseTrack = Find(bgm + "___k.bin");
                Asset bassTrack = Find(bgm + "__bk.bin");
                Asset guitarBassTrack = Find(bgm + "_gbk.bin");
                Asset drumTrack = Find(bgm + "d__k.bin");
                Asset drumBassTrack = Find(bgm + "d_bk.bin");
                Asset dmBank = Find(folder + "spu" + song.Id + "d.va3");
                Asset gfBank = Find(folder + "spu" + song.Id + "g.va3");
                Asset dmChart = Find(folder + "d" + song.Id + ".sq2");
                Asset gfChart = Find(folder + "g" + song.Id + ".sq2");
                var drum = new Part { Bank = dmBank, Chart = dmChart, Instrument = 0 };
                var guitar = new Part { Bank = gfBank, Chart = gfChart, Instrument = 1 };
                var bass = new Part { Bank = gfBank, Chart = gfChart, Instrument = 2 };
                AddMix(song, "整曲 · DM 谱面混音", guitarBassTrack, -1, drum);
                AddMix(song, "整曲 · GF 谱面混音", drumBassTrack, 1, guitar);
                AddMix(song, "整曲 · 贝斯谱面混音", drumTrack, 2, guitar, bass);
                var guitar1 = guitar.SessionSeat(SessionRole.Local, 1);
                var guitar2 = guitar.SessionSeat(SessionRole.Partner, 127);
                var bass2 = bass.SessionSeat(SessionRole.Partner, 127);
                var drumPartner = drum.SessionSeat(SessionRole.Partner);
                AddSession(song, "吉他＋贝斯＋鼓", baseTrack, guitar1, bass2, drumPartner);
                AddSession(song, "吉他＋吉他", drumBassTrack, guitar1, guitar2);
                AddSession(song, "吉他＋贝斯", drumTrack, guitar1, bass2);
                AddSession(song, "吉他＋鼓", bassTrack, guitar1, drumPartner);
                AddSession(song, "贝斯＋鼓", baseTrack, bass.SessionSeat(SessionRole.Local, 1), drumPartner,
                    guitar.SessionSeat(SessionRole.Cpu));
                Add(song, "选曲试听 · GF", Find(folder + "i" + song.Id + "gf.bin"));
                Add(song, "选曲试听 · DM", Find(folder + "i" + song.Id + "dm.bin"));
                Add(song, "伴奏 · _gbk", guitarBassTrack);
                Add(song, "伴奏 · d_bk", drumBassTrack);
                Add(song, "伴奏 · ___k", baseTrack);
                Add(song, "伴奏 · __bk", bassTrack);
                Add(song, "伴奏 · d__k", drumTrack);
                Add(song, "吉他／贝斯音色", gfBank, true);
                Add(song, "鼓音色", dmBank, true);
                if (song.Tracks.Count > 0)
                    Songs.Add(song);
            }
            Songs.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
        }

        void ReadSystem()
        {
            string path = Music + "system/";
            const string names = "title konami session clear ranking result select playdata battle battle01 battle02 b_result b_info"
                + " g_info g_result q_select q_result p_custom information scale_check phase_check volume_check";
            foreach (string name in names.Split(' ').Concat(
                from v in Enumerable.Range(4, 5) from i in Enumerable.Range(1, 12)
                select "V" + v + "CM" + i.ToString("00")))
            {
                foreach (string instrument in new[] { "gf", "dm" })
                    Add(SystemSounds, name + " · " + instrument.ToUpperInvariant(),
                        Find(path + name + "_" + instrument + ".bin"));
            }
            foreach (string instrument in new[] { "gf", "dm" })
                foreach (int v in Enumerable.Range(4, 5))
                {
                    string prefix = instrument + "v" + v + "_";
                    Add(SystemSounds, prefix + "se", Find(path + prefix + "se.va3"), true);
                    foreach (int voice in Enumerable.Range(0, 12))
                    {
                        string name = prefix + "v" + voice.ToString("00");
                        Add(SystemSounds, name, Find(path + name + ".va3"), true);
                    }
                }
        }

        static void Add(Song song, string label, Asset asset, bool bank = false)
        {
            if (asset != null)
                song.Tracks.Add(new Track { Label = label, Bgm = bank ? null : asset, Bank = bank ? asset : null });
        }

        static void AddMix(Song song, string label, Asset track, int effectInstrument, params Part[] parts)
        {
            if (track != null && parts.All(p => p.Chart != null && p.Bank != null))
                song.Tracks.Add(new Track { Label = label, Bgm = track, Parts = parts, EffectInstrument = effectInstrument });
        }

        static void AddSession(Song song, string label, Asset bgm, params Part[] parts)
        {
            if (bgm == null || parts.Any(p => p.Chart == null || p.Bank == null))
                return;
            song.Tracks.Add(new Track { Label = "Session · " + label, Bgm = bgm, Parts = parts,
                IsSession = true, EffectInstrument = parts[0].Instrument });
        }
    }
}
