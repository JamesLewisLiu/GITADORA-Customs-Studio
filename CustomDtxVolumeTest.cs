using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomDtxVolumeTest
    {
        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("DTX volume test output already exists: " + root);
            Directory.CreateDirectory(root);
            string wave = Path.Combine(root, "tone.wav");
            new Pcm(Enumerable.Repeat((short)8000, 4800).ToArray(), 48000, 1).WriteWave(wave);
            string source = Path.Combine(root, "all-parts.dtx");
            File.WriteAllText(source, "#TITLE Native volume\n#BPM 120\n" +
                "#WAV01 tone.wav\n#WAV02 tone.wav\n#WAV03 tone.wav\n#WAV04 tone.wav\n" +
                "#VOLUME01 0\n#VOLUME02 25\n#VOLUME03 50\n#VOLUME04 100\n" +
                "#00011:01020304\n#00021:01020304\n#000A1:01020304\n#00061:01020304\n", Encoding.UTF8);
            byte[] input = File.ReadAllBytes(wave);
            var import = DtxImport.Read(source);
            var documents = import.Convert(20091, 3);
            Check(documents.SelectMany(doc => doc.Sequence.Blocks.Where(block => block.Editable)).Select(block => block.Part)
                .SequenceEqual(new[] { 0, 1, 2 }), "DTX volume fixture did not import DM, guitar and bass");
            foreach (var doc in documents)
            {
                foreach (var chart in doc.Sequence.Blocks.Where(block => block.Editable))
                    Check(chart.Events.Where(chart.IsNote).All(note => chart.Volume(note) == 127), "New DTX notes did not use native unity, including AUTO");
                var bank = doc.SoundBanks[doc.Sequence.Blocks.First(block => block.Editable).Strings ? 1 : 0];
                Check(bank.Decoder.Samples.Count == 4 && Enumerable.Range(1, 4).Select(id => bank.RawVolume(bank.Find((uint)id)))
                    .SequenceEqual(new[] { 0, 64, 90, 127 }), "Per-WAV source gain was not written to VA3 with the inverse native curve");
                Check(bank.Bytes[81] == 1 && Enumerable.Range(1, 4).Select(id => bank.Find((uint)id))
                    .Select(sample => Convert.ToBase64String(bank.Bytes.Skip(sample.Offset).Take(sample.Size).ToArray())).Distinct().Count() == 1,
                    "Volume encoding changed source waveforms or selected the legacy VA3 gain mode");
            }
            Check(File.ReadAllBytes(wave).SequenceEqual(input), "DTX import modified a source audio file");
            Backing(root);
            MissingImport(root);
            Merge(root);
            Reverse(documents[0], root);
            Repair(wave, Path.Combine(root, "repair"));
            Classic(wave, root);
            Console.WriteLine("PASS DTX native VA3 gain with unity notes for DM/GF/B/AUTO, untouched PCM, exact linear backing, gain-aware bank merge/repair and SQ3 reverse volume; SQ2 export preserved");
        }

        static void Backing(string root)
        {
            string source = Path.Combine(root, "backing.dtx");
            File.WriteAllText(source, "#BPM 120\n#WAV01 tone.wav\n#VOLUME01 25.5\n#00001:01\n#00011:01\n", Encoding.UTF8);
            var document = DtxImport.Read(source).Convert(20092, 1).Single();
            Check(document.ImportedBacking != null && document.ImportedBacking.Samples[0] == 2040 &&
                document.ImportedBacking.Samples[1] == 2040, "DTX channel 01 did not preserve the exact 25.5% linear source gain");
            var sample = new DtxAudio.Sample { Pcm = new Pcm(new short[] { 8000 }, 48000, 1), Pan = 64 };
            var legacy = DtxAudio.Backing(new[] { new DtxAudio.Cue { Sample = sample, Gain = 64 } });
            Check(legacy.Samples[0] == (short)Math.Round(8000 * (64 / 127f)), "Legacy Backing.Cue.Gain callers changed semantics");
        }

        static void Merge(string root)
        {
            string[] paths = new[] { Path.Combine(root, "bsc.dtx"), Path.Combine(root, "adv.dtx") };
            for (int i = 0; i < paths.Length; i++)
                File.WriteAllText(paths[i], "#BPM 120\n#WAV01 tone.wav\n#VOLUME01 " + (i == 0 ? 25 : 50) + "\n#00011:01\n", Encoding.UTF8);
            var imports = paths.Select(path => DtxImport.Read(path)).ToArray();
            var docs = imports.SelectMany((dtx, index) => dtx.Convert(20093, index + 1)).ToArray();
            var merged = CustomPackage.CombineDtx(20093, root, imports, docs, null);
            var bank = merged.SoundBanks[0];
            Check(bank.Decoder.Samples.Count == 2 && bank.Decoder.Samples.Select(bank.RawVolume).OrderBy(value => value).SequenceEqual(new[] { 64, 90 }) &&
                merged.Sequence.Blocks.Where(chart => chart.Editable).SelectMany(chart => chart.Events.Where(chart.IsNote).Select(chart.Sound)).Distinct().Count() == 2,
                "Merging identical PCM with different source gains collapsed distinct VA3 entries");
        }

        static void MissingImport(string root)
        {
            string source = Path.Combine(root, "missing.dtx");
            File.WriteAllText(source, "#BPM 120\n#WAVZZ absent.wav\n#VOLUMEZZ 25\n#PANZZ 20\n#00011:ZZ\n", Encoding.UTF8);
            var import = DtxImport.Read(source);
            var document = import.Convert(20096, 1).Single();
            var missing = import.Diagnostics().Single();
            Check(missing.Volume == 127 && missing.BankVolume == 64 && missing.LinearGain == 0.25 && missing.Pan == 76,
                "Missing audio diagnostics did not preserve separate note unity, native bank gain, linear source gain and pan");
            var chart = document.Sequence.Blocks.Single(block => block.Editable);
            var note = chart.Events.Single(chart.IsNote);
            var quieter = new Event((byte[])note.Bytes.Clone());
            quieter.Bytes[45] = 64;
            chart.Events = chart.Replace(note, quieter);
            string reverse = Path.Combine(root, "missing-export.dtx");
            CustomCharts.WriteDtx(document, chart, reverse);
            Check(Regex.IsMatch(File.ReadAllText(reverse), @"#VOLUME[0-9A-Z]{2}\s+25(?:\r|\n|$)"),
                "Missing-bank SQ3->DTX export lost the note gain instead of assuming a unity bank");
        }

        static void Reverse(Document document, string root)
        {
            var chart = document.Sequence.Blocks.Single(block => block.Editable);
            string output = Path.Combine(root, "reverse.dtx");
            CustomCharts.WriteDtx(document, chart, output);
            var values = Regex.Matches(File.ReadAllText(output), @"#VOLUME[0-9A-Z]{2}\s+(\d+)").Cast<Match>()
                .Select(match => Int32.Parse(match.Groups[1].Value)).OrderBy(value => value).ToArray();
            Check(values.SequenceEqual(new[] { 0, 25, 50, 100 }), "SQ3->DTX export omitted the VA3 source gain or treated native indices as linear");
            var note = chart.Events.First(e => chart.IsNote(e) && !chart.Auto(e) && chart.Sound(e) == 3);
            var changed = new Event((byte[])note.Bytes.Clone());
            changed.Bytes[45] = 64;
            chart.Events = chart.Replace(note, changed);
            CustomCharts.WriteDtx(document, chart, Path.Combine(root, "reverse-note-layer.dtx"));
            Check(Regex.IsMatch(File.ReadAllText(Path.Combine(root, "reverse-note-layer.dtx")), @"#VOLUME[0-9A-Z]{2}\s+13(?:\r|\n|$)"),
                "SQ3->DTX did not combine note and VA3 native gain before recovering a linear percentage");
        }

        static void Repair(string wave, string root)
        {
            Directory.CreateDirectory(root);
            var drums = Sequence.New(true, 0, 20094, 120, 4, false).AddDifficulty(0, 2, null, false);
            var strings = Sequence.New(true, 1, 20094, 120, 4, false);
            var sequence = Sequence.Combine(20094, drums.Blocks.Single(block => block.Kind == 1), drums.Blocks.Concat(strings.Blocks).Where(block => block.Editable).ToArray());
            var basic = sequence.Blocks.Single(block => block.Editable && block.Part == 0 && block.Level == 1);
            var advanced = sequence.Blocks.Single(block => block.Editable && block.Part == 0 && block.Level == 2);
            var guitar = sequence.Blocks.Single(block => block.Editable && block.Part == 1);
            var diagnostics = new[] { Missing(sequence, basic, 150, false, 64, 32), Missing(sequence, advanced, 150, false, 90, 96),
                Missing(sequence, basic, 300, true, 64, 32), Missing(sequence, guitar, 150, false, 64, 32) };
            var doc = new Document { Sequence = sequence };
            var project = new CustomProject(root, new ProjectSettings { TargetId = 20094, Diagnostics = diagnostics }, doc, null, null, false);
            CustomProjectAudio.MaskUnresolved(doc, diagnostics);
            Check(basic.Events.Where(basic.IsNote).Where(basic.Auto).All(note => basic.Volume(note) == 0), "Missing AUTO was not masked before repair");
            CustomProjectAudio.Repair(project, "ZZ", wave);
            Check(doc.SoundBanks[0].Decoder.Samples.Count == 2 && doc.SoundBanks[1].Decoder.Samples.Count == 1,
                "Repair did not distinguish source gain/pan per instrument family");
            Check(basic.Events.Where(basic.IsNote).Select(basic.Sound).Distinct().Count() == 1 &&
                basic.Events.Where(basic.IsNote).All(note => basic.Volume(note) == 127) &&
                doc.SoundBanks[0].RawVolume(doc.SoundBanks[0].Find(basic.Sound(basic.Events.First(basic.IsNote)))) == 64 &&
                doc.SoundBanks[0].RawVolume(doc.SoundBanks[0].Find(advanced.Sound(advanced.Events.First(advanced.IsNote)))) == 90 &&
                diagnostics.All(item => item.Replacement != null), "Repair lost a source gain, shared identical mix incorrectly or applied note gain twice");
            var old = Missing(sequence, basic, 450, false, 127, 64);
            old.Reference = "OLD";
            old.BankVolume = null;
            old.Volume = 64;
            project.Settings.Diagnostics = new[] { old };
            CustomProjectAudio.MaskUnresolved(doc, project.Settings.Diagnostics);
            CustomProjectAudio.Repair(project, "OLD", wave);
            var restored = basic.Events.Single(note => basic.IsNote(note) && note.Tick == 450);
            Check(basic.Volume(restored) == 64 && doc.SoundBanks[0].RawVolume(doc.SoundBanks[0].Find(basic.Sound(restored))) == 127,
                "Repair reapplied a curve to a legacy diagnostic instead of preserving its migrated note gain");
        }

        static ProjectDiagnostic Missing(Sequence sequence, SequenceBlock chart, uint tick, bool automatic, int volume, int pan)
        {
            chart.Events = chart.Replace(null, chart.Edit(null, tick, automatic ? 255 : 1, automatic, 77, 127, 0, 0,
                WailDirection.None, new BeatGrid(sequence, chart)));
            return new ProjectDiagnostic { Reference = "ZZ", Source = chart.Label + ".dtx", Part = chart.Part, Level = chart.Level,
                Tick = tick, Lane = automatic ? 255 : 1, Automatic = automatic, Id = 77, Volume = 127, BankVolume = volume, Pan = pan };
        }

        static void Classic(string wave, string root)
        {
            var sequence = Sequence.New(false, 1, 94, 120, 2, false);
            var chart = sequence.Blocks.Single(block => block.Editable);
            chart.Events = chart.Replace(null, chart.Edit(null, 150, 1, false, 9, 64, 30, 0,
                WailDirection.None, new BeatGrid(sequence, chart)));
            var document = new Document { Sequence = sequence, Name = "classic.sq2" };
            document.SoundBanks[1] = new SoundBank(DtxAudio.CreateBank(new[] { new DtxAudio.Sample {
                Id = 9, Pan = 64, Volume = 90, Name = "classic", Pcm = DtxAudioDecoder.Read(wave) } }, true), false, "classic.va3");
            string path = Path.Combine(root, "classic-export.dtx");
            CustomCharts.WriteDtx(document, chart, path);
            Check(Regex.IsMatch(File.ReadAllText(path), @"#VOLUME[0-9A-Z]{2}\s+50(?:\r|\n|$)"), "Unrelated SQ2 reverse volume behavior changed");
        }

        static void Check(bool value, string message)
        { if (!value) throw new InvalidDataException(message); }
    }
}
