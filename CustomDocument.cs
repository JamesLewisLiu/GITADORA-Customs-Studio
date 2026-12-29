using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Classic = GfdmAudio;
using Modern = GitadoraAudio;

namespace GfdmChartEditor
{
    sealed class Document
    {
        public Sequence Sequence;
        public string Name, Source, ArchivePath;
        public uint OriginalMusicId;
        public bool ImportedDtx;
        public DtxImport DtxSource;
        public DtxImport[] DtxInputs;
        public Func<SequenceBlock, Func<byte[]>> Backing, Bank;
        public Func<byte[]> BaseBacking;
        public Func<SequenceBlock, Modern.Asset> IfsBacking;
        public Classic.Pcm ImportedBacking;
        public readonly Classic.Pcm[] ImportedPartBackings = new Classic.Pcm[3];
        internal Classic.Pcm ImportedBackingFor(SequenceBlock block)
        {
            return block != null && block.Part >= 0 && block.Part < ImportedPartBackings.Length && ImportedPartBackings[block.Part] != null
                ? ImportedPartBackings[block.Part] : ImportedBacking;
        }
        internal Classic.Pcm ReadBaseBacking()
        {
            if (ImportedPartBackings.Any(pcm => pcm != null)) return null;
            if (ImportedBacking != null && (IfsBacking == null || BaseBacking == null)) return ImportedBacking;
            return BaseBacking == null ? null : Classic.Adpcm.ReadBgm(BaseBacking());
        }

        internal Classic.Pcm ReadBacking(SequenceBlock block)
        {
            if (block != null && block.Part < ImportedPartBackings.Length && ImportedPartBackings[block.Part] != null) return ImportedPartBackings[block.Part];
            var asset = IfsBacking == null ? null : IfsBacking(block);
            if (asset != null) return Classic.Adpcm.ReadBgm(asset.Read());
            if (ImportedBacking != null) return ImportedBacking;
            var read = Backing == null ? null : Backing(block);
            return read == null ? null : Classic.Adpcm.ReadBgm(read());
        }
        public Func<SequenceBlock, string> LooseBankPath;
        public readonly SoundBank[] SoundBanks = new SoundBank[2];
        public SoundBank DefaultDrums { get; set; }
        public Func<byte[]> DrumDefaults;
        public string PhrasePath, PhraseError;
        public PhraseSection[] Phrases = PhraseTable.Empty;
        Sequence savedSequence;
        Event[][] savedEvents;
        public bool Dirty { get { return Sequence != savedSequence || Sequence.Blocks.Where((block, i) => block.Events != savedEvents[i]).Any(); } }
        public void MarkSaved()
        {
            savedSequence = Sequence;
            savedEvents = Sequence.Blocks.Select(block => block.Events).ToArray();
        }
        public string DisplayName
        {
            get
            {
                string stem = Path.GetFileNameWithoutExtension(Name);
                return Sequence.MusicId != OriginalMusicId && stem.Length == 5 &&
                    (stem[0] == 'd' || stem[0] == 'g' || stem[0] == 'm') && stem.Skip(1).All(Char.IsDigit)
                    ? stem[0] + Sequence.MusicId.ToString("0000") + Sequence.Extension : Name;
            }
        }
        public override string ToString() { return DisplayName + (Dirty ? " *" : ""); }
    }

    // Chart and audio I/O shared by the graphical editor and the standalone CLI.
    sealed partial class Editor
    {
        static Document MakeDocument(Sequence sequence, string name, string source, Func<SequenceBlock, Func<byte[]>> backing = null)
        {
            var result = new Document { Sequence = sequence, Name = name, Source = source, Backing = backing };
            result.MarkSaved();
            return result;
        }

        internal static Document[] ReadPath(string path)
        {
            if (new[] { ".dsq", ".gsq" }.Contains(Path.GetExtension(path).ToLowerInvariant()))
            {
                string format = CustomLegacy.Detect(path);
                if (format == null) throw new InvalidDataException("请用 CLI 的 --input-format 指定无文件头的旧谱格式。");
                return new[] { CustomLegacy.Read(path, format, -1, 3, 0, 120) };
            }
            if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
                return new[] { MakeDocument(CustomCharts.ReadJson(path), Path.GetFileName(path), path) };
            if (!path.EndsWith(".ifs", StringComparison.OrdinalIgnoreCase))
            {
                var sequence = Sequence.Read(Modern.Asset.Loose(path).Read());
                var document = MakeDocument(sequence, Path.GetFileName(path), path);
                string id = sequence.MusicId.ToString("0000");
                string folder = Path.GetDirectoryName(path);
                document.BaseBacking = ReadNearby(folder, "bgm" + id + "___k_xg.bin", "bgm" + id + "___k.bin");
                document.Backing = chart => ReadNearby(folder, "bgm" + id + BackingSuffix(chart) + "_xg.bin",
                    "bgm" + id + BackingSuffix(chart) + ".bin", "bgm" + id + "___k.bin");
                document.LooseBankPath = chart => Path.Combine(folder, "spu" + id + (chart.Strings ? "g.va3" : "d.va3"));
                document.Bank = chart =>
                {
                    string bankPath = document.LooseBankPath(chart);
                    return File.Exists(bankPath) ? (Func<byte[]>)Modern.Asset.Loose(bankPath).Read : null;
                };
                return WithNearbyPhrases(new[] { document }, path);
            }
            var dir = Path.GetDirectoryName(path);
            var name = Path.GetFileNameWithoutExtension(path);
            string code = name.Split('_')[0];
            string main = Path.Combine(dir, code + "_seq.ifs"), split = Path.Combine(dir, code + "_seq-p0.ifs");
            var paths = new List<string> { path };
            if (String.Equals(path, main, StringComparison.OrdinalIgnoreCase) && File.Exists(split)) paths.Add(split);
            if (String.Equals(path, split, StringComparison.OrdinalIgnoreCase) && File.Exists(main)) paths.Insert(0, main);
            var assets = new Dictionary<string, Modern.Asset>(StringComparer.OrdinalIgnoreCase);
            var banks = new Dictionary<string, Modern.Asset>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in paths)
                foreach (var asset in Modern.Ifs.Members(file))
                {
                    string leaf = Path.GetFileName(asset.Name);
                    if (asset.Name.EndsWith(".sq3", StringComparison.OrdinalIgnoreCase))
                        assets[leaf] = asset;
                    if (asset.Name.EndsWith(".va3", StringComparison.OrdinalIgnoreCase) && !banks.ContainsKey(leaf))
                        banks.Add(leaf, asset);
                }
            string bgm = Path.Combine(dir, code + "_bgm.ifs");
            var sound = File.Exists(bgm) && !Modern.Ifs.Placeholder(bgm) ? Modern.Ifs.Members(bgm) : new List<Modern.Asset>();
            string songId = code.TrimStart('m');
            var defaults = new DirectoryInfo(dir);
            Func<byte[]> readDefaults = null;
            while (defaults != null)
            {
                readDefaults = ReadNearby(Path.Combine(defaults.FullName, "product", "music", "system"), "dmxg_dflt.va3");
                if (readDefaults != null) break;
                defaults = defaults.Parent;
            }
            var documents = assets.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(pair =>
            {
                var document = MakeDocument(Sequence.Read(pair.Value.Read()), pair.Key, pair.Value.Source, chart =>
                {
                    string prefix = "bgm" + songId;
                    var backing = sound.FirstOrDefault(a => Path.GetFileName(a.Name).StartsWith(prefix + BackingSuffix(chart), StringComparison.OrdinalIgnoreCase))
                        ?? sound.FirstOrDefault(a => Path.GetFileName(a.Name).StartsWith(prefix + "___k", StringComparison.OrdinalIgnoreCase));
                    return backing == null ? null : (Func<byte[]>)backing.Read;
                });
                document.Bank = chart =>
                {
                    Modern.Asset bank;
                    return banks.TryGetValue("spu" + songId + (chart.Strings ? "g.va3" : "d.va3"), out bank)
                        ? (Func<byte[]>)bank.Read : null;
                };
                document.DrumDefaults = readDefaults;
                document.ArchivePath = path;
                var baseAudio = sound.FirstOrDefault(a => Path.GetFileName(a.Name).StartsWith("bgm" + songId + "___k", StringComparison.OrdinalIgnoreCase));
                document.BaseBacking = baseAudio == null ? null : (Func<byte[]>)baseAudio.Read;
                return document;
            }).ToArray();
            return WithNearbyPhrases(documents, path);
        }

        static Document[] WithNearbyPhrases(Document[] docs, string source)
        {
            var modern = docs.Where(document => document.Sequence.Modern).ToArray();
            if (modern.Length == 0) return docs;
            string path = PhraseTable.FindNearby(source);
            if (path == null) return docs;
            try
            {
                var table = new PhraseTable(path);
                foreach (var document in modern) SetPhrases(document, table, table.ForSong(document.Sequence.MusicId));
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is XmlException || error is InvalidDataException || error is UnauthorizedAccessException)) throw;
                foreach (var document in modern)
                    if (document.PhrasePath == null) document.PhraseError = error.Message;
            }
            return docs;
        }

        static void SetPhrases(Document document, PhraseTable table, PhraseSection[] phrases)
        {
            document.PhrasePath = table.Path;
            document.Phrases = phrases;
            document.PhraseError = null;
        }

        static string BackingSuffix(SequenceBlock chart)
        { return chart.Part == 0 ? "_gbk" : chart.Part == 2 ? "d__k" : "d_bk"; }

        static Func<byte[]> ReadNearby(string folder, params string[] names)
        {
            var path = names.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
            return path == null ? null : (Func<byte[]>)Modern.Asset.Loose(path).Read;
        }

        internal static void WriteFileAtomically(string path, byte[] bytes)
        {
            string staging = Path.Combine(Path.GetDirectoryName(path), "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { output.Write(bytes, 0, bytes.Length); output.Flush(true); }
                if (File.Exists(path)) File.Replace(staging, path, null);
                else File.Move(staging, path);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }

        internal static Classic.Pcm ReadPcmWave(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream))
            {
                const uint riff = 0x46464952, wave = 0x45564157, fmt = 0x20746D66, data = 0x61746164;
                if (stream.Length < 44 || reader.ReadUInt32() != riff)
                    throw new InvalidDataException("无法读取 16 位 PCM WAV。");
                reader.ReadUInt32();
                if (reader.ReadUInt32() != wave) throw new InvalidDataException("无法读取 WAV。");
                int channels = 0, rate = 0;
                while (stream.Position + 8 <= stream.Length)
                {
                    uint kind = reader.ReadUInt32(), length = reader.ReadUInt32();
                    long start = stream.Position;
                    if ((long)length > stream.Length - start) break;
                    if (kind == fmt && length >= 16)
                    {
                        int format = reader.ReadUInt16();
                        channels = reader.ReadUInt16(); rate = reader.ReadInt32();
                        reader.ReadInt32(); reader.ReadInt16();
                        int bits = reader.ReadUInt16();
                        if (format != 1 || bits != 16 || channels < 1 || channels > 2 || rate < 8000 || rate > 192000)
                            throw new InvalidDataException("需要单声道或双声道的 16 位 PCM WAV。");
                    }
                    if (kind == data && channels != 0 && length > 0 && length <= 128 * 1024 * 1024 && length % (channels * 2) == 0)
                    {
                        // Keep only the final PCM plus one small buffer, even for a full backing track.
                        var pcm = new short[length / sizeof(short)];
                        var buffer = new byte[Math.Min(65536, (int)length)];
                        int offset = 0;
                        while (offset < length)
                        {
                            int count = stream.Read(buffer, 0, Math.Min(buffer.Length, (int)length - offset));
                            if (count == 0) throw new EndOfStreamException("WAV 数据无效或过大。");
                            Buffer.BlockCopy(buffer, 0, pcm, offset, count);
                            offset += count;
                        }
                        return new Classic.Pcm(pcm, rate, channels);
                    }
                    stream.Position = start + length + (length & 1);
                }
                throw new InvalidDataException("WAV 数据无效或过大。");
            }
        }
    }
}
