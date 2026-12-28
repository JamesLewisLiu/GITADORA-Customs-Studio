using System;
using System.IO;
using System.Linq;
using System.Text;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomToneClipTest
    {
        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Tone clip test output already exists: " + root);
            Directory.CreateDirectory(root);
            var samples = Enumerable.Range(0, 9600).Select(i => (short)((i % 79 - 39) * 250)).ToArray();
            var stereo = new Pcm(samples, 48000, 2);
            var clip = CustomToneClip.Slice(stereo, 102, 2304);
            Check(clip.Rate == 48000 && clip.Channels == 2 && clip.Frames == 2304 &&
                clip.Samples.SequenceEqual(samples.Skip(204).Take(4608)), "Stereo slicing lost frame/channel alignment");
            Check(CustomToneClip.Slice(stereo, 4799, 1).Samples.SequenceEqual(samples.Skip(9598)), "Last frame cannot be selected");
            Reject(() => CustomToneClip.Slice(stereo, -1, 50));
            Reject(() => CustomToneClip.Slice(stereo, 0, 0));
            Reject(() => CustomToneClip.Slice(stereo, 4799, 2));
            Reject(() => CustomToneClip.Slice(stereo, Int32.MaxValue, Int32.MaxValue));
            var mono = new Pcm(new short[] { 16129, -16129, 0, 127 }, 44100, 1);
            Check(CustomToneClip.Preview(mono, 64, true).Samples.SequenceEqual(new short[] { 4096, -4096, 0, 32 }) &&
                CustomToneClip.Preview(mono, 64, false).Samples[0] == 8128 && CustomToneClip.Preview(mono, 0, true).Samples.All(x => x == 0) &&
                mono.Samples[0] == 16129, "Preview gain or source isolation failed");
            var created = CustomToneClip.Add(null, null, true, false, 42, 88, "Clip", clip);
            var sample = created.Find(42);
            Check(created.Dirty && created.RawVolume(sample) == 88 && created.RawPan(sample) == 64 && sample.Name == "Clip" &&
                sample.Channels == 2 && sample.Rate == 48000 && created.Decoder.Decode(sample).Frames == clip.Frames &&
                created.Bytes.Skip(sample.Offset).Take(sample.Size).SequenceEqual(Adpcm.Encode(clip)), "New bank did not retain the selected audio and mix");
            foreach (int invalid in new[] { -1, 0, 42, 0xfff0, 0xfff1, 0xffff, 65536 })
                Reject(() => CustomToneClip.Add(created, null, true, false, invalid, 64, "Conflict", clip));
            Reject(() => CustomToneClip.Add(null, created, true, false, 42, 64, "System conflict", clip));
            Reject(() => CustomToneClip.Add(created, null, true, false, 3, -1, "Invalid gain", clip));
            Reject(() => CustomToneClip.Add(created, null, true, false, 3, 128, "Invalid gain", clip));
            Reject(() => CustomToneClip.Add(created, null, false, false, 3, 127, "Unsupported", new Pcm(samples, 192000, 2)));
            VerifyLegacy(root, mono);
            VerifyProject(root, created);
            Console.WriteLine("PASS tone selection, volume curve, ID conflicts, legacy aliases, project save/reopen, EDIT bank and packed Hook note associations");
        }

        static void VerifyLegacy(string root, Pcm clip)
        {
            var data = DtxAudio.CreateBank(new[] { new DtxAudio.Sample { Id = 1, Name = "Original", Volume = 64, Pan = 59, Pcm = clip } }, true);
            var bytes = new byte[data.Length + 12];
            Buffer.BlockCopy(data, 0, bytes, 0, 84);
            Buffer.BlockCopy(data, 84, bytes, 96, data.Length - 84);
            Sequence.Write(bytes, 20, 96);
            Sequence.Write(bytes, 24, 160);
            Encoding.ASCII.GetBytes("GDXG", 0, 4, bytes, 64);
            bytes[7] = 1;
            Sequence.WriteShort(bytes, 80, 1);
            Sequence.WriteShort(bytes, 82, 2);
            Sequence.WriteShort(bytes, 84, 1);
            var source = Path.Combine(root, "original.va3");
            File.WriteAllBytes(source, bytes);
            var old = new SoundBank(bytes, true, "original.va3", source);
            Check(CustomToneClip.NextId(old, null) == 3, "An unresolved GDXG alias was reused");
            var extended = CustomToneClip.Add(old, null, true, true, 3, 94, "Added", clip);
            Check(!old.Dirty && old.Bytes.SequenceEqual(File.ReadAllBytes(source)) && extended.Source == source &&
                extended.Find(0xfff0).Id == 1 && extended.Find(0xfff1) == null && extended.RawVolume(extended.Find(1)) == 88 &&
                extended.RawPan(extended.Find(1)) == 59 && extended.RawVolume(extended.Find(3)) == 94 &&
                extended.Decoder.Decode(extended.Find(1)).Samples.SequenceEqual(old.Decoder.Decode(old.Find(1)).Samples),
                "Legacy append changed the old bank, alias, pan or audio");
            var classic = CustomToneClip.Add(new SoundBank(bytes, false, "classic.va3"), null, false, true, 3, 80, "Tone", clip);
            Check(classic.Bytes[7] == 1 && classic.RawVolume(classic.Find(1)) == 64 && classic.Find(3).Rate == clip.Rate,
                "Classic append incorrectly normalized a legacy volume");
            var bad = (byte[])data.Clone();
            Sequence.Write(bad, 84 + 4, 0);
            Check(CustomToneClip.NextId(new SoundBank(bad, true, "invalid.va3"), null) == 2, "An invalid existing record's ID was reused");
            var partial = data.Take(86 + 64).ToArray();
            Sequence.Write(partial, 84 + 4, 16);
            var padded = CustomToneClip.Add(new SoundBank(partial, true, "short.va3"), null, true, true, 4, 79, "Tail", clip);
            Check(padded.Find(1).Size == 2 && padded.Find(4).Offset >= padded.Find(1).Offset + 16,
                "A truncated final sample grew into the new record");
        }

        static void VerifyProject(string root, SoundBank created)
        {
            const uint id = 20082;
            var project = CustomProject.CreateBlank(Path.Combine(root, "project"), "Tone fixture", "Studio", id, 0, 120, 2);
            var sequence = Sequence.New(true, 0, id, 120, 2, false);
            var chart = sequence.Blocks.Single(block => block.Editable);
            chart.Events = chart.Replace(null, chart.Edit(null, 150, 1, false, 42, 127, 0, 0, WailDirection.None, new BeatGrid(sequence, chart)));
            project.Document.Sequence = sequence;
            project.Document.SoundBanks[0] = created;
            string cover = Path.Combine(root, "cover.png");
            File.WriteAllBytes(cover, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jA9sAAAAASUVORK5CYII="));
            project.Settings.Cover = CustomProject.CopyAsset(project.Root, cover, "cover");
            project.Save(false);
            var reopened = CustomProject.Open(project.Root, false);
            Check(!reopened.HasChanges() && reopened.Document.SoundBanks[0].Bytes.SequenceEqual(created.Bytes), "Saved project lost its new tone");
            string package = CustomHookExport.Export(reopened, Path.Combine(root, "custom"));
            var hook = CustomHookPackage.TryOpen(package);
            var packedChart = hook.Document.Sequence.Blocks.Single(block => block.Editable);
            var packedBank = hook.Document.SoundBanks[0];
            var packedTone = packedBank.Find(packedChart.Sound(packedChart.Events.Single(packedChart.IsNote)));
            Check(packedTone != null && packedBank.RawVolume(packedTone) == 88 &&
                packedBank.Decoder.Decode(packedTone).Samples.SequenceEqual(created.Decoder.Decode(created.Find(42)).Samples),
                "Custom package remapped the note to different audio");

            string source = Path.Combine(root, "original.sq3");
            File.WriteAllBytes(source, sequence.Encode());
            var edit = CustomEditProject.Create(Path.Combine(root, "edit"), new[] { reopened.Document }, source, null,
                CustomProjectXml.Get(reopened, CustomProjectXml.MdbFile));
            edit.Document.SoundBanks[0] = CustomToneClip.Add(created, null, true, false, 23, 92, "Extra", created.Decoder.Decode(created.Find(42)));
            edit.Settings.EditSoundBanks[0] = true;
            edit.Save(false);
            var exported = CustomHookExport.Export(CustomProject.Open(edit.Root, false), Path.Combine(root, "edit-output"));
            var archive = Ifs.Members(Path.Combine(exported, "m20082_seq.ifs"));
            var bank = new SoundBank(archive.Single(asset => asset.Name == "spu20082d.va3").Read(), true, "saved.va3");
            Check(bank.Find(42) != null && bank.RawVolume(bank.Find(23)) == 92 && !File.Exists(Path.Combine(exported, "m20082_bgm.ifs")),
                "EDIT did not preserve the original bank and export just the changed bank");
        }

        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("A bad tone selection or ID was accepted");
        }

        static void Check(bool valid, string message)
        { if (!valid) throw new InvalidDataException(message); }
    }
}
