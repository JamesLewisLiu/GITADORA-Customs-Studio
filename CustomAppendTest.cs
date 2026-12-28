using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomAppendTest
    {
        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Append test output already exists: " + root);
            Directory.CreateDirectory(root);
            var one = new Pcm(Enumerable.Range(0, 2400).Select(i => (short)(1800 * Math.Sin(i / 9.0))).ToArray(), 48000, 1);
            var two = new Pcm(Enumerable.Range(0, 2400).Select(i => (short)(-2600 * Math.Sin(i / 6.0))).ToArray(), 48000, 1);
            string guitarInput = Fixture(root, "guitar", 1, one, false, false);
            string bassInput = Fixture(root, "bass", 2, two, true, true);
            CustomProject project;
            using (var archive = new DtxZip(guitarInput)) project = CustomProject.Import(archive, -1, Path.Combine(root, "project"), 19, 20019);
            var chart = project.Document.Sequence.Blocks.Single(block => block.Editable);
            byte[] originalBankBytes = DtxAudio.CreateBank(new[] {
                new DtxAudio.Sample { Id = 1, Name = "first", Pan = 64, Pcm = one },
                new DtxAudio.Sample { Id = 77, Name = "edited", Pan = 21, Pcm = two },
                new DtxAudio.Sample { Id = 88, Name = "unused", Pan = 58, Pcm = one }
            }, true);
            // Some game VA3 banks omit the last few bytes of their final sample.
            Array.Resize(ref originalBankBytes, originalBankBytes.Length - 8);
            var oldBank = new SoundBank(originalBankBytes, true, "user-strings.va3");
            oldBank.SetMix(oldBank.Find(77), 109, 21);
            project.Document.SoundBanks[1] = oldBank;
            chart.Events = chart.Replace(null, chart.Edit(null, 200, 2, false, 77, 83, 40, 0, WailDirection.None, new BeatGrid(project.Document.Sequence, chart)));
            project.Settings.Title = "Kept unsaved title";
            project.Settings.Phrases = new[] { new ProjectPhrase { Type = 3 }, new ProjectPhrase { Milliseconds = 1900, Type = 7 } };
            project.Settings.PhraseConfirmed = true;
            project.Settings.NotesXml = new NotesInfo(20019, project.Document.Sequence.Blocks, true).CreateRow().ToString(SaveOptions.DisableFormatting);
            int? theme = project.Settings.ThemeMovieId;
            byte[][] oldNotes = chart.Events.Select(note => (byte[])note.Bytes.Clone()).ToArray();
            byte[] oldBytes = (byte[])oldBank.Bytes.Clone();
            CustomProject appended;
            using (var archive = new DtxZip(bassInput)) appended = CustomProject.Append(project, archive, -1);
            var kept = appended.Document.Sequence.Blocks.Single(block => block.Editable && block.Part == 1);
            var added = appended.Document.Sequence.Blocks.Single(block => block.Editable && block.Part == 2);
            Check(oldNotes.Zip(kept.Events, (bytes, note) => bytes.SequenceEqual(note.Bytes)).All(value => value) && oldNotes.Length == kept.Events.Length,
                "Appending changed an existing chart's events or unsaved note edit");
            Check(project.Document.Sequence.Blocks.Count(block => block.Editable) == 1 && project.Document.SoundBanks[1].Bytes.SequenceEqual(oldBytes) &&
                project.HasChanges(), "Appending mutated the original in-memory project");
            Check(appended.Settings.Title == "Kept unsaved title" && appended.Settings.TargetId == 20019 && appended.Settings.SourceId == 19 &&
                appended.Settings.ThemeMovieId == theme && appended.Settings.PhraseConfirmed && appended.Settings.Phrases[1].Type == 7,
                "Appending reset author metadata, target ID, theme or Phrase");
            var merged = appended.Document.SoundBanks[1];
            foreach (int id in new[] { 1, 77, 88 })
                Check(merged.Find((uint)id) != null && SampleBytes(merged, (uint)id).SequenceEqual(SampleBytes(oldBank, (uint)id)) &&
                    merged.RawVolume(merged.Find((uint)id)) == oldBank.RawVolume(oldBank.Find((uint)id)) &&
                    merged.RawPan(merged.Find((uint)id)) == oldBank.RawPan(oldBank.Find((uint)id)), "Existing or unused tone was changed: " + id);
            uint newId = added.Sound(added.Events.First(note => added.IsNote(note) && added.Sound(note) != 0));
            Check(newId != 1 && newId != 77 && newId != 88 && merged.Find(newId) != null, "Conflicting incoming ID was not safely remapped");
            Check(added.Events.Any(note => added.IsNote(note) && added.Sound(note) == 0) &&
                appended.Settings.Diagnostics.Any(item => item.Reference == "02" && item.Part == 2 && item.Source.StartsWith("source/import-", StringComparison.Ordinal)),
                "Missing incoming tone resolved to an existing voice or lost its source diagnostic");
            Check(appended.Settings.Charts.Length == 2 && appended.Settings.Charts.All(path => File.Exists(appended.Asset(path))) &&
                appended.Settings.PartBackings[2] != null && appended.Document.ImportedPartBackings[2] != null,
                "Append did not save isolated sources or the added part's backing");
            var reopened = CustomProject.Open(appended.Root, false);
            Check(reopened.Document.Sequence.Encode().SequenceEqual(appended.Document.Sequence.Encode()) && reopened.Document.SoundBanks[1].Bytes.SequenceEqual(merged.Bytes) &&
                reopened.Settings.Phrases[1].Type == 7 && reopened.Settings.ThemeMovieId == theme && !reopened.HasChanges(), "Appended state did not reopen completely");

            string pointer = Path.Combine(appended.Root, CustomProject.FileName), before = CustomProject.ShaFile(pointer);
            int sourceFiles = Directory.GetFiles(Path.Combine(appended.Root, "source"), "*", SearchOption.AllDirectories).Length;
            using (var archive = new DtxZip(bassInput)) Check(Object.ReferenceEquals(reopened, CustomProject.Append(reopened, archive, -1)), "All-skipped import did not return the current project");
            Check(CustomProject.ShaFile(pointer) == before && sourceFiles == Directory.GetFiles(Path.Combine(appended.Root, "source"), "*", SearchOption.AllDirectories).Length,
                "All-skipped import wrote sources or project history");
            int tones = reopened.Document.SoundBanks[1].Decoder.Samples.Count;
            using (var archive = new DtxZip(bassInput)) reopened = CustomProject.Append(reopened, archive, -1, true);
            Check(reopened.Document.Sequence.Blocks.Count(block => block.Editable) == 2 && reopened.Document.SoundBanks[1].Decoder.Samples.Count == tones,
                "Replacing an existing difficulty duplicated it or duplicated identical audio");

            var stale = CustomProject.Open(reopened.Root, false);
            var winner = CustomProject.Open(reopened.Root, false);
            winner.Settings.Artist = "Other window";
            winner.Save(false);
            var files = Directory.GetFiles(reopened.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, CustomProject.ShaFile);
            string drums = Fixture(root, "drums", 0, two, false, false);
            bool rejected = false;
            try { using (var archive = new DtxZip(drums)) CustomProject.Append(stale, archive, -1); }
            catch (IOException) { rejected = true; }
            var after = Directory.GetFiles(reopened.Root, "*", SearchOption.AllDirectories);
            Check(rejected && files.Count == after.Length && after.All(path => files.ContainsKey(path) && files[path] == CustomProject.ShaFile(path)),
                "Failed stale append changed the committed project or left imported assets");
            Console.WriteLine("PASS append preserves unsaved charts and metadata, all existing tone IDs and unused voices, remaps collisions, keeps missing diagnostics, skips/replaces conflicts and rolls back stale saves");
            SharedBacking(root, one, two);
            Edit(root, one, two);
        }

        static void SharedBacking(string root, Pcm one, Pcm two)
        {
            string guitar = Fixture(root, "shared-guitar", 1, one, true, false);
            string bass = Fixture(root, "shared-bass", 2, one, true, false);
            CustomProject project;
            using (var archive = new DtxZip(guitar)) project = CustomProject.Import(archive, -1, Path.Combine(root, "shared-project"), 20, 20020);
            var original = project.Document.ImportedBacking;
            string backing = project.Settings.Backing;
            using (var archive = new DtxZip(bass)) project = CustomProject.Append(project, archive, -1);
            Check(project.Settings.Backing == backing && project.Document.ImportedBacking != null && project.Document.ImportedBacking.Samples.SequenceEqual(original.Samples) &&
                !project.Settings.PartBackings.Any(path => path != null) && !project.Document.ImportedPartBackings.Any(pcm => pcm != null),
                "An unchanged shared backing was incorrectly converted into per-part subtraction mixes");
            var reopened = CustomProject.Open(project.Root, false);
            Check(reopened.Document.ReadBaseBacking() != null && !reopened.Document.ImportedPartBackings.Any(pcm => pcm != null),
                "Shared backing normalization did not survive reopening");
            string different = Fixture(root, "replace-bass-backing", 2, two, true, false);
            using (var archive = new DtxZip(different)) project = CustomProject.Append(project, archive, -1, true);
            Check(project.Settings.Backing == backing && project.Document.ImportedBacking.Samples.SequenceEqual(original.Samples) &&
                project.Settings.MediaWarnings.Any(warning => warning.Contains("保留现有伴奏")),
                "Replacing a chart silently changed an existing backing or changed its common-track interpretation");
            string plain = Fixture(root, "single-no-backing", 1, one, false, false);
            using (var archive = new DtxZip(plain)) project = CustomProject.Import(archive, -1, Path.Combine(root, "single-project"), 21, 20021);
            using (var archive = new DtxZip(guitar)) project = CustomProject.Append(project, archive, -1, true);
            Check(project.Settings.Backing != null && project.Document.ImportedBacking != null &&
                !project.Settings.PartBackings.Any(path => path != null) && !project.Document.ImportedPartBackings.Any(pcm => pcm != null),
                "A single part's newly added backing was misclassified as a multi-part subtraction mix");
            Console.WriteLine("PASS common and single-part backings remain one base track, while replacement keeps the chosen backing and reports differences");
        }

        static void Edit(string root, Pcm one, Pcm two)
        {
            string game = Path.Combine(root, "native"), sourceFolder = Path.Combine(game, "data", "music", "19"), xml = Path.Combine(game, "data", "product", "xml");
            Directory.CreateDirectory(sourceFolder);
            Directory.CreateDirectory(xml);
            var sequence = Sequence.New(true, 1, 19, 120, 4, false);
            var chart = sequence.Blocks.Single(block => block.Editable);
            chart.Events = chart.Replace(null, chart.Edit(null, 150, 1, false, 1, 127, 15, 0, WailDirection.None, new BeatGrid(sequence, chart)));
            byte[] bank = DtxAudio.CreateBank(new[] { new DtxAudio.Sample { Id = 1, Name = "native alias", Pan = 64, Pcm = one } }, true);
            string source = Path.Combine(sourceFolder, "m0019_seq.ifs");
            File.WriteAllBytes(source, CustomArchives.CreateIfs(new Dictionary<string, byte[]> { { "g0019.sq3", sequence.Encode() }, { "spu0019g.va3", bank } }));
            var mdb = CustomProjectXml.Mdb(new ProjectSettings { Title = "Append Song", Artist = "Studio", TargetId = 19, FirstVersion = "4 3" }, sequence.Blocks);
            string mdbPath = Path.Combine(xml, "mdb_gw_delta.xml");
            new XElement("mdb", mdb).Save(mdbPath);
            var edit = CustomEditProject.Create(Path.Combine(root, "native-edit"), Editor.ReadPath(source), source, mdbPath, mdb);
            string matching = Fixture(root, "matching-bass", 2, one, false, false);
            using (var archive = new DtxZip(matching)) edit = CustomProject.Append(edit, archive, -1);
            Check(edit.Settings.EditMode && edit.Settings.FirstVersion == "4 3" && !edit.Settings.EditSoundBanks.Any(value => value) && !edit.Settings.EditBgmChanged &&
                !Directory.GetFiles(edit.Root).Any(path => Path.GetExtension(path).Equals(".ifs", StringComparison.OrdinalIgnoreCase)),
                "EDIT duplicated original identical audio or changed its native metadata");
            string sharedExport = CustomHookExport.Export(edit, Path.Combine(root, "native-unchanged-export"));
            Check(!Directory.GetFiles(sharedExport).Any(path => Path.GetExtension(path).Equals(".ifs", StringComparison.OrdinalIgnoreCase)),
                "Export of an unchanged EDIT voice unnecessarily included an IFS");
            string changed = Fixture(root, "changed-drums", 0, two, true, false);
            using (var archive = new DtxZip(changed)) edit = CustomProject.Append(edit, archive, -1);
            Check(edit.Settings.EditMode && edit.Settings.EditSoundBanks[0] && !edit.Settings.EditSoundBanks[1] && edit.Settings.EditBgmChanged &&
                edit.Settings.PartBackings[0] != null && edit.Document.SoundBanks[1].Find(1) != null,
                "EDIT did not mark only the newly supplied tone family and backing as incremental resources");
            Check(File.Exists(Path.Combine(edit.Root, "m19_seq.ifs")) && File.Exists(Path.Combine(edit.Root, "m19_bgm.ifs")) &&
                !File.Exists(Path.Combine(edit.Root, "cover.png")), "EDIT did not package its changed resources selectively");
            string changedExport = CustomHookExport.Export(edit, Path.Combine(root, "native-changed-export"));
            var sequenceMembers = Ifs.Members(Path.Combine(changedExport, "m19_seq.ifs"));
            Check(sequenceMembers.Count == 1 && sequenceMembers[0].Name == "spu19d.va3" &&
                File.Exists(Path.Combine(changedExport, "m19_bgm.ifs")) && !File.Exists(Path.Combine(changedExport, "cover.png")),
                "Incremental EDIT export included an unchanged bank or failed to include changed audio");
            var report = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(Path.Combine(changedExport, "export-report.json"))));
            var changes = (object[])report["added_sound_banks"];
            Check((bool)changes[0] && !(bool)changes[1] && (bool)report["added_backing"], "Incremental EDIT report did not identify the changed resources");
            string seqFile = Path.Combine(edit.Root, "m19_seq.ifs"), seqHash = CustomProject.ShaFile(seqFile);
            DateTime seqTime = File.GetLastWriteTimeUtc(seqFile);
            string bgmFile = Path.Combine(edit.Root, "m19_bgm.ifs"), bgmHash = CustomProject.ShaFile(bgmFile);
            DateTime bgmTime = File.GetLastWriteTimeUtc(bgmFile);
            var drumChart = edit.Document.Sequence.Blocks.Single(block => block.Editable && block.Part == 0);
            var note = drumChart.Events.First(drumChart.IsNote);
            drumChart.Events = drumChart.Replace(note, drumChart.Edit(note, note.Tick, drumChart.Lane(note), false, drumChart.Sound(note), 73,
                drumChart.Length(note), drumChart.Hold(note), drumChart.Wailing(note), new BeatGrid(edit.Document.Sequence, drumChart)));
            edit.Save(false);
            Check(CustomProject.ShaFile(seqFile) == seqHash && File.GetLastWriteTimeUtc(seqFile) == seqTime &&
                Ifs.Members(seqFile).Single().Name == "spu19d.va3", "Saving a note-only EDIT changed its bank-only SEQ IFS");
            Check(CustomProject.ShaFile(bgmFile) == bgmHash && File.GetLastWriteTimeUtc(bgmFile) == bgmTime,
                "Saving a note-only EDIT regenerated its previously supplied BGM IFS");
            Console.WriteLine("PASS EDIT append reuses identical native voices and creates only changed sound-family/backing resources");
        }

        static string Fixture(string root, string name, int part, Pcm tone, bool backing, bool missing)
        {
            string folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            tone.WriteWave(Path.Combine(folder, "tone.wav"));
            if (backing) tone.WriteWave(Path.Combine(folder, "backing.wav"));
            string channel = part == 0 ? "11" : part == 1 ? "21" : "A1";
            File.WriteAllText(Path.Combine(folder, "bsc.dtx"), "#TITLE Append Song\n#ARTIST Studio\n#BPM 120\n#" +
                (part == 0 ? "DLEVEL" : part == 1 ? "GLEVEL" : "BLEVEL") + " 42\n#WAV01 tone.wav\n#000" + channel + ":01\n" +
                (backing ? "#WAVZZ backing.wav\n#00001:ZZ\n" : "") + (missing ? "#WAV02 absent.wav\n#001" + channel + ":02\n" : ""), Encoding.UTF8);
            return folder;
        }

        static byte[] SampleBytes(SoundBank bank, uint id)
        {
            var sample = bank.Find(id);
            var bytes = new byte[sample.Size];
            Buffer.BlockCopy(bank.Bytes, sample.Offset, bytes, 0, bytes.Length);
            return bytes;
        }

        static void Check(bool condition, string detail)
        {
            if (!condition) throw new InvalidDataException(detail);
        }
    }
}
