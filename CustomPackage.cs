using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    sealed class PackageOptions
    {
        public uint MusicId;
        public string Title, Artist, Cover, Preview, Backing, Bonus, UniqueId;
        public double PreviewStart;
        public Dictionary<string, Dictionary<string, int>> Difficulty = new Dictionary<string, Dictionary<string, int>>();
        public List<string> Warnings = new List<string>();
    }

    static class CustomPackage
    {
        internal const string Target = "M32-007";
        internal static readonly string[] Parts = { "drum", "guitar", "bass" };
        internal static readonly string[] Levels = { "novice", "basic", "advanced", "extreme", "master" };
        internal static readonly string[] Variants = { "___k", "__bk", "_gbk", "d__k", "d_bk" };
        internal static readonly int[] Masks = { 0, 4, 6, 1, 5 };

        sealed class ChartSource
        {
            public Document Document;
            public SequenceBlock Chart;
            public SoundBank Bank;
        }

        internal static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = 128 * 1024 * 1024, RecursionLimit = 128 };
        }

        internal static byte[] JsonBytes(object data) { return new UTF8Encoding(false).GetBytes(Json().Serialize(data)); }

        internal static Dictionary<string, object> Object(object value)
        {
            var result = value as Dictionary<string, object>;
            if (result == null) throw new InvalidDataException("JSON 需要一个对象。");
            return result;
        }

        internal static string StringValue(Dictionary<string, object> data, string key, bool required = false)
        {
            object value;
            if (data.TryGetValue(key, out value) && value is string) return (string)value;
            if (required) throw new InvalidDataException("JSON 缺少字符串 " + key);
            return null;
        }

        internal static void WriteZip(string path, IDictionary<string, byte[]> files)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew))
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
                    foreach (var pair in files.OrderBy(e => e.Key, StringComparer.Ordinal))
                    {
                        var entry = archive.CreateEntry(pair.Key, CompressionLevel.Fastest);
                        using (var stream = entry.Open()) stream.Write(pair.Value, 0, pair.Value.Length);
                    }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static Dictionary<string, byte[]> ReadZip(string path)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            using (var archive = ZipFile.OpenRead(path))
                foreach (var entry in archive.Entries)
                {
                    if (entry.Name.Length == 0) continue;
                    string name = entry.FullName.Replace('\\', '/');
                    CustomArchives.SafePath(Path.GetTempPath(), name);
                    if (entry.Length > 128L * 1024 * 1024 || (total += entry.Length) > 512L * 1024 * 1024 ||
                        result.Count >= 4096 || result.ContainsKey(name)) throw new InvalidDataException("曲包存在重复路径或超出容量限制。");
                    using (var source = entry.Open())
                    using (var output = new MemoryStream((int)entry.Length))
                    {
                        var buffer = new byte[81920];
                        int read;
                        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (output.Length + read > entry.Length) throw new InvalidDataException("ZIP 成员超出申报长度。");
                            output.Write(buffer, 0, read);
                        }
                        if (output.Length != entry.Length) throw new InvalidDataException("ZIP 成员不完整。");
                        result.Add(name, output.ToArray());
                    }
                }
            string manifest = result.Keys.SingleOrDefault(k => k.Equals("package.json", StringComparison.OrdinalIgnoreCase) ||
                k.EndsWith("/package.json", StringComparison.OrdinalIgnoreCase));
            if (manifest != null && manifest.Contains("/"))
            {
                string prefix = manifest.Substring(0, manifest.LastIndexOf('/') + 1);
                if (result.Keys.Any(k => !k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("ZIP 包含曲包目录以外的成员。");
                return result.ToDictionary(p => p.Key.Substring(prefix.Length), p => p.Value, StringComparer.OrdinalIgnoreCase);
            }
            return result;
        }

        static SoundBank GetBank(Document document, SequenceBlock chart)
        {
            var bank = document.SoundBanks[chart.Strings ? 1 : 0];
            if (bank != null) return bank;
            var reader = document.Bank == null ? null : document.Bank(chart);
            return reader == null ? null : new SoundBank(reader(), chart.Modern, document.Name);
        }

        static byte[] MergeBank(IEnumerable<ChartSource> charts, bool strings, List<string> warnings)
        {
            var records = new List<byte[]>();
            var banks = new Dictionary<SoundBank, Dictionary<uint, ushort>>();
            var hashes = new Dictionary<string, ushort>(StringComparer.Ordinal);
            using (var payload = new MemoryStream())
            using (var sha = SHA256.Create())
            {
                foreach (var source in charts)
                {
                    Dictionary<uint, ushort> map;
                    if (source.Bank == null) map = new Dictionary<uint, ushort>();
                    else if (!banks.TryGetValue(source.Bank, out map)) banks.Add(source.Bank, map = new Dictionary<uint, ushort>());
                    var chart = source.Chart;
                    var rewritten = (Event[])chart.Events.Clone();
                    var missing = new HashSet<uint>();
                    for (int i = 0; i < rewritten.Length; i++)
                    {
                        Event note = rewritten[i];
                        if (!chart.IsNote(note)) continue;
                        uint id = chart.Sound(note);
                        ushort mapped;
                        if (!map.TryGetValue(id, out mapped))
                        {
                            var sample = source.Bank == null ? null : source.Bank.Find(id);
                            if (sample == null || (!strings && id >= 0xfff0 && id <= 0xfff2))
                            {
                                if (id != 0 && (strings || id < 0xfff0 || id > 0xfff2)) missing.Add(id);
                                if (id == 0 || (!strings && id >= 0xfff0 && id <= 0xfff2)) continue;
                                // Leave unmatched IDs at zero so they cannot resolve to another chart's sound.
                                mapped = 0;
                                if (chart.Auto(note))
                                {
                                    var silent = new Event((byte[])note.Bytes.Clone());
                                    silent.Bytes[45] = 0;
                                    rewritten[i] = note = silent;
                                }
                            }
                            else
                            {
                                byte[] data = source.Bank.Bytes;
                                int recordOffset = Bin.Int(data, 20) + source.Bank.Decoder.Samples.IndexOf(sample) * 64;
                                var record = new byte[64];
                                Buffer.BlockCopy(data, recordOffset, record, 0, record.Length);
                                Array.Clear(record, 0, 4);
                                Array.Clear(record, 26, 2);
                                sha.Initialize();
                                sha.TransformBlock(record, 0, record.Length, record, 0);
                                sha.TransformFinalBlock(data, sample.Offset, sample.Size);
                                string key = Convert.ToBase64String(sha.Hash);
                                if (!hashes.TryGetValue(key, out mapped))
                                {
                                    if (records.Count >= 0xffef) throw new InvalidDataException("合并音色超出游戏的 ID 范围。");
                                    mapped = (ushort)(records.Count + 1);
                                    hashes.Add(key, mapped);
                                    Sequence.Write(record, 0, (uint)payload.Length);
                                    Sequence.Write(record, 4, (uint)sample.Size);
                                    Sequence.WriteShort(record, 26, mapped);
                                    payload.Write(data, sample.Offset, sample.Size);
                                    BinaryXml.Pad(payload, 16);
                                    records.Add(record);
                                }
                                map.Add(id, mapped);
                            }
                        }
                        var replaced = new Event((byte[])note.Bytes.Clone());
                        Sequence.Write(replaced.Bytes, 32, mapped);
                        rewritten[i] = replaced;
                    }
                    chart.Events = rewritten;
                    if (missing.Count > 0 && warnings != null)
                        warnings.Add(chart.Label + " 缺失音色 " + String.Join(", ", missing.OrderBy(x => x)));
                }
                if (records.Count == 0)
                    return DtxAudio.CreateBank(new[] { new DtxAudio.Sample { Id = 0, Name = "Silent", Pan = 64, Pcm = new Pcm(new short[2], 48000, 1) } }, strings);
                var header = DtxAudio.CreateBank(new DtxAudio.Sample[0], strings);
                Sequence.Write(header, 8, (uint)records.Count);
                Sequence.Write(header, 24, (uint)(header.Length + 64 * records.Count));
                using (var bank = new MemoryStream())
                {
                    bank.Write(header, 0, header.Length);
                    foreach (var record in records) bank.Write(record, 0, record.Length);
                    payload.WriteTo(bank);
                    return bank.ToArray();
                }
            }
        }

        static SequenceBlock SharedTiming(IEnumerable<ChartSource> charts)
        {
            var timing = charts.Select(c => c.Document.Sequence.Blocks.FirstOrDefault(b => b.Kind == 1))
                .Distinct().OrderByDescending(b => b == null ? 0 : b.End).ToArray();
            if (timing.Length == 0 || timing.Any(b => b == null)) throw new InvalidDataException("缺少共享节拍。");
            var longest = timing[0];
            foreach (var other in timing.Skip(1))
            {
                if (other.Rate != longest.Rate || other.BeatDivision != longest.BeatDivision ||
                    !MusicalTiming(longest, other.End).SequenceEqual(MusicalTiming(other, other.End)))
                    throw new InvalidDataException("各难度的 BPM 或小节网格不同，无法合并共享节拍。");
            }
            return longest;
        }

        static IEnumerable<string> MusicalTiming(SequenceBlock timing, uint end)
        {
            return timing.Events.Where(e => e.Tick < end && (timing.Type(e) == 1 || timing.Type(e) == 2 ||
                timing.Type(e) == 5 || timing.Type(e) == 6)).Select(e => Convert.ToBase64String(e.Bytes.Take(56).ToArray()));
        }

        internal static Document CombineDtx(uint id, string path, DtxImport[] inputs, Document[] documents, Pcm backing)
        {
            var charts = documents.SelectMany(d => d.Sequence.Blocks.Where(b => b.Editable)
                .Select(b => new ChartSource { Document = d, Chart = b, Bank = GetBank(d, b) }))
                .OrderBy(c => c.Chart.Part).ThenBy(c => c.Chart.Level).ToArray();
            string idText = id.ToString("0000", CultureInfo.InvariantCulture);
            string prefix = charts.All(c => c.Chart.Strings) ? "g" : charts.All(c => !c.Chart.Strings) ? "d" : "m";
            var result = new Document { Source = path, Name = prefix + idText + ".sq3", ImportedDtx = true,
                DtxSource = inputs[0], DtxInputs = inputs, ImportedBacking = backing };
            var timing = SharedTiming(charts);
            foreach (var family in charts.GroupBy(c => c.Chart.Strings))
            {
                var original = family.Select(c => c.Bank).Distinct().ToArray();
                var bank = original.Length == 1 ? original[0] : new SoundBank(MergeBank(family, family.Key, null), true,
                    "spu" + idText + (family.Key ? "g.va3" : "d.va3"));
                result.SoundBanks[family.Key ? 1 : 0] = bank;
            }
            result.Sequence = Sequence.Combine(id, timing, charts.Select(c => c.Chart).ToArray());
            return result;
        }

        internal static void Build(Document[] documents, PackageOptions options, string output)
        {
            WriteZip(output, BuildFiles(documents, options, false));
        }

        internal static Dictionary<string, byte[]> BuildFiles(Document[] documents, PackageOptions options, bool hook)
        {
            if (options.MusicId == 0 || options.MusicId > (hook ? Int32.MaxValue : 9999))
                throw new InvalidDataException(hook ? "Hook 曲号必须为正 s32。" : "M32 曲号必须为 1–9999。");
            if (String.IsNullOrWhiteSpace(options.Title)) throw new InvalidDataException("请输入歌曲名称。");
            var all = new List<ChartSource>();
            foreach (var document in documents)
            {
                if (!document.Sequence.Modern) throw new InvalidDataException("请先把 SQ2 转为 SQ3。");
                foreach (var chart in document.Sequence.Blocks.Where(c => c.Editable && c.Level < Levels.Length))
                    all.Add(new ChartSource { Document = document, Bank = GetBank(document, chart),
                        Chart = new SequenceBlock(chart.Prefix, chart.HeaderOffset, chart.Events, chart.Suffix, chart.Modern) });
            }
            if (all.Count == 0 || all.GroupBy(c => new { c.Chart.Part, c.Chart.Level }).Any(g => g.Count() > 1))
                throw new InvalidDataException("曲包需要至少一个难度，每组乐器与难度只能有一个谱面。");
            string id = options.MusicId.ToString(hook ? "0" : "0000", CultureInfo.InvariantCulture);
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var manifestFiles = new Dictionary<string, object>();
            var partStems = new Pcm[3];
            var partBackings = options.Backing == null ? CustomDtxBacking.Sources(documents) : new Pcm[3];
            bool separated = partBackings.Any(pcm => pcm != null);
            var baseTracks = new List<Pcm>();
            if (options.Backing != null) baseTracks.Add(CustomAudio.Read(options.Backing));
            else
            {
                foreach (var candidate in documents.Select(d => d.ReadBaseBacking())
                    .Where(a => a != null).Distinct())
                    if (baseTracks.Count == 0) baseTracks.Add(candidate);
                    else if (!CustomDtxBacking.Equal(candidate, baseTracks[0]))
                        throw new InvalidDataException("各导入文件伴奏不同，请显式指定统一底轨。");
            }
            if (separated)
            {
                if (!options.Warnings.Contains(CustomDtxBacking.ReconstructionWarning)) options.Warnings.Add(CustomDtxBacking.ReconstructionWarning);
            }
            else if (baseTracks.Count == 0) options.Warnings.Add("未提供独立底轨。BGM 由已关联的谱面音色生成。");
            var familyBanks = new byte[2][];
            int minBpm = 0, maxBpm = 0;
            foreach (var family in all.GroupBy(c => c.Chart.Strings))
            {
                string letter = family.Key ? "g" : "d";
                string name = family.Key ? "guitar" : "drum";
                string seq = letter + id + ".sq3", bank = "spu" + id + letter + ".va3";
                var blocks = family.OrderBy(c => c.Chart.Part).ThenBy(c => c.Chart.Level).ToArray();
                var timing = SharedTiming(blocks);
                var tempos = timing.Events.Where(e => timing.Type(e) == 1).Select(e => Bin.UInt(e.Bytes, 52))
                    .Where(u => u != 0).Select(u => (int)Math.Round(60000000.0 / u)).ToArray();
                if (tempos.Length > 0)
                {
                    minBpm = minBpm == 0 ? tempos.Min() : Math.Min(minBpm, tempos.Min());
                    maxBpm = Math.Max(maxBpm, tempos.Max());
                }
                byte[] merged = MergeBank(blocks, family.Key, options.Warnings);
                familyBanks[family.Key ? 1 : 0] = merged;
                files.Add(bank, merged);
                files.Add(seq, Sequence.Combine(options.MusicId, timing, blocks.Select(b => b.Chart).ToArray()).Encode());
                manifestFiles.Add(name, new Dictionary<string, string> { { "seq", seq }, { "sound", bank },
                    { "preview", "i" + id + (family.Key ? "gf" : "dm") + ".bin" } });
            }
            foreach (var part in all.GroupBy(c => c.Chart.Part))
            {
                var preferred = part.OrderByDescending(c => c.Chart.Level).First();
                var chart = preferred.Chart;
                var bank = familyBanks[chart.Strings ? 1 : 0];
                partStems[part.Key] = ChartPreview.RenderWithBacking(chart, chart.Events, null, bank, null, CancellationToken.None);
                Dictionary<string, int> ratings;
                if (!options.Difficulty.TryGetValue(Parts[part.Key], out ratings))
                    options.Difficulty.Add(Parts[part.Key], ratings = new Dictionary<string, int>());
                foreach (var source in part)
                {
                    string level = Levels[source.Chart.Level];
                    if (!ratings.ContainsKey(level))
                    {
                        ratings.Add(level, 100);
                        options.Warnings.Add(source.Chart.Label + " 未填写等级，暂用 1.00。");
                    }
                }
            }
            // Equal lengths keep the variants aligned for phase isolation and for game playback.
            int chartFrames = checked((int)Math.Ceiling(all.Max(c => (double)c.Chart.End / c.Chart.Rate) * 48000));
            if (chartFrames > 30 * 1024 * 1024) throw new InvalidDataException("谱面过长，超出 BGM 渲染范围。");
            var backing = separated ? null : CustomAudio.MixPadded(Math.Max(1, chartFrames),
                baseTracks.Select(t => Tuple.Create(t, 1.0)).ToArray());
            var bgm = new Dictionary<string, string>();
            for (int i = 0; i < Variants.Length; i++)
            {
                Pcm mix;
                if (separated) mix = CustomDtxBacking.Variant(partBackings, partStems, Masks[i], options.Warnings);
                else
                {
                    var inputs = new List<Tuple<Pcm, double>> { Tuple.Create(backing, 0.65) };
                    for (int part = 0; part < 3; part++)
                        if ((Masks[i] & (1 << part)) != 0 && partStems[part] != null)
                            inputs.Add(Tuple.Create(partStems[part], 0.35));
                    mix = CustomAudio.Mix(inputs.ToArray());
                }
                string filename = "bgm" + id + Variants[i] + ".bin";
                files.Add(filename, CustomAudio.EncodeBmp(mix));
                bgm.Add(Variants[i], filename);
            }
            manifestFiles.Add("bgm", bgm);
            var preview = options.Preview == null
                ? CustomAudio.Preview(separated ? CustomDtxBacking.Variant(partBackings, partStems, 7, options.Warnings) :
                    CustomAudio.Mix(new[] { backing }.Concat(partStems).Select(t => Tuple.Create(t, 0.5)).ToArray()), options.PreviewStart)
                : CustomAudio.Mix(Tuple.Create(CustomAudio.Read(options.Preview), 1.0));
            byte[] previewFile = CustomAudio.EncodeBmp(preview);
            if (!hook || all.Any(c => !c.Chart.Strings)) files.Add("i" + id + "dm.bin", previewFile);
            if (!hook || all.Any(c => c.Chart.Strings)) files.Add("i" + id + "gf.bin", previewFile);
            string bonus = "event" + id + ".ev2";
            var events = BuildBonus(options.MusicId, options.Bonus);
            if (options.Bonus != null) RemapBonus(events, all, options.Warnings);
            files.Add(bonus, BinaryXml.Encode(events));
            manifestFiles.Add("event", bonus);
            var graphics = new Dictionary<string, string>();
            if (!hook && options.Cover != null)
            {
                files.Add("pre.png", Cover(options.Cover, 384));
                files.Add("pre-small.png", Cover(options.Cover, 64));
                graphics.Add("jacket", "pre.png");
                graphics.Add("jacket_small", "pre-small.png");
            }
            var manifest = new Dictionary<string, object> {
                { "target", Target }, { "music_id", options.MusicId }, { "unique_id", options.UniqueId ?? StableId(options) },
                { "title", options.Title }, { "artist", options.Artist ?? "" }, { "title_ascii", Ascii(options.Title) }, { "artist_ascii", Ascii(options.Artist) },
                { "bpm", minBpm }, { "bpm2", maxBpm }, { "difficulty", options.Difficulty }, { "files", manifestFiles },
                { "graphics", graphics }, { "studio_warnings", options.Warnings.Select(CustomHookReport.SanitizeWarning).Distinct().ToArray() }
            };
            var phraseSource = documents.FirstOrDefault(d => d.Phrases.Length > 0);
            if (phraseSource != null)
                manifest.Add("phrase_list", new { version = 1, phrases = phraseSource.Phrases.Select(p => new { address = p.Milliseconds, type = p.Type }).ToArray() });
            files.Add("package.json", JsonBytes(manifest));
            return files;
        }

        static string StableId(PackageOptions options)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Target + "/" + options.MusicId + "\n" + options.Title + "\n" + options.Artist)),
                    0, 16).Replace("-", "").ToLowerInvariant();
        }

        static void RemapBonus(XElement root, List<ChartSource> charts, List<string> warnings)
        {
            foreach (var game in root.Descendants("game"))
            {
                int? part = (int?)game.Element("gametype");
                foreach (var item in game.Descendants("event").Where(e => (int?)e.Element("eventtype") == 0).ToArray())
                {
                    uint beat = (uint)item.Element("time"), id = (uint)item.Element("note");
                    int level = (int?)item.Element("gamelevel") ?? 0;
                    var matches = new Dictionary<uint, int>();
                    foreach (var source in charts.Where(s => s.Chart.Part == part && (level == 0 || (level & (1 << s.Chart.Level)) != 0)))
                        for (int i = 0; i < source.Chart.Original.Length; i++)
                        {
                            var e = source.Chart.Original[i];
                            if (!source.Chart.IsNote(e) || source.Chart.Sound(e) != id || Bin.UInt(e.Bytes, 16) != beat) continue;
                            uint remapped = source.Chart.Sound(source.Chart.Events[i]);
                            int mask;
                            matches.TryGetValue(remapped, out mask);
                            matches[remapped] = mask | (1 << source.Chart.Level);
                        }
                    foreach (var pair in matches)
                    {
                        var copy = new XElement(item);
                        copy.Element("note").Value = pair.Key.ToString(CultureInfo.InvariantCulture);
                        var difficulty = copy.Element("gamelevel");
                        if (difficulty == null) copy.Add(BinaryXml.Typed("gamelevel", "u32", pair.Value));
                        else difficulty.Value = pair.Value.ToString(CultureInfo.InvariantCulture);
                        item.AddBeforeSelf(copy);
                    }
                    if (matches.Count == 0) warnings.Add("EV2 无匹配音符：乐器 " + part + "，拍点 " + beat + "，音色 " + id);
                    item.Remove();
                }
            }
        }

        internal static string Ascii(string value)
        {
            return new string((value ?? "").Where(c => c >= 32 && c < 127).Take(15).ToArray());
        }

        static byte[] Cover(string path, int side)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(Path.GetFullPath(path));
            image.EndInit();
            var square = new CroppedBitmap(image, new System.Windows.Int32Rect((image.PixelWidth - Math.Min(image.PixelWidth, image.PixelHeight)) / 2,
                (image.PixelHeight - Math.Min(image.PixelWidth, image.PixelHeight)) / 2, Math.Min(image.PixelWidth, image.PixelHeight), Math.Min(image.PixelWidth, image.PixelHeight)));
            var scaled = new TransformedBitmap(square, new System.Windows.Media.ScaleTransform(side / (double)square.PixelWidth, side / (double)square.PixelHeight));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            using (var output = new MemoryStream()) { encoder.Save(output); return output.ToArray(); }
        }

        internal static XElement ReadXml(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length > 0 && bytes[0] == 0xa0) return BinaryXml.Decode(bytes);
            using (var stream = new MemoryStream(bytes)) return XElement.Load(stream, LoadOptions.None);
        }

        internal static XElement BuildBonus(uint id, string path)
        {
            var music = new XElement("music", BinaryXml.Typed("musicid", "u32", id));
            if (path != null)
            {
                XElement root = ReadXml(path);
                XElement original = root.Elements("music").SingleOrDefault();
                if (root.Name != "xg_eventdata" || original == null) throw new InvalidDataException("EV2 需要恰好一首歌曲。");
                foreach (var game in original.Elements("game")) music.Add(new XElement(game));
            }
            else
                foreach (int part in new[] { 2, 0 })
                    music.Add(new XElement("game", BinaryXml.Typed("gametype", "u32", part),
                        new XElement("events", BinaryXml.Typed("eventtype", "u32", part == 0 ? 0 : 1))));
            return new XElement("xg_eventdata", BinaryXml.Typed("version", "u32", 2), music);
        }
    }
}
