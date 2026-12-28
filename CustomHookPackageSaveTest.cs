using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomHookPackageSaveTest
    {
        internal static void Run(string output, string sample = null)
        {
            string root = Path.GetFullPath(output);
            if (File.Exists(root) || Directory.Exists(root)) throw new IOException("Hook package test output already exists: " + root);
            Directory.CreateDirectory(root);
            Synthetic(root);
            if (sample != null) Existing(sample, root);
        }

        static void Synthetic(string root)
        {
            const uint id = 20061;
            var project = CustomProject.CreateBlank(Path.Combine(root, "project"), "Hook update fixture", "Studio", id, 0, 120, 2);
            var original = Sequence.New(true, 0, id, 120, 2, false);
            var guitar = Sequence.New(true, 1, id, 120, 2, false);
            project.Document.Sequence = Sequence.Combine(id, original.Blocks.Single(block => block.Kind == 1),
                original.Blocks.Concat(guitar.Blocks).Where(block => block.Editable).ToArray());
            foreach (var block in project.Document.Sequence.Blocks.Where(block => block.Editable)) Add(project.Document.Sequence, block, 150, 1, 65);
            var pcm = new Pcm(Enumerable.Range(0, 3600).Select(i => (short)(2400 * Math.Sin(i / 7.0))).ToArray(), 48000, 1);
            var sample = new DtxAudio.Sample { Id = 1, Name = "Keysound", Pan = 64, Pcm = pcm };
            foreach (bool strings in new[] { false, true })
                project.Document.SoundBanks[strings ? 1 : 0] = new SoundBank(DtxAudio.CreateBank(new[] { sample }, strings), true, "sample.va3");
            string cover = Path.Combine(root, "cover.png");
            File.WriteAllBytes(cover, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jA9sAAAAASUVORK5CYII="));
            project.Settings.Cover = CustomProject.CopyAsset(project.Root, cover, "cover");
            project.Settings.PhraseConfirmed = true;
            PortableReport(project, Path.Combine(root, "report"));
            PackedOnly(project, Path.Combine(root, "packed-delivery"));
            string packagePath = CustomHookExport.Export(project, Path.Combine(root, "delivery"));
            // Simulate an export made before the packed chart storage marker was introduced.
            string receiptPath = Path.Combine(packagePath, "export-report.json");
            var receipt = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(receiptPath)));
            receipt.Remove("project_mode");
            receipt.Remove("chart_storage");
            File.WriteAllBytes(receiptPath, CustomPackage.JsonBytes(receipt));
            string drumFile = Path.Combine(packagePath, "d20061.sq3");
            string guitarFile = Path.Combine(packagePath, "g20061.sq3");
            string seqFile = Path.Combine(packagePath, "m20061_seq.ifs");
            string bgmFile = Path.Combine(packagePath, "m20061_bgm.ifs");
            Directory.CreateDirectory(Path.Combine(packagePath, "extra", "empty"));
            File.WriteAllText(Path.Combine(packagePath, "extra", "custom.txt"), "Untouched sidecar");
            File.WriteAllText(Path.Combine(packagePath, "mv20061.wmv"), "Untouched movie fixture");
            var prior = Ifs.Members(seqFile).ToDictionary(asset => asset.Name, asset => asset.Read());
            var guitarTiming = Sequence.New(true, 1, id, 155, 2, false).Blocks.Single(block => block.Kind == 1);
            var guitarCharts = Sequence.Read(prior["g20061.sq3"]).Blocks.Where(block => block.Editable).ToArray();
            byte[] untouchedGuitar = Sequence.Combine(id, guitarTiming, guitarCharts).Encode();
            prior["g20061.sq3"] = untouchedGuitar;
            File.WriteAllBytes(guitarFile, untouchedGuitar);
            prior.Add("extra/custom.bin", new byte[] { 0, 255, 1 });
            File.WriteAllBytes(seqFile, CustomArchives.CreateIfs(prior));
            var loose = Sequence.Read(prior["d20061.sq3"]);
            Add(loose, loose.Blocks.Single(block => block.Editable), 300, 1, 80);
            byte[] editedDrum = loose.Encode();
            File.WriteAllBytes(drumFile, editedDrum);

            var before = CustomHookPackageSave.Capture(packagePath);
            var opened = CustomHookPackage.TryOpen(drumFile);
            Check(opened != null && opened.Document.Sequence.MusicId == id && !opened.OriginalGameResources &&
                opened.Document.Sequence.Blocks.Count(block => block.Editable) == 2 &&
                opened.Document.Sequence.Blocks.Single(block => block.Editable && !block.Strings).Events.Count(e => e.Bytes[4] == 16) == 2,
                "Opening a member did not select the whole package and the latest valid standalone SQ3");
            Check(opened.Document.Phrases.Length == 1 && opened.Document.SoundBanks.All(candidate => candidate != null && candidate.Find(1) != null) &&
                opened.Document.ReadBacking(opened.Document.Sequence.Blocks.Single(block => block.Editable && block.Strings)) != null,
                "Package media or phrase markers did not load");
            Check(Same(before, CustomHookPackageSave.Capture(packagePath)), "Opening the package changed files");
            var chart = opened.Document.Sequence.Blocks.Single(block => block.Editable && !block.Strings);
            var invalid = Add(opened.Document.Sequence, chart, 450, 999, 90);
            Reject<InvalidDataException>(() => opened.Project.Save(false), "A note using an unavailable tone was published");
            Check(Same(before, CustomHookPackageSave.Capture(packagePath)), "A failed validation changed the live package");
            chart.Events = chart.Replace(invalid, null);
            opened.Settings.Title = "Hook update fixture, revised";
            opened.Settings.Phrases = new[] { new ProjectPhrase { Type = 1 }, new ProjectPhrase { Type = 15, Milliseconds = 2000 } };
            opened.Settings.PhraseConfirmed = true;
            var bank = opened.Document.SoundBanks[0];
            Check(bank.SetMix(bank.Find(1), 93, 65), "Fixture could not modify the VA3 volume and pan");
            File.AppendAllText(Path.Combine(packagePath, "extra", "custom.txt"), " added externally");
            var external = CustomHookPackageSave.Capture(packagePath);
            Reject<IOException>(() => opened.Project.Save(false), "A concurrent on-disk edit was overwritten");
            Check(Same(external, CustomHookPackageSave.Capture(packagePath)), "Concurrency validation changed destination contents");
            File.WriteAllText(Path.Combine(packagePath, "extra", "custom.txt"), "Untouched sidecar");
            Check(Same(before, CustomHookPackageSave.Capture(packagePath)), "Fixture failed to restore the original tree");
            opened.Project.Save(false);
            string backup = opened.Project.HookBackupPath;
            Check(!CustomProject.Contains(Path.GetDirectoryName(packagePath), backup) && Same(before, CustomHookPackageSave.Capture(backup)),
                "Backup is missing original contents or sits inside the scanned customs folder");
            Check(!opened.Project.HasChanges() && File.ReadAllBytes(drumFile).SequenceEqual(editedDrum) && File.ReadAllBytes(guitarFile).SequenceEqual(untouchedGuitar),
                "Saving lost the standalone drum edits or rewrote the unchanged guitar file");
            var updated = Ifs.Members(seqFile).ToDictionary(asset => asset.Name, asset => asset.Read());
            Check(updated["d20061.sq3"].SequenceEqual(editedDrum) && updated["g20061.sq3"].SequenceEqual(untouchedGuitar) &&
                updated["spu20061d.va3"].SequenceEqual(bank.Bytes) && updated["spu20061g.va3"].SequenceEqual(prior["spu20061g.va3"]) &&
                updated["event20061.ev2"].SequenceEqual(prior["event20061.ev2"]) && updated["extra/custom.bin"].SequenceEqual(prior["extra/custom.bin"]),
                "Archived chart/VA3 did not update, or an unrelated archive member changed");
            var after = CustomHookPackageSave.Capture(packagePath);
            foreach (string name in new[] { Path.GetFileName(bgmFile), "cover.png", "mv20061.wmv", "extra/custom.txt", "extra/empty" })
                Check(before[name] == after[name], "A preserved asset changed: " + name);
            Check((int)XElement.Load(Path.Combine(packagePath, "notes_info.xml")).Element("dm").Element("diff_level1").Element("notes_nr") == 2,
                "Notes XML did not recount the edited SQ3");
            var reopened = CustomHookPackage.TryOpen(seqFile);
            Check(reopened != null && reopened.Settings.Title == opened.Settings.Title && reopened.Document.Phrases.Length == 2 &&
                reopened.Document.Phrases[1].Milliseconds == 2000 && reopened.Document.SoundBanks[0].RawVolume(reopened.Document.SoundBanks[0].Find(1)) == 93,
                "Reopened package lost metadata, Phrase, or VA3 edits");
            VerifyReceipt(packagePath, after);
            opened.Project.Save(false);
            Check(opened.Project.HookBackupPath == backup && Same(after, CustomHookPackageSave.Capture(packagePath)),
                "A second save changed or backed up the stable package");
            byte[] wrongSong = Sequence.Read(editedDrum).WithMusicId(id + 1).Encode();
            File.WriteAllBytes(drumFile, wrongSong);
            var recovery = CustomHookPackage.TryOpen(drumFile);
            Check(recovery != null && recovery.Warnings.Any(warning => warning.Contains("different song ID")),
                "A mismatched loose SQ3 was not diagnosed and recovered from SEQ IFS");
            recovery.Project.Save(false);
            Check(File.ReadAllBytes(drumFile).SequenceEqual(editedDrum) &&
                File.ReadAllBytes(Path.Combine(recovery.Project.HookBackupPath, "d20061.sq3")).SequenceEqual(wrongSong),
                "Save did not restore the mismatched loose chart from the package and back it up");
            Console.WriteLine("PASS Hook package open and save, independent family timing, mismatch recovery, standalone/IFS synchronization, metadata/Phrase/VA3, unchanged media/unknown members, verified backup and external change protection");
        }

        static void PortableReport(CustomProject project, string destination)
        {
            var settings = project.Settings;
            string local = Path.Combine(project.Root, "private folder", "sound file.wav");
            var diagnostic = new ProjectDiagnostic { Source = "set/basic.dtx", Reference = "ZZ", File = local,
                Replacement = "assets/fixed.wav", Part = 0, Level = 1, Tick = 123 };
            settings.Diagnostics = new[] { diagnostic };
            settings.MediaWarnings = new[] { "set/basic.dtx · 找不到素材 " + local, "set (Guitar)/basic.dtx · 找不到素材 ../clips/video.avi" };
            string folder = CustomHookExport.Export(project, destination);
            string path = Path.Combine(folder, CustomHookReport.FileName);
            var report = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(path)));
            var missing = CustomPackage.Object(((object[])report["missing_audio"]).Single());
            Check((string)missing["Source"] == "set/basic.dtx" && (string)missing["File"] == "sound file.wav" &&
                (string)missing["Replacement"] == "assets/fixed.wav" && (string)missing["Reference"] == "ZZ" &&
                (int)missing["Tick"] == 123 && diagnostic.File == local && settings.MediaWarnings[0].EndsWith(local) &&
                ((object[])report["warnings"]).Contains("set/basic.dtx: Asset not found: sound file.wav") &&
                ((object[])report["warnings"]).Contains("set (Guitar)/basic.dtx: Asset not found: ../clips/video.avi"),
                "A custom export leaked a source path, removed relative context or rewrote project diagnostics");
            settings.Diagnostics = new ProjectDiagnostic[0];
            settings.MediaWarnings = new string[0];

            // Older reports may combine absolute EDIT paths and diagnostic references from multiple systems.
            report["source_chart"] = @"\\private-machine\share\folder\chart.sq3";
            report["source_mdb"] = "/home/private-user/mdb.xml";
            report["source_video"] = "file:///home/private-user/video.mp4";
            missing["Source"] = local;
            missing["File"] = "/home/private-user/original.wav";
            missing["Replacement"] = @"\\private-machine\media\fixed.wav";
            report["warnings"] = new[] { @"\\private-machine\media\basic.dtx: Asset not found: /home/private-user/video.mp4" };
            File.WriteAllBytes(path, CustomPackage.JsonBytes(report));
            var opened = CustomHookPackage.TryOpen(folder);
            opened.Project.Save(false);
            string refreshed = File.ReadAllText(path);
            report = CustomPackage.Object(CustomPackage.Json().DeserializeObject(refreshed));
            missing = CustomPackage.Object(((object[])report["missing_audio"]).Single());
            Check(!refreshed.Contains("private-") && !refreshed.Contains("private folder") && (string)report["source_chart"] == "chart.sq3" &&
                (string)report["source_mdb"] == "mdb.xml" && (string)report["source_video"] == "video.mp4" &&
                (string)missing["Source"] == "sound file.wav" && (string)missing["File"] == "original.wav" &&
                (string)missing["Replacement"] == "fixed.wav" && (string)report["artist"] == settings.Artist &&
                ((object[])report["warnings"]).Contains("basic.dtx: Asset not found: video.mp4"),
                "A refreshed Hook report leaked local paths or lost the diagnostic filename");
            Console.WriteLine("PASS portable Hook report paths, relative diagnostic references and original project settings");
        }

        static void PackedOnly(CustomProject project, string destination)
        {
            Reject<InvalidDataException>(() => CustomHookExport.Export(project, destination, mode: HookExportMode.Edit),
                "EDIT export accepted a project without original game resources");
            Check(!Directory.Exists(destination), "Rejecting incompatible export created the destination");
            string folder = CustomHookExport.Export(project, destination, mode: HookExportMode.Custom);
            string seqFile = Path.Combine(folder, "m20061_seq.ifs");
            string bgmFile = Path.Combine(folder, "m20061_bgm.ifs");
            string bgmHash = CustomProject.ShaFile(bgmFile);
            var receipt = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(Path.Combine(folder, "export-report.json"))));
            Check((string)receipt["project_mode"] == "custom" && (string)receipt["chart_storage"] == "seq_ifs" && !HasLooseCharts(folder),
                "Custom export did not declare packed SQ3 storage or included loose charts");
            var opened = CustomHookPackage.TryOpen(seqFile);
            Check(opened != null && opened.PackedChartsOnly && !opened.OriginalGameResources &&
                opened.Document.Sequence.Blocks.Count(block => block.Editable) == 2 && opened.Document.SoundBanks.All(bank => bank != null),
                "A packed-only custom package did not open with both chart families and VA3 banks");
            var drum = opened.Document.Sequence.Blocks.Single(block => block.Editable && !block.Strings);
            Add(opened.Document.Sequence, drum, 300, 1, 80);
            opened.Project.Save(false);
            var snapshot = CustomHookPackageSave.Capture(folder);
            VerifyReceipt(folder, snapshot);
            var saved = Ifs.Members(seqFile).ToDictionary(member => member.Name, member => member.Read());
            var savedDrum = Sequence.Read(saved["d20061.sq3"]).Blocks.Single(block => block.Editable);
            Check(!HasLooseCharts(folder) && savedDrum.Events.Count(savedDrum.IsNote) == 2 && CustomProject.ShaFile(bgmFile) == bgmHash &&
                (int)XElement.Load(Path.Combine(folder, "notes_info.xml")).Element("dm").Element("diff_level1").Element("notes_nr") == 2,
                "In-place save did not update SEQ/notes or changed the custom storage layout or BGM");
            var reopened = CustomHookPackage.TryOpen(folder);
            var reopenedDrum = reopened.Document.Sequence.Blocks.Single(block => block.Editable && !block.Strings);
            Check(reopenedDrum.Events.Count(reopenedDrum.IsNote) == 2, "Reopening the packed-only package lost an edited note");
            // A stale loose copy must not replace the SQ3 that Hook actually reads from SEQ IFS.
            string loose = Path.Combine(folder, "d20061.sq3");
            var staleDrum = Sequence.Read(saved["d20061.sq3"]);
            Add(staleDrum, staleDrum.Blocks.Single(block => block.Editable), 450, 1, 100);
            File.WriteAllBytes(loose, staleDrum.Encode());
            var fromLoosePath = CustomHookPackage.TryOpen(loose);
            var fromPacked = fromLoosePath.Document.Sequence.Blocks.Single(block => block.Editable && !block.Strings);
            Check(fromPacked.Events.Count(fromPacked.IsNote) == 2, "A stale standalone SQ3 overrode the packed chart in an IFS-only export");
            Console.WriteLine("PASS custom Hook type validation, packed-only export and in-place save, SEQ authority and updated Notes/report");
        }

        static bool HasLooseCharts(string folder)
        {
            return Directory.GetFiles(folder).Any(path => new[] { ".sq3", ".sq2" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
        }

        static void Existing(string sample, string root)
        {
            string source = Path.GetFullPath(sample).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string copy = Path.Combine(root, "sample", "customs", Path.GetFileName(source));
            var before = CustomHookPackageSave.Capture(source);
            Directory.CreateDirectory(copy);
            foreach (var entry in before.Where(entry => entry.Value == null)) Directory.CreateDirectory(CustomArchives.SafePath(copy, entry.Key));
            foreach (var entry in before.Where(entry => entry.Value != null)) File.Copy(CustomArchives.SafePath(source, entry.Key), CustomArchives.SafePath(copy, entry.Key));
            var package = CustomHookPackage.TryOpen(copy);
            Check(package != null && package.Document.Phrases.Length > 0 && package.Document.SoundBanks.All(bank => bank != null) &&
                package.Document.Sequence.Blocks.Where(block => block.Editable).GroupBy(block => block.Part).Select(group => group.Count()).SequenceEqual(new[] { 4, 4, 4 }),
                "The actual package did not recover its 12 charts, Phrase and both banks");
            var drum = package.Document.Sequence.Blocks.First(block => block.Editable && !block.Strings);
            var strings = package.Document.Sequence.Blocks.First(block => block.Editable && block.Strings);
            Check(package.Document.ReadBacking(drum).Samples.Any(value => value != 0) && package.Document.ReadBacking(strings).Samples.Any(value => value != 0),
                "The actual package did not decode audible BGM for both chart families");
            package.Project.Save(false);
            var after = CustomHookPackageSave.Capture(copy);
            string id = package.Settings.TargetId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var packed = Ifs.Members(Path.Combine(copy, "m" + id + "_seq.ifs"));
            foreach (string suffix in new[] { "d", "g" })
            {
                string chart = suffix + id + ".sq3";
                if (before.ContainsKey(chart) && !package.PackedChartsOnly)
                    Check(packed.Single(asset => asset.Name == chart).Read().SequenceEqual(File.ReadAllBytes(Path.Combine(copy, chart))) && before[chart] == after[chart],
                        "The actual package did not retain the valid standalone edits for " + chart);
                else
                    Check(before.ContainsKey(chart) == after.ContainsKey(chart), "In-place save changed the supplied loose layout for " + chart);
            }
            foreach (string name in new[] { "m" + id + "_bgm.ifs", "cover.png" })
                Check(after[name] == before[name], "The actual package changed unedited media: " + name);
            Check(Same(before, CustomHookPackageSave.Capture(source)), "The actual source package was changed during isolated verification");
            VerifyReceipt(copy, after);
            Console.WriteLine("PASS isolated package " + id + ": 12 charts, Phrase, VA3, both BGM variants, standalone edits synchronized, original source hashes unchanged");
        }

        static void VerifyReceipt(string path, Dictionary<string, string> expected)
        {
            var receipt = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(Path.Combine(path, "export-report.json"))));
            var files = ((IEnumerable)receipt["files"]).Cast<object>().Select(CustomPackage.Object)
                .ToDictionary(row => (string)row["file"], row => (string)row["sha256"], StringComparer.OrdinalIgnoreCase);
            Check(Same(expected.Where(pair => pair.Value != null && pair.Key != "export-report.json")
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase), files), "The report contains a stale or incomplete digest list");
            if (receipt.ContainsKey("warnings")) Check(((IEnumerable)receipt["warnings"]).Cast<string>()
                .All(warning => !warning.Any(character => character >= '\u4e00' && character <= '\u9fff')),
                "The receipt kept a Chinese warning from the old export");
        }

        static Event Add(Sequence sequence, SequenceBlock block, uint tick, uint sound, byte volume)
        {
            var note = block.Edit(null, tick, 0, false, sound, volume, 0, 0, WailDirection.None, new BeatGrid(sequence, block));
            block.Events = block.Replace(null, note);
            return note;
        }

        static bool Same(Dictionary<string, string> first, Dictionary<string, string> second)
        { return first.Count == second.Count && first.All(pair => second.ContainsKey(pair.Key) && pair.Value == second[pair.Key]); }

        static void Reject<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException(message);
        }

        static void Check(bool value, string message)
        { if (!value) throw new InvalidDataException(message); }
    }
}
