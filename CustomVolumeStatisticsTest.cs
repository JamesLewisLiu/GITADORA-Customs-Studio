using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomVolumeStatisticsTest
    {
        internal static void Run()
        {
            var drumSequence = Sequence.New(true, 0, 20072, 120, 4, false).AddDifficulty(0, 2, null, false);
            var stringSequence = Sequence.New(true, 1, 20072, 120, 4, false)
                .AddDifficulty(1, 2, null, false).AddDifficulty(2, 1, null, false);
            var sequence = Sequence.Combine(20072, drumSequence.Blocks.First(block => block.Kind == 1),
                drumSequence.Blocks.Concat(stringSequence.Blocks).Where(block => block.Editable).ToArray());
            var drums = Chart(sequence, 0, 1);
            var nativeDrums = Chart(sequence, 0, 2);
            foreach (byte volume in new byte[] { 0, 100, 100, 127, 128, 255 }) Add(sequence, drums, 0, 1, volume);
            Add(sequence, nativeDrums, 0, 1, 50);
            Add(sequence, nativeDrums, 0, 1, 100);
            Add(sequence, nativeDrums, 0, 1, 100);
            Add(sequence, drums, 2, 1, 100);
            Add(sequence, drums, 5, 1, 80);
            Add(sequence, drums, 6, 1, 150);
            Add(sequence, drums, 8, 1, 127);
            Add(sequence, drums, 1, 1, 127);
            Add(sequence, drums, 255, 1, 100, true);
            Add(sequence, drums, 0, 200, 64);
            Add(sequence, Chart(sequence, 1, 1), 3, 1, 127);
            Add(sequence, Chart(sequence, 1, 2), 3, 1, 255);
            Add(sequence, Chart(sequence, 2, 1), 3, 1, 99);
            var document = new Document { Sequence = sequence, Name = "statistics.sq3", ImportedDtx = true };
            document.SoundBanks[0] = Bank(64);
            document.SoundBanks[1] = Bank(93);
            document.MarkSaved();
            var settings = new ProjectSettings { DtxSlots = new[] { "0:1", "1:1", "2:1" }, DtxVolumeEncoding = 0, EditMode = true };
            var project = new CustomProject(Path.GetTempPath(), settings, document, null, null, false);
            byte[] sequenceBytes = sequence.Encode();
            string[] bankHashes = document.SoundBanks.Select(bank => Sha(bank.Bytes)).ToArray();
            bool[] bankDirty = document.SoundBanks.Select(bank => bank.Dirty).ToArray();
            Event[][] eventArrays = sequence.Blocks.Select(block => block.Events).ToArray();
            var rows = CustomVolumeStatistics.Build(document, sequence.Blocks, project);
            var hh = Rows(rows, 0, 0, 1);
            Check(Frequencies(hh) == "0:1,50:1,100:4,127:1,128:1,255:1" && hh.Sum(row => row.MutedNotes) == 1 &&
                hh.All(row => row.BankVolume == 64 && row.BankEffectiveLevel == 64 &&
                    Math.Abs(row.BankAmplitude.Value - 4096.0 / 16129) < 0.000001 && row.ToneName == "test tone" && row.BankIssue == ""),
                "Exact per-volume counts, merged difficulties or VA3 directory metadata are incorrect");
            Check(ExportFrequencies(hh) == "0:1,50:1,100:2,113:2,127:3" &&
                hh.Sum(row => row.ExportAdjustedNotes) == 6 && hh.Sum(row => row.ExportLimitedNotes) == 2 && hh.Sum(row => row.InvalidNotes) == 0 &&
                ExportFrequencies(new[] { Row(rows, 0, 0, 1, 100) }) == "100:2,113:2",
                "Frequency rows lost mixed legacy/native provenance, split one source volume, or failed to merge clamped Hook values");
            Check(ExportFrequencies(Rows(rows, 0, 2, 1)) == "113:1" && ExportFrequencies(Rows(rows, 0, 8, 1)) == "127:1" &&
                ExportFrequencies(Rows(rows, 0, 5, 1)) == "101:1" && ExportFrequencies(Rows(rows, 0, 6, 1)) == "127:1" &&
                Row(rows, 0, 6, 1, 150).ExportLimitedNotes == 1 && ExportFrequencies(Rows(rows, 0, 1, 1)) == "127:1",
                "Square-root migration was not uniform across drum lanes, or zero/native cap handling failed");
            Check(ExportFrequencies(Rows(rows, 0, CustomVolumeStatistics.AutoLane, 1)) == "113:1" &&
                Row(rows, 0, CustomVolumeStatistics.AutoLane, 1, 100).ExportAdjustedNotes == 1 &&
                Frequencies(Rows(rows, 1, 3, 1)) == "127:1,255:1" && ExportFrequencies(Rows(rows, 1, 3, 1)) == "127:1,255:1" &&
                Rows(rows, 1, 3, 1).All(row => row.BankVolume == 93) && Row(rows, 1, 3, 1, 255).InvalidNotes == 1 &&
                Row(rows, 2, 3, 1, 99).Notes == 1 && ExportFrequencies(Rows(rows, 2, 3, 1)) == "112:1" && Row(rows, 2, 3, 1, 99).ExportAdjustedNotes == 1,
                "AUTO/Guitar/Bass legacy provenance, invalid native values or bank identity is incorrect");
            Check(!Row(rows, 0, 0, 200, 64).BankVolume.HasValue && Row(rows, 0, 0, 200, 64).BankIssue.Length > 0 &&
                Row(rows, 0, 0, 200, 64).Notes == 1 && ExportFrequencies(Rows(rows, 0, 0, 200)) == "90:1",
                "Missing sound IDs were omitted or given a fabricated bank gain");
            Check(rows.Length == 16 && rows.Sum(row => row.Notes) == 19 && rows.All(row => row.ExportVolumes.Sum(value => value.Count) == row.Notes),
                "Statistics lost frequency totals, counted non-note events or mixed sound IDs");
            Check(rows.All(row => row.ExportVolumes.Select(value => value.Volume).SequenceEqual(row.ExportVolumes.Select(value => value.Volume).Distinct().OrderBy(value => value))) &&
                rows.GroupBy(row => new { row.Part, row.Lane, row.SoundId }).All(group => group.Select(row => row.Volume).SequenceEqual(group.Select(row => row.Volume).OrderBy(value => value))),
                "Source or Hook frequency values were not unique and sorted");
            Check(CustomVolumeStatistics.Build(document, new[] { drums, drums }, project).Sum(row => row.Notes) == 13,
                "The same selected chart was counted twice");
            Check(CustomVolumeStatistics.Build(document, sequence.Blocks.Where(block => !block.Editable), project).Length == 0,
                "Timing-only charts were counted as playable notes");
            var independent = CustomVolumeStatistics.Build(document, sequence.Blocks);
            Check(independent.All(UnchangedExport),
                "Independent documents were assigned project-only DTX export settings");
            Check(independent.Sum(row => row.InvalidNotes) == 4 && Rows(independent, 0, 0, 1).Sum(row => row.InvalidNotes) == 2 &&
                ExportFrequencies(new[] { Row(independent, 0, 0, 1, 255) }) == "255:1", "Invalid native byte values were silently clamped or not diagnosed");
            settings.DtxVolumeEncoding = CustomNativeVolume.CurrentEncoding;
            var current = CustomVolumeStatistics.Build(document, sequence.Blocks, project);
            Check(current.All(UnchangedExport) &&
                current.Sum(row => row.InvalidNotes) == 4, "New native DTX encoding was converted again or its illegal values were hidden");
            settings.DtxVolumeEncoding = 0;
            var legacySettings = new ProjectSettings { Charts = new[] { "source.dtx" }, DtxVolumeEncoding = 0 };
            var legacyProject = new CustomProject(Path.GetTempPath(), legacySettings, document, null, null, false);
            var legacyHh = Rows(CustomVolumeStatistics.Build(document, sequence.Blocks, legacyProject), 0, 0, 1);
            Check(legacyHh.Sum(row => row.ExportAdjustedNotes) == 9 && ExportFrequencies(legacyHh) == "0:1,80:1,113:4,127:3",
                "Legacy DTX project provenance was not resolved through the export policy");
            legacySettings.EditMode = true;
            Check(CustomVolumeStatistics.Build(document, sequence.Blocks, legacyProject).All(row => row.ExportAdjustedNotes == 0),
                "Unmarked native EDIT charts were scaled merely because an imported source file was present");
            var subset = CustomVolumeStatistics.Build(document, new[] { nativeDrums }, project);
            Check(subset.Length == 2 && Frequencies(subset) == "50:1,100:2" && subset.All(UnchangedExport),
                "Current-difficulty selection included unrelated charts");
            Check(sequenceBytes.SequenceEqual(document.Sequence.Encode()) && !document.Dirty &&
                sequence.Blocks.Select((block, index) => Object.ReferenceEquals(block.Events, eventArrays[index])).All(equal => equal) &&
                document.SoundBanks.Select(bank => Sha(bank.Bytes)).SequenceEqual(bankHashes) &&
                document.SoundBanks.Select(bank => bank.Dirty).SequenceEqual(bankDirty),
                "Statistics mutated source bytes, event arrays, sound bank content or dirty state");
            ReadOnlyBankFallback(sequence, drums, nativeDrums, document.SoundBanks[0]);
            Classic();
            Console.WriteLine("PASS volume frequencies: every raw value/count, repeated and cross-difficulty values, mixed legacy/native Hook counts, clamped collisions, AUTO/GF/Bass/SQ2, bank metadata and read-only source state");
        }

        static void ReadOnlyBankFallback(Sequence sequence, SequenceBlock drums, SequenceBlock nativeDrums, SoundBank bank)
        {
            int reads = 0;
            byte[] bytes = (byte[])bank.Bytes.Clone();
            string hash = Sha(bytes);
            var document = new Document { Sequence = sequence, Bank = block => () => { reads++; return bytes; } };
            var rows = CustomVolumeStatistics.Build(document, new[] { drums, nativeDrums });
            Check(reads == 2 && Rows(rows, 0, 0, 1).All(row => row.BankVolume == 64) && document.SoundBanks.All(item => item == null) && Sha(bytes) == hash,
                "Reading an existing bank decoded/cached/modified the source or repeatedly read one chart's bank");
            var otherBank = Bank(80);
            document.Bank = block => () => block.Level == 1 ? bytes : otherBank.Bytes;
            var mixed = Rows(CustomVolumeStatistics.Build(document, new[] { drums, nativeDrums }), 0, 0, 1);
            Check(mixed.All(row => !row.BankVolume.HasValue && row.BankIssue.Contains("不同")),
                "Different per-chart bank gains were silently merged after splitting frequency rows");
            document.Bank = block => () => new byte[84];
            var malformed = Rows(CustomVolumeStatistics.Build(document, new[] { drums }), 0, 0, 1);
            Check(malformed.All(row => !row.BankVolume.HasValue && row.BankIssue.Contains("读取失败")) && malformed.Sum(row => row.Notes) == 6,
                "A malformed bank prevented note statistics or fabricated sound metadata");
            document.Bank = null;
            var missing = Rows(CustomVolumeStatistics.Build(document, new[] { drums }), 0, 0, 1);
            Check(missing.All(row => !row.BankVolume.HasValue && row.BankIssue.Contains("未关联")), "Absent banks must remain unknown");
            byte[] legacy = (byte[])bytes.Clone();
            legacy[4] = 1; legacy[5] = legacy[6] = legacy[7] = 0;
            string legacyHash = Sha(legacy);
            document.Bank = block => () => legacy;
            var legacyVolume = Rows(CustomVolumeStatistics.Build(document, new[] { drums }), 0, 0, 1);
            Check(legacyVolume.All(row => row.BankVolume == 64 && row.BankEffectiveLevel == 88 &&
                Math.Abs(row.BankAmplitude.Value - 7744.0 / 16129) < 0.000001) && Sha(legacy) == legacyHash,
                "Legacy VA3 raw gain was shown as its native basis without applying the compatibility map");
            byte[] oversized = (byte[])bytes.Clone();
            oversized[GfdmAudio.Bin.Int(oversized, 20) + 24] = 255;
            string oversizedHash = Sha(oversized);
            document.Bank = block => () => oversized;
            var invalidVolume = Rows(CustomVolumeStatistics.Build(document, new[] { drums }), 0, 0, 1);
            Check(invalidVolume.All(row => row.BankVolume == 255 && !row.BankEffectiveLevel.HasValue && !row.BankAmplitude.HasValue &&
                row.BankIssue.Contains("超过")) && Sha(oversized) == oversizedHash,
                "Out-of-range VA3 raw gains must remain visible without rewriting the library");
        }

        static void Classic()
        {
            var sequence = Sequence.New(false, 0, 72, 120, 2, false);
            var chart = sequence.Blocks.Single(block => block.Editable);
            Add(sequence, chart, 2, 1, 255);
            var document = new Document { Sequence = sequence };
            var row = CustomVolumeStatistics.Build(document, new[] { chart }).Single();
            Check(row.Volume == 255 && row.Notes == 1 && ExportFrequencies(new[] { row }) == "255:1" && row.InvalidNotes == 0,
                "SQ2 byte-volume layout was interpreted as SQ3 or clamped to 127");
        }

        static SoundBank Bank(int volume)
        {
            var pcm = new Pcm(new short[128], 48000, 1);
            var bank = new SoundBank(DtxAudio.CreateBank(new[] { new DtxAudio.Sample { Id = 1, Name = "test tone", Pan = 64, Pcm = pcm } }, false), true, "test.va3");
            bank.SetMix(bank.Find(1), volume, 64);
            return bank;
        }

        static SequenceBlock Chart(Sequence sequence, int part, int level)
        { return sequence.Blocks.Single(block => block.Editable && block.Part == part && block.Level == level); }

        static void Add(Sequence sequence, SequenceBlock chart, int lane, uint sound, byte volume, bool automatic = false)
        {
            uint tick = 60u + (uint)chart.Events.Count(chart.IsNote) * 30;
            chart.Events = chart.Replace(null, chart.Edit(null, tick, lane, automatic, sound, volume, 0, 0,
                WailDirection.None, new BeatGrid(sequence, chart)));
        }

        static CustomVolumeStatistics.Row[] Rows(CustomVolumeStatistics.Row[] rows, int part, int lane, uint id)
        { return rows.Where(row => row.Part == part && row.Lane == lane && row.SoundId == id).ToArray(); }

        static CustomVolumeStatistics.Row Row(CustomVolumeStatistics.Row[] rows, int part, int lane, uint id, int volume)
        { return Rows(rows, part, lane, id).Single(row => row.Volume == volume); }

        static string Frequencies(CustomVolumeStatistics.Row[] rows)
        { return String.Join(",", rows.OrderBy(row => row.Volume).Select(row => row.Volume + ":" + row.Notes)); }

        static string ExportFrequencies(CustomVolumeStatistics.Row[] rows)
        {
            return String.Join(",", rows.SelectMany(row => row.ExportVolumes).GroupBy(value => value.Volume)
                .OrderBy(group => group.Key).Select(group => group.Key + ":" + group.Sum(value => value.Count)));
        }

        static bool UnchangedExport(CustomVolumeStatistics.Row row)
        {
            return row.ExportAdjustedNotes == 0 && row.ExportLimitedNotes == 0 && row.ExportVolumes.Length == 1 &&
                row.ExportVolumes[0].Volume == row.Volume && row.ExportVolumes[0].Count == row.Notes;
        }

        static string Sha(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)); }

        static void Check(bool condition, string detail)
        { if (!condition) throw new Exception(detail); }
    }
}
