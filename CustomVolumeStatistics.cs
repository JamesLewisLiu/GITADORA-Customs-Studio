using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GfdmChartEditor
{
    // Statistics read event bytes and the VA3 directory only. They never decode audio,
    // replace an event, populate the document's bank cache, or save project state.
    static class CustomVolumeStatistics
    {
        internal const int AutoLane = -2;

        internal sealed class VolumeCount
        {
            public int Volume { get; internal set; }
            public int Count { get; internal set; }
        }

        internal sealed class Row
        {
            public int Part { get; internal set; }
            public int Lane { get; internal set; }
            public uint SoundId { get; internal set; }
            public int Volume { get; internal set; }
            public int Notes { get; internal set; }
            public int MutedNotes { get; internal set; }
            public int? BankVolume { get; internal set; }
            public int? BankEffectiveLevel { get; internal set; }
            public double? BankAmplitude { get; internal set; }
            public string ToneName { get; internal set; }
            public string BankIssue { get; internal set; }
            public VolumeCount[] ExportVolumes { get; internal set; }
            public int ExportAdjustedNotes { get; internal set; }
            public int ExportLimitedNotes { get; internal set; }
            public int InvalidNotes { get; internal set; }
        }

        sealed class Tone
        {
            internal int? Volume;
            internal int? EffectiveLevel;
            internal double? Amplitude;
            internal string Name, Issue;
        }

        sealed class BankInfo
        {
            internal SoundBank Bank;
            internal string Issue;
            readonly Dictionary<uint, Tone> tones = new Dictionary<uint, Tone>();

            internal Tone Find(uint id)
            {
                Tone tone;
                if (tones.TryGetValue(id, out tone)) return tone;
                tone = new Tone { Name = "", Issue = Issue ?? "" };
                if (Bank != null)
                {
                    var sample = Bank.Find(id);
                    if (sample == null) tone.Issue = "音色库中缺少该 ID";
                    else
                    {
                        int raw = Bank.RawVolume(sample);
                        tone.Volume = raw;
                        if (raw <= CustomNativeVolume.Maximum)
                        {
                            tone.EffectiveLevel = CustomNativeVolume.BankLevel(Bank.Bytes, raw);
                            tone.Amplitude = CustomNativeVolume.BankAmplitude(Bank.Bytes, raw);
                        }
                        tone.Name = sample.Name ?? "";
                        if (raw > 127) tone.Issue = "VA3 库内音量原值超过常规范围 0–127";
                    }
                }
                tones.Add(id, tone);
                return tone;
            }
        }

        sealed class ToneMetadata
        {
            internal readonly HashSet<int> BankVolumes = new HashSet<int>();
            internal readonly HashSet<int> BankLevels = new HashSet<int>();
            internal readonly HashSet<double> BankGains = new HashSet<double>();
            internal readonly HashSet<string> Names = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> Issues = new HashSet<string>(StringComparer.Ordinal);
            internal bool MissingBankVolume, MissingBankGain;

            internal void Add(Tone tone)
            {
                if (tone.Volume.HasValue) BankVolumes.Add(tone.Volume.Value);
                else MissingBankVolume = true;
                if (tone.EffectiveLevel.HasValue && tone.Amplitude.HasValue)
                { BankLevels.Add(tone.EffectiveLevel.Value); BankGains.Add(tone.Amplitude.Value); }
                else MissingBankGain = true;
                if (!String.IsNullOrEmpty(tone.Name)) Names.Add(tone.Name);
                if (!String.IsNullOrEmpty(tone.Issue)) Issues.Add(tone.Issue);
            }

            internal void Apply(Row row)
            {
                if (!MissingBankVolume && BankVolumes.Count == 1) row.BankVolume = BankVolumes.Single();
                if (!MissingBankGain && BankLevels.Count == 1 && BankGains.Count == 1)
                { row.BankEffectiveLevel = BankLevels.Single(); row.BankAmplitude = BankGains.Single(); }
                if (BankVolumes.Count > 1) Issues.Add("同一 ID 在不同谱面中关联了不同的库内音量");
                if (BankLevels.Count > 1) Issues.Add("同一 ID 关联了不同的原生基础音量");
                row.ToneName = String.Join(" / ", Names.OrderBy(name => name, StringComparer.Ordinal));
                row.BankIssue = String.Join("；", Issues.OrderBy(issue => issue, StringComparer.Ordinal));
            }
        }

        sealed class Accumulator
        {
            internal readonly Row Row;
            readonly ToneMetadata metadata;
            readonly Dictionary<byte, int> exportedVolumes = new Dictionary<byte, int>();

            internal Accumulator(int part, int lane, uint id, byte volume, ToneMetadata metadata)
            {
                Row = new Row { Part = part, Lane = lane, SoundId = id, Volume = volume };
                this.metadata = metadata;
            }

            internal void Add(byte exported, bool migrate, bool invalid)
            {
                Row.Notes++;
                if (Row.Volume == 0) Row.MutedNotes++;
                int count;
                exportedVolumes.TryGetValue(exported, out count);
                exportedVolumes[exported] = count + 1;
                if (migrate) Row.ExportAdjustedNotes++;
                if (migrate && Row.Volume > 127) Row.ExportLimitedNotes++;
                if (invalid) Row.InvalidNotes++;
            }

            internal Row Finish()
            {
                Row.ExportVolumes = exportedVolumes.OrderBy(pair => pair.Key)
                    .Select(pair => new VolumeCount { Volume = pair.Key, Count = pair.Value }).ToArray();
                metadata.Apply(Row);
                return Row;
            }
        }

        internal static Row[] Build(Document document, IEnumerable<SequenceBlock> blocks, CustomProject project = null)
        {
            if (document == null) throw new ArgumentNullException("document");
            if (blocks == null) throw new ArgumentNullException("blocks");
            if (project != null && !Object.ReferenceEquals(project.Document, document))
                throw new ArgumentException("项目与谱面文档不匹配。", "project");
            var dtxSlots = new HashSet<string>(project == null ? new string[0] : CustomDrumVolume.DtxSlots(project), StringComparer.Ordinal);
            var rows = new Dictionary<Tuple<int, int, uint, byte>, Accumulator>();
            var tones = new Dictionary<Tuple<int, int, uint>, ToneMetadata>();
            var banks = new Dictionary<SoundBank, BankInfo>();
            foreach (var block in blocks.Where(block => block != null && block.Editable).Distinct())
            {
                BankInfo bank = null;
                bool migrate = project != null && project.Settings.DtxVolumeEncoding == 0 && dtxSlots.Contains(CustomDrumVolume.Slot(block));
                foreach (var note in block.Events.Where(block.IsNote))
                {
                    if (bank == null) bank = ResolveBank(document, block, banks);
                    bool automatic = block.Auto(note);
                    int lane = automatic ? AutoLane : block.Lane(note);
                    uint id = block.Sound(note);
                    byte original = block.Volume(note);
                    var toneKey = Tuple.Create(block.Part, lane, id);
                    ToneMetadata metadata;
                    if (!tones.TryGetValue(toneKey, out metadata))
                    {
                        metadata = new ToneMetadata();
                        tones.Add(toneKey, metadata);
                    }
                    metadata.Add(bank.Find(id));
                    var key = Tuple.Create(block.Part, lane, id, original);
                    Accumulator row;
                    if (!rows.TryGetValue(key, out row))
                    {
                        row = new Accumulator(block.Part, lane, id, original, metadata);
                        rows.Add(key, row);
                    }
                    // Invalid native values remain visible; only explicitly legacy DTX slots are migrated.
                    byte exported = migrate ? CustomDrumVolume.NativeValue(project, block, original) : original;
                    row.Add(exported, migrate, block.Modern && !migrate && original > 127);
                }
            }
            return rows.Values.Select(row => row.Finish()).OrderBy(row => row.Part)
                .ThenBy(row => row.Lane == AutoLane ? Int32.MaxValue : row.Lane).ThenBy(row => row.SoundId).ThenBy(row => row.Volume).ToArray();
        }

        static BankInfo ResolveBank(Document document, SequenceBlock block, Dictionary<SoundBank, BankInfo> banks)
        {
            int family = block.Strings ? 1 : 0;
            SoundBank bank = document.SoundBanks[family];
            BankInfo result;
            if (bank != null)
            {
                if (!banks.TryGetValue(bank, out result))
                {
                    result = new BankInfo { Bank = bank };
                    banks.Add(bank, result);
                }
                return result;
            }
            try
            {
                var read = document.Bank == null ? null : document.Bank(block);
                var bytes = read == null ? null : read();
                return bytes == null ? new BankInfo { Issue = "未关联音色库" }
                    : new BankInfo { Bank = new SoundBank(bytes, block.Modern, "统计音色库") };
            }
            catch (InvalidDataException error) { return new BankInfo { Issue = "音色库读取失败：" + error.Message }; }
            catch (IOException error) { return new BankInfo { Issue = "音色库读取失败：" + error.Message }; }
            catch (UnauthorizedAccessException error) { return new BankInfo { Issue = "音色库读取失败：" + error.Message }; }
            catch (ArgumentException error) { return new BankInfo { Issue = "音色库读取失败：" + error.Message }; }
            catch (InvalidOperationException error) { return new BankInfo { Issue = "音色库读取失败：" + error.Message }; }
        }
    }
}
