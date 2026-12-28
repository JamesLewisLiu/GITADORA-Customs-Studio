using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GfdmChartEditor
{
    static class CustomDtxVolumeMigrationTest
    {
        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Migration test output already exists: " + root);
            Directory.CreateDirectory(root);
            string all = Fixture(Path.Combine(root, "old-dtx"), false, new[] { "0:1", "1:1", "2:1" });
            var old = Snapshot(all);
            string previous = History(all).Current;
            byte[] original = File.ReadAllBytes(Path.Combine(all, "revisions", previous, "chart.sq3"));
            var reopened = CustomProject.Open(all, false);
            Check(reopened.Settings.DtxVolumeEncoding == CustomNativeVolume.CurrentEncoding && reopened.HasChanges() &&
                !String.IsNullOrWhiteSpace(reopened.Notice), "Old DTX did not mark in-memory migration for saving");
            Compare(Sequence.Read(original), reopened.Document.Sequence, new[] { "0:1", "1:1", "2:1" });
            Unchanged(all, old, "Opening old DTX changed input files");
            byte[] converted = reopened.Document.Sequence.Encode();
            reopened.Save(false);
            var savedHistory = History(all);
            Check(savedHistory.Current != previous && savedHistory.Previous == previous &&
                File.ReadAllBytes(Path.Combine(all, "revisions", previous, "chart.sq3")).SequenceEqual(original),
                "Saving migration did not preserve the original valid revision");
            var again = CustomProject.Open(all, false);
            Check(again.Settings.DtxVolumeEncoding == CustomNativeVolume.CurrentEncoding &&
                again.Document.Sequence.Encode().SequenceEqual(converted) && !again.HasChanges(), "Saved migration was applied twice");
            File.WriteAllText(Path.Combine(all, "revisions", savedHistory.Current, "chart.sq3"), "interrupted snapshot");
            var damaged = Snapshot(all);
            var recovered = CustomProject.Open(all, false);
            Check(recovered.Document.Sequence.Encode().SequenceEqual(converted) && recovered.HasChanges(),
                "Corrupt current snapshot did not migrate the prior valid revision exactly once");
            Unchanged(all, damaged, "Recovering old revision wrote files");

            string native = Fixture(Path.Combine(root, "native-edit"), true, null);
            var nativeFiles = Snapshot(native);
            byte[] nativeBytes = File.ReadAllBytes(Path.Combine(native, "revisions", History(native).Current, "chart.sq3"));
            Check(CustomProject.Open(native, false).Document.Sequence.Encode().SequenceEqual(nativeBytes), "Unmarked native EDIT charts were migrated as DTX");
            Unchanged(native, nativeFiles, "Opening native EDIT modified files");
            string mixed = Fixture(Path.Combine(root, "mixed-edit"), true, new[] { "1:1" });
            var mixedFiles = Snapshot(mixed);
            byte[] mixedBytes = File.ReadAllBytes(Path.Combine(mixed, "revisions", History(mixed).Current, "chart.sq3"));
            var appended = CustomProject.Open(mixed, false);
            Compare(Sequence.Read(mixedBytes), appended.Document.Sequence, new[] { "1:1" });
            Unchanged(mixed, mixedFiles, "Opening mixed EDIT modified files");
            appended.Save(false);
            Check(CustomProject.Open(mixed, false).Document.Sequence.Encode().SequenceEqual(appended.Document.Sequence.Encode()), "Mixed EDIT conversion compounded on reopen");
            Console.WriteLine("PASS old DTX read-only migration, one-time save/reopen, retained original revision, corrupted-snapshot recovery, native EDIT isolation and mixed DTX provenance");
        }

        static string Fixture(string root, bool edit, string[] slots)
        {
            var project = CustomProject.CreateBlank(root, "Migration", "Studio", 20073, 0, 120, 4);
            var sequence = CustomDrumVolumeTest.Fixture(20073);
            foreach (var block in sequence.Blocks.Where(block => block.Editable))
                foreach (var note in block.Events.Where(block.IsNote)) if (block.Volume(note) > 127) note.Bytes[45] = 100;
            project.Document.Sequence = sequence;
            project.Settings.SourceId = project.Settings.TargetId;
            project.Settings.EditMode = edit;
            project.Settings.DtxSlots = slots;
            project.Save(false);
            var history = History(root);
            string revision = Path.Combine(root, "revisions", history.Current);
            var data = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(Path.Combine(revision, "settings.json"))));
            data.Remove("DtxVolumeEncoding");
            File.WriteAllBytes(Path.Combine(revision, "settings.json"), CustomPackage.JsonBytes(data));
            var legacy = Sequence.Read(File.ReadAllBytes(Path.Combine(revision, "chart.sq3")));
            if (!edit || slots != null && slots.Contains("0:1"))
                foreach (var block in legacy.Blocks.Where(block => block.Editable && block.Part == 0 && block.Level == 1))
                    foreach (var note in block.Events.Where(block.IsNote)) if (block.Volume(note) == 100) note.Bytes[45] = 200;
            File.WriteAllBytes(Path.Combine(revision, "chart.sq3"), legacy.Encode());
            var receipt = CustomPackage.Json().Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(revision, "sha256.json")));
            receipt["settings.json"] = CustomProject.ShaFile(Path.Combine(revision, "settings.json"));
            receipt["chart.sq3"] = CustomProject.ShaFile(Path.Combine(revision, "chart.sq3"));
            File.WriteAllBytes(Path.Combine(revision, "sha256.json"), CustomPackage.JsonBytes(receipt));
            // A pre-layout snapshot need not have a native-layout marker. Keep unrelated
            // root files from being interpreted as external author edits in this fixture.
            history.NativeId = null;
            File.WriteAllBytes(Path.Combine(root, "project.json"), CustomPackage.JsonBytes(history));
            return root;
        }

        static void Compare(Sequence before, Sequence after, string[] slots)
        {
            foreach (var block in before.Blocks)
            {
                var next = after.Blocks.Single(item => item.Part == block.Part && item.Level == block.Level && item.Kind == block.Kind);
                Check(next.Events.Length == block.Events.Length, "Migration changed event count");
                for (int index = 0; index < block.Events.Length; index++)
                {
                    var note = block.Events[index];
                    bool convert = block.Editable && slots.Contains(CustomDrumVolume.Slot(block)) && block.IsNote(note);
                    byte expected = convert ? CustomDrumVolumeTest.Native(block.Volume(note)) : block.Volume(note);
                    for (int offset = 0; offset < note.Bytes.Length; offset++) Check(next.Events[index].Bytes[offset] ==
                        (offset == 45 && block.IsNote(note) ? expected : note.Bytes[offset]), "Migration modified unrelated bytes: " + block.Label + "/" + index + "/" + offset);
                }
            }
        }

        static ProjectHistory History(string root)
        { return CustomPackage.Json().Deserialize<ProjectHistory>(File.ReadAllText(Path.Combine(root, "project.json"))); }
        static Dictionary<string, string> Snapshot(string root)
        { return Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => path, CustomProject.ShaFile); }
        static void Unchanged(string root, Dictionary<string, string> files, string message)
        { Check(files.Count == Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length && files.All(file => CustomProject.ShaFile(file.Key) == file.Value), message); }
        static void Check(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    }
}
