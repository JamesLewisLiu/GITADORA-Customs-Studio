using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using GfdmAudio;

namespace GfdmChartEditor
{
    sealed class DtxImport
    {
        sealed class Chip
        {
            public int Measure, Channel, Id;
            public decimal Fraction, Beat;
        }

        sealed class Hit
        {
            public Chip Source;
            public int Part, Lane, Id;
            public decimal Beat;
            public decimal? HoldEnd;
            public bool Auto, Wail;
        }

        struct Tempo
        {
            public decimal Beat, Tick, Bpm;
        }

        static readonly Regex Directive = new Regex(@"^\s*#([A-Za-z0-9_]+)\s*:?\s*(.*?)\s*$");
        static readonly Regex MeasureTag = new Regex(@"^[0-9]{3}[0-9A-F]{2}$");
        static readonly Regex DifficultyTag = new Regex(@"(?:^|[^A-Z])(NOV|BSC|ADV|EXT|MAS)(?:[^A-Z]|$)", RegexOptions.IgnoreCase);
        static readonly Dictionary<int, int> DrumLanes = new Dictionary<int, int> {
            {0x11,0}, {0x12,1}, {0x13,2}, {0x14,3}, {0x15,4}, {0x16,5}, {0x17,7}, {0x18,0}, {0x1a,6}, {0x1b,8}, {0x1c,8}
        };
        // Index by the destination RGBYP mask. The DTX channel order is different for each instrument.
        internal static readonly int[] GuitarChannels = {
            0x20,0x24,0x22,0x26,0x21,0x25,0x23,0x27, 0x93,0x97,0x95,0x99,0x94,0x98,0x96,0x9a,
            0x9b,0x9f,0x9d,0xaa,0x9c,0xa9,0x9e,0xab, 0xac,0xd0,0xae,0xd2,0xad,0xd1,0xaf,0xd3
        };
        internal static readonly int[] BassChannels = {
            0xa0,0xa4,0xa2,0xa6,0xa1,0xa5,0xa3,0xa7, 0xc5,0xca,0xc8,0xcc,0xc6,0xcb,0xc9,0xcd,
            0xce,0xdc,0xda,0xde,0xcf,0xdd,0xdb,0xdf, 0xe1,0xe5,0xe3,0xe7,0xe2,0xe6,0xe4,0xe8
        };

        readonly string path;
        readonly DtxZip archive;
        readonly List<Chip> chips = new List<Chip>();
        readonly List<Hit> hits = new List<Hit>();
        readonly Dictionary<int, decimal> lengths = new Dictionary<int, decimal>(), extendedBpm = new Dictionary<int, decimal>();
        readonly Dictionary<int, string> samples = new Dictionary<int, string>();
        readonly Dictionary<string, DtxAudio.Sample> loadedAudio = new Dictionary<string, DtxAudio.Sample>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, decimal> volume = new Dictionary<int, decimal>();
        readonly Dictionary<int, int> pan = new Dictionary<int, int>();
        readonly HashSet<int> skipped = new HashSet<int>();
        readonly List<string> audioFailures = new List<string>();
        Tempo[] tempos;
        decimal bpm = 120, baseBpm, endBeat;
        Event[] timing;
        bool approximateMeter;
        string sampleDirectory;
        public string Title { get; private set; }
        internal bool HasTitle { get; private set; }
        public string Artist { get; private set; }
        public string Cover { get; private set; }
        public string Preview { get; private set; }
        internal string CoverReference { get; private set; }
        internal string PreviewReference { get; private set; }
        internal string VideoReference { get; private set; }
        internal string Member { get { return path; } }
        internal IEnumerable<ProjectDiagnostic> Diagnostics()
        {
            foreach (var chip in chips.Where(c => skipped.Contains(c.Id)))
            {
                var hit = hits.FirstOrDefault(h => h.Source == chip);
                if (hit == null && chip.Channel != 1) continue;
                string reference;
                yield return new ProjectDiagnostic { Source = path, Level = SuggestedDifficulty, Measure = chip.Measure,
                    Channel = chip.Channel, Id = chip.Id, Reference = ToChipId(chip.Id), Tick = Tick(chip.Beat),
                    File = samples.TryGetValue(chip.Id, out reference) ? reference : null,
                    Part = hit == null ? -1 : hit.Part, Lane = hit == null ? -1 : hit.Lane,
                    Automatic = hit != null && hit.Auto, Volume = 127, BankVolume = BankVolume(chip.Id),
                    LinearGain = (double)Percent(chip.Id) / 100.0, Pan = Pan(chip.Id) };
            }
        }
        public readonly int[] Rating = new int[3];
        public int[] Parts { get; private set; }
        public int SuggestedDifficulty { get; private set; }
        public int SkippedSounds { get { return skipped.Count; } }
        public bool ApproximateMeter { get { return approximateMeter; } }
        public string[] AudioFailures { get { return audioFailures.ToArray(); } }

        DtxImport(string path, DtxZip archive = null)
        {
            this.path = path;
            this.archive = archive;
            Title = Path.GetFileNameWithoutExtension(path);
            var difficulty = DifficultyTag.Match(Title);
            SuggestedDifficulty = difficulty.Success ? Array.IndexOf(SequenceBlock.DifficultyNames, difficulty.Groups[1].Value.ToUpperInvariant()) : 3;
        }

        public static DtxImport Read(string path, int padStart = 0, int padEnd = 0)
        {
            path = Path.GetFullPath(path);
            var import = new DtxImport(path);
            import.Parse(ReadText(path), padStart, padEnd);
            return import;
        }

        internal static DtxImport ReadArchive(DtxZip source, DtxZip.Chart chart, string text)
        {
            var import = new DtxImport(chart.Member, source);
            if (chart.Difficulty.HasValue) import.SuggestedDifficulty = chart.Difficulty.Value;
            import.Parse(text, 0, 0);
            return import;
        }

        static string ReadText(string path)
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("DTX 文本过大。");
            return DecodeText(File.ReadAllBytes(path));
        }

        internal static string DecodeText(byte[] bytes)
        {
            string text;
            if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe) text = Encoding.Unicode.GetString(bytes);
            else if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff) text = Encoding.BigEndianUnicode.GetString(bytes);
            else
                try { text = new UTF8Encoding(false, true).GetString(bytes); }
                catch (DecoderFallbackException) { text = Encoding.GetEncoding(932).GetString(bytes); }
            return text.TrimStart('\ufeff');
        }

        internal void Clean(string output)
        {
            output = Path.GetFullPath(output);
            if (String.Equals(path, output, StringComparison.OrdinalIgnoreCase)) throw new IOException("请选择新的 DTX 输出文件。");
            string assetName = Path.GetFileNameWithoutExtension(output) + "-wav";
            string folder = Path.Combine(Path.GetDirectoryName(output), assetName);
            if (Directory.Exists(folder) || File.Exists(output)) throw new IOException("清理输出已存在。");
            var used = new HashSet<int>(hits.Select(h => h.Id).Concat(chips.Where(c => c.Channel == 1).Select(c => c.Id)));
            var row = new List<string> { "#PATH_WAV " + assetName };
            using (var reader = new StringReader(ReadText(path)))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var match = Directive.Match(line);
                    if (!match.Success) { row.Add(line); continue; }
                    string tag = match.Groups[1].Value.ToUpperInvariant();
                    if (tag == "PATH_WAV" || (tag.Length == 5 && tag.StartsWith("WAV", StringComparison.Ordinal))) continue;
                    row.Add(line.TrimEnd());
                }
            }
            var resolved = used.OrderBy(i => i).Select(id => ReadSample(id, null)).Where(s => s != null).ToArray();
            if (skipped.Count > 0) throw new InvalidDataException(String.Join(Environment.NewLine, AudioFailures));
            Directory.CreateDirectory(folder);
            foreach (var s in resolved)
            {
                string id = ToChipId(s.Id);
                s.Pcm.WriteWave(Path.Combine(folder, id + ".wav"));
                row.Add("#WAV" + id + " " + id + ".wav");
            }
            Editor.WriteFileAtomically(output, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(String.Join(Environment.NewLine, row))).ToArray());
        }

        void Parse(string text, int padStart, int padEnd)
        {
            if (padStart < 0 || padEnd < 0 || padStart > 999 || padEnd > 999) throw new InvalidDataException("DTX 补空小节必须为 0–999。");
            int line = 0, lastMeasure = 0;
            using (var source = new StringReader(text))
            {
                string row;
                while ((row = source.ReadLine()) != null)
                {
                    line++;
                    int comment = row.IndexOf(';');
                    if (comment >= 0) row = row.Substring(0, comment);
                    var field = Directive.Match(row);
                    if (!field.Success) continue;
                    string tag = field.Groups[1].Value.ToUpperInvariant(), value = field.Groups[2].Value.Trim().Trim('"');
                    if (MeasureTag.IsMatch(tag))
                    {
                        int measure = Int32.Parse(tag.Substring(0, 3), CultureInfo.InvariantCulture) + padStart;
                        int channel = Int32.Parse(tag.Substring(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        if (!Supported(channel)) continue;
                        lastMeasure = Math.Max(lastMeasure, measure);
                        if (channel == 2) lengths[measure] = Number(value, 0.001m, 16, line);
                        else ParseChips(value, measure, channel, line);
                    }
                    else if (tag == "TITLE" && value.Length != 0) { Title = value; HasTitle = true; }
                    else if (tag == "ARTIST") Artist = value;
                    else if (tag == "PREIMAGE") { CoverReference = value; Cover = ResolveMedia(value); }
                    else if (tag == "PREVIEW") { PreviewReference = value; Preview = ResolveMedia(value); }
                    else if ((tag == "AVI01" || tag == "VIDEO") && VideoReference == null) VideoReference = value;
                    else if (tag == "DLEVEL" || tag == "GLEVEL" || tag == "BLEVEL")
                    {
                        decimal rating = Number(value, 0, 999, line);
                        Rating[tag == "DLEVEL" ? 0 : tag == "GLEVEL" ? 1 : 2] = (int)Math.Round(rating < 10 && value.Contains(".") ? rating * 100 : rating <= 99 ? rating * 10 : rating);
                    }
                    else if (tag == "BPM") bpm = Number(value, 0.1m, 10000, line);
                    else if (tag == "BASEBPM") baseBpm = Number(value, -10000, 10000, line);
                    else if (tag == "PATH_WAV") sampleDirectory = value;
                    else if (tag == "RANDOM" || tag == "IF" || tag == "ELSE" || tag == "ENDIF" || tag == "SETRANDOM" || tag == "ELSEIF")
                        throw new InvalidDataException("DTX 第 " + line + " 行包含随机分支。请先选择一个固定谱面分支。");
                    else ReadSampleDirective(tag, value, line);
                }
            }

            // Nonzero objects from later duplicate rows replace objects at the same subdivision.
            var combined = chips.GroupBy(c => new { c.Measure, c.Channel, c.Fraction }).Select(g => g.Last()).ToArray();
            chips.Clear();
            chips.AddRange(combined);
            if ((lastMeasure += padEnd) > 999) throw new InvalidDataException("补空后 DTX 小节超出 1000 小节。");
            var starts = new decimal[lastMeasure + 2];
            var scales = new decimal[lastMeasure + 1];
            decimal scale = 1;
            for (int measure = 0; measure <= lastMeasure; measure++)
            {
                decimal chosen;
                if (lengths.TryGetValue(measure, out chosen)) scale = chosen;
                starts[measure + 1] = starts[measure] + 4 * scale;
                scales[measure] = scale;
            }
            endBeat = starts.Last();
            foreach (var chip in chips) chip.Beat = starts[chip.Measure] + (starts[chip.Measure + 1] - starts[chip.Measure]) * chip.Fraction;
            BuildTempo();
            timing = BuildTiming(starts, scales);
            BuildHits();
        }

        string ResolveMedia(string name)
        {
            return archive != null ? archive.Media(path, name) : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), name));
        }

        void ReadSampleDirective(string tag, string value, int line)
        {
            if (tag.Length < 2) return;
            int id;
            if (!TryBase36(tag.Substring(tag.Length - 2), out id)) return;
            switch (tag.Substring(0, tag.Length - 2))
            {
                case "BPM": extendedBpm[id] = Number(value, 0.1m, 10000, line); break;
                case "WAV": if (value.Length != 0) samples[id] = value; break;
                case "VOLUME": case "WAVVOL": volume[id] = Number(value, 0, 100, line); break;
                case "PAN": case "WAVPAN": pan[id] = (int)Math.Round((Number(value, -100, 100, line) + 100) * 127 / 200); break;
            }
        }

        void ParseChips(string value, int measure, int channel, int line)
        {
            value = String.Concat(value.Where(c => !Char.IsWhiteSpace(c))).ToUpperInvariant();
            if (value.Length == 0 || value.Length % 2 != 0) throw BadLine(line);
            int count = value.Length / 2;
            for (int i = 0; i < count; i++)
            {
                string pair = value.Substring(i * 2, 2);
                if (pair == "00") continue;
                int id;
                bool valid = channel == 3 ? Int32.TryParse(pair, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id) : TryBase36(pair, out id);
                if (!valid) throw BadLine(line);
                if (chips.Count == 250000) throw new InvalidDataException("DTX 事件过多。");
                chips.Add(new Chip { Measure = measure, Channel = channel, Fraction = (decimal)i / count, Id = id });
            }
        }

        static decimal Number(string s, decimal min, decimal max, int line)
        {
            decimal value;
            if (!Decimal.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || value < min || value > max)
                throw BadLine(line);
            return value;
        }

        static InvalidDataException BadLine(int line) { return new InvalidDataException("无法解析 DTX 第 " + line + " 行。"); }

        static bool TryBase36(string token, out int id)
        {
            id = 0;
            foreach (char digit in token)
            {
                int value = digit >= '0' && digit <= '9' ? digit - '0' : digit >= 'A' && digit <= 'Z' ? digit - 'A' + 10 : -1;
                if (value < 0) return false;
                id = id * 36 + value;
            }
            return token.Length == 2;
        }

        internal static bool AutoChannel(int c)
        { return c == 0x19 || (c >= 0x61 && c <= 0x69) || (c >= 0x70 && c <= 0x79) || (c >= 0x80 && c <= 0x89) || (c >= 0x90 && c <= 0x92); }

        static bool Supported(int c)
        {
            return c == 1 || c == 2 || c == 3 || c == 8 || c == 0xc2 || AutoChannel(c) || DrumLanes.ContainsKey(c) ||
                Array.IndexOf(GuitarChannels, c) >= 0 || Array.IndexOf(BassChannels, c) >= 0 ||
                c == 0x28 || c == 0xa8 || (c >= 0x2a && c <= 0x2d);
        }

        void BuildTempo()
        {
            var changes = new SortedDictionary<decimal, decimal> { { 0, bpm + baseBpm } };
            foreach (var chip in chips.Where(c => c.Channel == 3 || c.Channel == 8).OrderBy(c => c.Channel))
            {
                decimal value = chip.Id;
                if (chip.Channel == 8 && !extendedBpm.TryGetValue(chip.Id, out value))
                    throw new InvalidDataException("DTX 引用了未定义的扩展 BPM。小节 " + chip.Measure.ToString("000"));
                changes[chip.Beat] = value + baseBpm;
            }
            var points = new List<Tempo>();
            foreach (var change in changes)
            {
                if (change.Value < 0.1m || change.Value > 10000) throw new InvalidDataException("DTX 实际 BPM 超出范围。");
                if (points.Count != 0 && points.Last().Bpm == change.Value) continue;
                decimal tick = points.Count == 0 ? 0 : ToTick(points.Last(), change.Key);
                points.Add(new Tempo { Beat = change.Key, Tick = tick, Bpm = change.Value });
            }
            tempos = points.ToArray();
        }

        static decimal ToTick(Tempo tempo, decimal beat) { return tempo.Tick + (beat - tempo.Beat) * 18000 / tempo.Bpm; }

        uint Tick(decimal beat)
        {
            int lo = 0, hi = tempos.Length;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) / 2;
                if (tempos[mid].Beat <= beat) lo = mid; else hi = mid;
            }
            return checked((uint)Math.Round(ToTick(tempos[lo], beat)));
        }

        static uint BeatPosition(decimal beat) { return (uint)Math.Round(beat * 480); }

        Event Marker(decimal beat, int type) { return Sequence.TimingEvent(true, Tick(beat), BeatPosition(beat), type); }

        Event[] BuildTiming(decimal[] starts, decimal[] scales)
        {
            var list = new List<Event> { Marker(0, 14) };
            foreach (var tempo in tempos)
            {
                var entry = Marker(tempo.Beat, 1);
                Sequence.Write(entry.Bytes, 52, (uint)Math.Round(60000000 / tempo.Bpm));
                list.Add(entry);
            }
            list.Add(Marker(0, 3));
            decimal previous = 0;
            int denominator = 4;
            for (int i = 0; i < scales.Length; i++)
            {
                if (scales[i] != previous)
                {
                    denominator = 4;
                    while (denominator < 64 && Math.Abs(scales[i] * denominator - Math.Round(scales[i] * denominator)) > 0.00001m)
                        denominator *= 2;
                    int numerator = (int)Math.Round(scales[i] * denominator);
                    while (numerator > 255 && denominator > 4) { denominator /= 2; numerator = (int)Math.Round(scales[i] * denominator); }
                    numerator = Math.Max(1, numerator);
                    if (Math.Abs(scales[i] - (decimal)numerator / denominator) > 0.00001m) approximateMeter = true;
                    var meter = Marker(starts[i], 2);
                    meter.Bytes[52] = (byte)numerator;
                    for (int d = denominator; d > 1; d /= 2) meter.Bytes[53]++;
                    list.Add(meter);
                    previous = scales[i];
                }
                list.Add(Marker(starts[i], 5));
                decimal beatStep = denominator >= 16 ? 8m / denominator : 4m / denominator;
                for (decimal beat = starts[i] + beatStep; beat < starts[i + 1]; beat += beatStep) list.Add(Marker(beat, 6));
            }
            foreach (var chip in chips.Where(c => c.Channel == 0xc2 && (c.Id == 1 || c.Id == 2)))
                list.Add(Marker(chip.Beat, chip.Id == 1 ? 3 : 4));
            list.Add(Marker(endBeat, 5));
            list.Add(Marker(endBeat, 4));
            list.Add(Marker(endBeat, 15));
            return list.OrderBy(e => e.Tick).ThenBy(e => Bin.UInt(e.Bytes, 16)).ToArray();
        }

        void BuildHits()
        {
            foreach (var chip in chips.OrderBy(c => c.Beat).ThenBy(c => c.Channel))
            {
                int lane, part = 0;
                if (DrumLanes.TryGetValue(chip.Channel, out lane)) { }
                else if ((lane = Array.IndexOf(GuitarChannels, chip.Channel)) >= 0) part = 1;
                else if ((lane = Array.IndexOf(BassChannels, chip.Channel)) >= 0) part = 2;
                else if (!AutoChannel(chip.Channel)) continue;
                bool auto = AutoChannel(chip.Channel);
                hits.Add(new Hit { Source = chip, Beat = chip.Beat, Part = part, Lane = auto ? 255 : lane, Id = chip.Id, Auto = auto });
            }
            Parts = hits.Where(h => !h.Auto).Select(h => h.Part).Distinct().OrderBy(p => p).ToArray();
            if (Parts.Length == 0 && hits.Count != 0) Parts = new[] { 0 };
            if (Parts.Length == 0) throw new InvalidDataException("DTX 中没有可导入的鼓、吉他或贝斯音符。");
            foreach (var hit in hits.Where(h => h.Auto)) hit.Part = Parts[0];
            for (int part = 1; part <= 2; part++)
            {
                int instrument = part;
                var notes = hits.Where(h => !h.Auto && h.Part == instrument).ToArray();
                var wails = new HashSet<decimal>(chips.Where(c => c.Channel == (instrument == 1 ? 0x28 : 0xa8)).Select(c => c.Beat));
                foreach (var hit in notes) hit.Wail = wails.Contains(hit.Beat);
                int current = -1;
                int marker = instrument == 1 ? 0x2a : 0x2b;
                foreach (var chip in chips.Where(c => c.Channel == marker || c.Channel == marker + 2).OrderBy(c => c.Beat))
                {
                    while (current + 1 < notes.Length && notes[current + 1].Beat <= chip.Beat) current++;
                    if (current >= 0 && notes[current].Beat < chip.Beat) notes[current].HoldEnd = chip.Beat;
                }
            }
        }

        decimal Percent(int id) { decimal value; return volume.TryGetValue(id, out value) ? value : 100; }
        int BankVolume(int id) { return CustomNativeVolume.FromPercent(Percent(id)); }
        int Pan(int id) { int value; return pan.TryGetValue(id, out value) ? value : 64; }

        DtxAudio.Sample ReadSample(int id, string audioFolder)
        {
            string name;
            string reason = "缺失音频引用";
            string file = null;
            if (samples.TryGetValue(id, out name))
            {
                try
                {
                    file = archive != null ? archive.Audio(path, name, sampleDirectory) : FindLooseAudio(name, audioFolder);
                    if (file != null)
                    {
                        DtxAudio.Sample cached;
                        if (!loadedAudio.TryGetValue(file, out cached))
                        {
                            cached = new DtxAudio.Sample { Name = Path.GetFileNameWithoutExtension(name), Pcm = DtxAudioDecoder.Read(file) };
                            loadedAudio.Add(file, cached);
                        }
                        return new DtxAudio.Sample { Id = id, Name = cached.Name, Pcm = cached.Pcm, Pan = Pan(id), Volume = BankVolume(id) };
                    }
                    reason = "找不到文件 " + name;
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is InvalidDataException || error is ArgumentException || error is UnauthorizedAccessException ||
                        error is InvalidOperationException || error is NotSupportedException || error is System.ComponentModel.Win32Exception || error is OverflowException)) throw;
                    reason = (file == null || archive != null ? name : Path.GetFileName(file)) + "（" + error.Message + "）";
                }
            }
            skipped.Add(id);
            audioFailures.Add(ToChipId(id) + " · " + reason);
            return null;
        }

        string FindLooseAudio(string name, string audioFolder)
        {
            string root = Path.GetDirectoryName(path);
            string declared = String.IsNullOrWhiteSpace(sampleDirectory) ? root : Path.Combine(root, sampleDirectory);
            var paths = new[] { audioFolder, declared, root }.Where(folder => !String.IsNullOrEmpty(folder))
                .Select(folder => Path.GetFullPath(Path.Combine(folder, name))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string file = paths.FirstOrDefault(File.Exists);
            return file != null || !Path.GetExtension(name).Equals(".xa", StringComparison.OrdinalIgnoreCase) ? file :
                paths.Select(candidate => Path.ChangeExtension(candidate, ".wav")).FirstOrDefault(File.Exists);
        }

        static string ToChipId(int id) { const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"; return "" + digits[id / 36] + digits[id % 36]; }

        public Document[] Convert(uint musicId, int level, string audioFolder = null)
        {
            skipped.Clear();
            audioFailures.Clear();
            loadedAudio.Clear();
            var backingChips = chips.Where(c => c.Channel == 1).ToArray();
            var audio = new Dictionary<int, DtxAudio.Sample>();
            var distinctPcm = new HashSet<Pcm>();
            long pcmBytes = 0;
            foreach (int id in hits.Select(h => h.Id).Concat(backingChips.Select(c => c.Id)).Distinct())
            {
                var sample = ReadSample(id, audioFolder);
                if (sample == null) continue;
                if (distinctPcm.Add(sample.Pcm)) pcmBytes += 2L * sample.Pcm.Samples.Length;
                if (pcmBytes > 192 * 1024 * 1024) throw new InvalidDataException("DTX 引用的 WAV 总数据量过大。");
                audio.Add(id, sample);
            }
            var backing = DtxAudio.Backing(backingChips.Where(c => audio.ContainsKey(c.Id)).Select(c => new DtxAudio.Cue {
                Tick = Tick(c.Beat), Sample = audio[c.Id], Gain = 127, LinearGain = (double)Percent(c.Id) / 100.0
            }).ToArray());
            var documents = new List<Document>();
            foreach (var group in Parts.GroupBy(p => p != 0))
            {
                var seq = Sequence.FromTiming(musicId, group.Key, timing);
                var used = new HashSet<int>();
                foreach (int part in group)
                {
                    seq = seq.AddDifficulty(part, level, null, false);
                    var chart = seq.Blocks.Last();
                    var grid = new BeatGrid(seq, chart);
                    var events = new List<Event>();
                    foreach (var hit in hits.Where(h => h.Part == part))
                    {
                        uint tick = Tick(hit.Beat), hold = hit.HoldEnd.HasValue ? Tick(hit.HoldEnd.Value) - tick : 0;
                        DtxAudio.Sample sample;
                        uint length = part == 0 || !audio.TryGetValue(hit.Id, out sample) ? 0 : (uint)Math.Max(1, Math.Round(sample.Pcm.Frames * 300.0 / sample.Pcm.Rate));
                        var note = chart.Edit(null, tick, hit.Lane, hit.Auto, (uint)hit.Id, 127, length, hold,
                            hit.Wail ? WailDirection.Up : WailDirection.None, grid);
                        Sequence.Write(note.Bytes, 16, BeatPosition(hit.Beat));
                        events.Add(note);
                        used.Add(hit.Id);
                    }
                    chart.Events = chart.Original.Take(2).Concat(events).Concat(chart.Original.Skip(2)).ToArray();
                }
                string id = musicId.ToString("0000"), prefix = group.Key ? "g" : "d";
                var doc = new Document { Sequence = Sequence.Read(seq.Encode()), Name = prefix + id + ".sq3", ImportedBacking = backing,
                    ImportedDtx = true, DtxSource = this, Source = archive == null ? null : archive.PathName };
                var voices = used.Where(audio.ContainsKey).OrderBy(n => n).Select(n => audio[n]).ToArray();
                if (voices.Length != 0)
                    doc.SoundBanks[group.Key ? 1 : 0] = new SoundBank(DtxAudio.CreateBank(voices, group.Key), true, "spu" + id + prefix + ".va3");
                documents.Add(doc);
            }
            loadedAudio.Clear();
            return documents.ToArray();
        }
    }
}
