using System;
using System.IO;
using System.Linq;
using System.Threading;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomDrumVolumeTest
    {
        static readonly byte[] Cover = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGBgAAAABQABpfZFQAAAAABJRU5ErkJggg==");

        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Native volume test output already exists: " + root);
            Directory.CreateDirectory(root);
            foreach (int percent in new[] { 0, 25, 50, 100 })
            {
                byte level = CustomNativeVolume.FromPercent(percent);
                Check(level == (byte)Math.Round(127 * Math.Sqrt(percent / 100.0), MidpointRounding.AwayFromZero) &&
                    Math.Abs(CustomNativeVolume.Amplitude(level) - percent / 100.0) < 0.008,
                    "DTX linear volume was not mapped through the native square curve: " + percent);
            }
            Check(CustomNativeVolume.Amplitude(0) == 0 && CustomNativeVolume.Amplitude(127) == 1 &&
                Math.Abs(CustomNativeVolume.Amplitude(64) - 4096.0 / 16129) < 0.0000001,
                "Native amplitude did not use the observed seven-bit square curve");
            var project = CustomProject.CreateBlank(Path.Combine(root, "project"), "Native volume test", "Studio", 20071, 0, 120, 4);
            Check(project.Settings.DtxVolumeEncoding == CustomNativeVolume.CurrentEncoding, "New blank projects did not use native volume encoding");
            var sequence = Fixture(20071);
            project.Document.Sequence = sequence;
            var pcm = new Pcm(Enumerable.Range(0, 1200).Select(index => (short)(600 * Math.Sin(index / 9.0))).ToArray(), 48000, 1);
            project.Document.SoundBanks[0] = Bank(pcm, false);
            project.Document.SoundBanks[1] = Bank(pcm, true);
            var v2 = (byte[])project.Document.SoundBanks[0].Bytes.Clone();
            Check(Math.Abs(CustomNativeVolume.BankAmplitude(v2, 64) - 4096.0 / 16129) < 0.0000001,
                "Current VA3 did not retain the raw seven-bit bank level");
            v2[81] = 0;
            Check(Math.Abs(CustomNativeVolume.BankAmplitude(v2, 64) - 4096.0 / 16129) < 0.0000001,
                "The legacy compatibility-metadata 3/2 multiplier was wrongly applied to current engine amplitude");
            foreach (byte version in new byte[] { 0, 1 })
            {
                var oldBank = (byte[])v2.Clone(); oldBank[7] = version;
                Check(Math.Abs(CustomNativeVolume.BankAmplitude(oldBank, 64) - 7744.0 / 16129) < 0.0000001 &&
                    Math.Abs(CustomNativeVolume.BankAmplitude(oldBank, 127) - 10000.0 / 16129) < 0.0000001,
                    "Legacy VA3 did not use the verified compatibility lookup before its square curve");
            }
            project.Settings.DtxSlots = new[] { "0:1", "1:1", "2:1" };
            project.Settings.DtxVolumeEncoding = 0;
            string cover = Path.Combine(root, "cover.png");
            File.WriteAllBytes(cover, Cover);
            project.Settings.Cover = CustomProject.CopyAsset(project.Root, cover, "cover");
            byte[] original = sequence.Encode();
            var files = Directory.GetFiles(project.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, CustomProject.ShaFile);
            CustomDrumVolume.Report report;
            var native = CustomDrumVolume.ForHook(project, sequence, out report);
            Check(report != null && report.converted_notes == 48 && report.changed_notes == 30 && report.limited_notes == 9,
                "Legacy conversion did not count all instruments, AUTO, silence or out-of-range levels");
            Compare(sequence, native, project.Settings.DtxSlots);
            Check(native.Blocks.Where(block => block.Editable).SelectMany(block => block.Events.Where(block.IsNote).Select(block.Volume)).All(level => level <= 127),
                "Native conversion produced values beyond the initialized game volume table");
            Check(sequence.Encode().SequenceEqual(original) && project.Settings.DtxVolumeEncoding == 0,
                "ForHook mutated the source sequence or encoding version");
            string first = CustomHookExport.Export(project, Path.Combine(root, "delivery-one"));
            string second = CustomHookExport.Export(project, Path.Combine(root, "delivery-two"));
            var firstSequence = GitadoraAudio.Ifs.Members(Path.Combine(first, "m20071_seq.ifs"));
            var secondSequence = GitadoraAudio.Ifs.Members(Path.Combine(second, "m20071_seq.ifs"));
            foreach (string name in new[] { "d20071.sq3", "g20071.sq3" })
            {
                byte[] bytes = firstSequence.Single(member => member.Name == name).Read();
                Check(bytes.SequenceEqual(secondSequence.Single(member => member.Name == name).Read()), "Repeated Hook export compounded the conversion");
                var exported = Sequence.Read(bytes);
                foreach (var chart in exported.Blocks.Where(block => block.Editable))
                    CompareChart(sequence.Blocks.Single(block => block.Editable && block.Part == chart.Part && block.Level == chart.Level), chart, project.Settings.DtxSlots);
            }
            var receipt = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(Path.Combine(first, "export-report.json"))));
            var policy = CustomPackage.Object(receipt["volume_policy"]);
            Check((string)policy["policy"] == "m32-squared-volume-v1" && (int)policy["maximum_level"] == 127 &&
                !receipt.ContainsKey("drum_volume_conversion") && !policy.ContainsKey("hihat_percent"),
                "Hook receipt retained the disproved lane percentages or omitted native policy identity");
            project.Settings.DtxVolumeEncoding = CustomNativeVolume.CurrentEncoding;
            Check(CustomDrumVolume.ForHook(project, native, out report).Encode().SequenceEqual(native.Encode()),
                "Native-encoded DTX was converted a second time");
            project.Settings.EditMode = true;
            project.Settings.DtxSlots = null;
            project.Settings.Charts = new[] { "unrelated-old-source.dtx" };
            project.Settings.DtxVolumeEncoding = 0;
            Check(CustomDrumVolume.ForHook(project, native, out report).Encode().SequenceEqual(native.Encode()),
                "Unmarked native EDIT charts were inferred to be DTX merely from a source filename");
            Reject<InvalidDataException>(() => CustomDrumVolume.ForHook(project, sequence, out report), "Native notes above 127 were accepted for Hook export");
            Reject<InvalidDataException>(() => CustomNativeVolume.Validate(sequence), "Native volume validation accepted 200");
            Check(sequence.Encode().SequenceEqual(original) && files.Count == Directory.GetFiles(project.Root, "*", SearchOption.AllDirectories).Length &&
                files.All(file => CustomProject.ShaFile(file.Key) == file.Value), "Hook export modified saved project files");
            Preview(pcm);
            Console.WriteLine("PASS native square curve, seven-bit bounds, all-instrument/AUTO legacy provenance, real repeated Hook exports, native EDIT isolation and unchanged inputs");
        }

        internal static Sequence Fixture(uint id)
        {
            var drums = Sequence.New(true, 0, id, 120, 4, false).AddDifficulty(0, 2, null, false);
            var strings = Sequence.New(true, 1, id, 120, 4, false).AddDifficulty(2, 1, null, false);
            var sequence = Sequence.Combine(id, drums.Blocks.First(block => block.Kind == 1),
                drums.Blocks.Concat(strings.Blocks).Where(block => block.Editable).ToArray());
            var basic = sequence.Blocks.Single(block => block.Editable && block.Part == 0 && block.Level == 1);
            uint tick = 60;
            foreach (int lane in Enumerable.Range(0, 9))
                foreach (byte volume in new byte[] { 0, 32, 64, 127, 200 }) Add(sequence, basic, tick += 30, lane, volume, false);
            Add(sequence, basic, tick + 30, 255, 111, true);
            Add(sequence, sequence.Blocks.Single(block => block.Editable && block.Part == 0 && block.Level == 2), 90, 0, 80, false);
            foreach (var block in sequence.Blocks.Where(block => block.Editable && block.Strings)) Add(sequence, block, 120, 3, block.Part == 1 ? (byte)64 : (byte)32, false);
            return sequence;
        }

        static void Add(Sequence sequence, SequenceBlock block, uint tick, int lane, byte volume, bool automatic)
        { block.Events = block.Replace(null, block.Edit(null, tick, lane, automatic, 1, volume, block.Strings ? 90u : 0,
            block.Strings ? 120u : 0, block.Strings ? WailDirection.Up : WailDirection.None, new BeatGrid(sequence, block))); }

        static SoundBank Bank(Pcm pcm, bool strings)
        { return new SoundBank(DtxAudio.CreateBank(new[] { new DtxAudio.Sample { Id = 1, Name = "native voice", Pan = 64, Pcm = pcm } }, strings), true, "test.va3"); }

        static void Preview(Pcm pcm)
        {
            var sequence = Sequence.New(true, 0, 71, 120, 1, false);
            var chart = sequence.Blocks.Single(block => block.Editable);
            var note = chart.Edit(null, 0, 0, false, 1, 127, 0, 0, WailDirection.None, new BeatGrid(sequence, chart));
            byte[] bank = Bank(pcm, false).Bytes;
            Func<byte, Pcm> render = volume => { var bytes = (byte[])note.Bytes.Clone(); bytes[45] = volume;
                return ChartPreview.RenderWithBacking(chart, new[] { new Event(bytes) }, null, bank, null, CancellationToken.None); };
            var full = render(127); var quarter = render(64);
            double gain = 4096.0 / 16129;
            Check(full.Samples.Any(value => value != 0) && full.Samples.Length == quarter.Samples.Length &&
                full.Samples.Zip(quarter.Samples, (a, b) => Math.Abs(b - a * gain)).All(delta => delta <= 2) &&
                render(0).Samples.All(value => value == 0), "Modern preview did not follow the native squared note gain or zero boundary");
        }

        static void Compare(Sequence source, Sequence actual, string[] slots)
        { foreach (var before in source.Blocks) CompareChart(before, actual.Blocks.Single(block => block.Kind == before.Kind && block.Part == before.Part && block.Level == before.Level), slots); }

        static void CompareChart(SequenceBlock before, SequenceBlock after, string[] slots)
        {
            Check(before.Events.Length == after.Events.Length, "Volume conversion changed event count");
            for (int index = 0; index < before.Events.Length; index++)
            {
                var note = before.Events[index];
                bool selected = before.Editable && slots.Contains(CustomDrumVolume.Slot(before)) && before.IsNote(note);
                byte expected = selected ? Native(before.Volume(note)) : before.Volume(note);
                for (int offset = 0; offset < note.Bytes.Length; offset++) Check(after.Events[index].Bytes[offset] ==
                    (offset == 45 && before.IsNote(note) ? expected : note.Bytes[offset]), "Unexpected native conversion: " + before.Label + "/" + index + "/" + offset);
            }
        }

        internal static byte Native(byte linear)
        { return (byte)Math.Round(127 * Math.Sqrt(Math.Min(1.0, linear / 127.0)), MidpointRounding.AwayFromZero); }
        static void Reject<T>(Action action, string detail) where T : Exception
        { try { action(); } catch (T) { return; } throw new InvalidDataException(detail); }
        static void Check(bool value, string detail) { if (!value) throw new InvalidDataException(detail); }
    }
}
