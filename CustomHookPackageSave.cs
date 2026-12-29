using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomHookPackageSave
    {
        static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        internal static Dictionary<string, string> Capture(string root)
        {
            root = Path.GetFullPath(root);
            CustomProject.EnsureNoLinks(root);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
            var result = new Dictionary<string, string>(Names);
            CaptureDirectory(root, "", result);
            return result;
        }

        static void CaptureDirectory(string folder, string prefix, Dictionary<string, string> result)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                var attributes = File.GetAttributes(path);
                string name = CustomArchives.MemberName(prefix + Path.GetFileName(path));
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("The Hook package contains a linked path: " + name);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    result.Add(name, null);
                    CaptureDirectory(path, name + "/", result);
                }
                else result.Add(name, CustomProject.ShaFile(path));
            }
        }

        static void RequireUnchanged(Dictionary<string, string> expected, Dictionary<string, string> actual)
        {
            if (!Matches(expected, actual))
                throw new IOException("The Hook package changed on disk. Reopen it before saving.");
        }

        static bool Matches(Dictionary<string, string> expected, Dictionary<string, string> actual)
        {
            return expected != null && expected.Count == actual.Count && expected.All(pair =>
                actual.ContainsKey(pair.Key) && actual[pair.Key] == pair.Value);
        }

        internal static string Save(CustomHookPackage package)
        {
            string root = package.Root;
            var settings = package.Project.Settings;
            string id = settings.SourceId.ToString(CultureInfo.InvariantCulture);
            string parent = Path.GetDirectoryName(root);
            string backupParent = Names.Equals(Path.GetFileName(parent), "customs") ? Path.GetDirectoryName(parent) : parent;
            if (String.IsNullOrEmpty(backupParent)) backupParent = parent;
            string backupDirectory = Path.Combine(backupParent, ".studio-hook-backups");
            CustomProject.EnsureNoLinks(backupDirectory);
            Directory.CreateDirectory(backupDirectory);
            string revision = id + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
            string staging = Path.Combine(backupDirectory, ".stage-" + revision);
            string backup = Path.Combine(backupDirectory, revision);
            using (var lease = new FileStream(CustomArchives.SafePath(backupDirectory, ".save.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                var original = Capture(root);
                RequireUnchanged(package.Fingerprint, original);
                Directory.CreateDirectory(staging);
                try
                {
                    CopyPackage(root, staging, original);
                    RequireUnchanged(original, Capture(staging));
                    var sequences = Update(staging, id, package);
                    // Share the final staged digests between the receipt and the next
                    // conflict check. Only the receipt itself changes after this scan.
                    var saved = Capture(staging);
                    CustomHookReport.Refresh(staging, settings, hashes: saved);
                    saved[CustomHookReport.FileName] = CustomProject.ShaFile(Path.Combine(staging, CustomHookReport.FileName));
                    if (Matches(original, saved))
                    {
                        RequireUnchanged(original, Capture(root));
                        return null;
                    }
                    Directory.Move(root, backup);
                    try
                    {
                        RequireUnchanged(original, Capture(backup));
                        Directory.Move(staging, root);
                    }
                    catch (Exception updateError)
                    {
                        try { Directory.Move(backup, root); }
                        catch (Exception rollbackError)
                        {
                            throw new IOException("The Hook package could not be replaced or restored. The original files are in " + backup,
                                new AggregateException(updateError, rollbackError));
                        }
                        throw;
                    }
                    package.Fingerprint = saved;
                    package.SourceSequences = sequences;
                    return backup;
                }
                finally
                {
                    if (Directory.Exists(staging) && CustomProject.Contains(backupDirectory, staging)) Directory.Delete(staging, true);
                }
            }
        }

        static void CopyPackage(string source, string staging, Dictionary<string, string> entries)
        {
            foreach (var entry in entries.Where(entry => entry.Value == null))
                Directory.CreateDirectory(CustomArchives.SafePath(staging, entry.Key));
            foreach (var entry in entries.Where(entry => entry.Value != null))
                File.Copy(CustomArchives.SafePath(source, entry.Key), CustomArchives.SafePath(staging, entry.Key));
        }

        static Sequence[] Update(string staging, string id, CustomHookPackage package)
        {
            var project = package.Project;
            var settings = project.Settings;
            var document = project.Document;
            CustomEditProject.Validate(project);
            if (settings.TargetId == 0 || settings.TargetId > Int32.MaxValue || !document.Sequence.Modern)
                throw new InvalidDataException("The Hook package requires SQ3 charts and a positive signed 32-bit song ID.");
            var charts = document.Sequence.Blocks.Where(block => block.Editable).ToArray();
            if (charts.Length == 0 || charts.Any(block => block.Level >= CustomPackage.Levels.Length) ||
                charts.GroupBy(block => Tuple.Create(block.Part, block.Level)).Any(group => group.Count() > 1))
                throw new InvalidDataException("The Hook package requires unique playable instrument and difficulty slots.");
            CustomNativeVolume.Validate(document.Sequence);
            CustomProject.ValidatePhrases(settings.Phrases);
            string archivePath = Path.Combine(staging, "m" + id + "_seq.ifs");
            var members = File.Exists(archivePath) && !Ifs.Placeholder(archivePath) ? Ifs.Members(archivePath) : new List<Asset>();
            var replacements = new Dictionary<string, byte[]>(Names);
            var saved = new List<Sequence>();
            foreach (var group in charts.GroupBy(block => block.Strings))
            {
                string suffix = group.Key ? "g" : "d";
                var source = package.SourceSequences.SingleOrDefault(candidate => candidate.Blocks.Any(block => block.Editable && block.Strings == group.Key));
                var family = group.ToArray();
                var sequence = source != null ? source.WithEditedCharts(family) :
                    Sequence.Combine(settings.TargetId, document.Sequence.Blocks.First(block => block.Kind == 1), family);
                byte[] bytes = sequence.Encode();
                var verified = Sequence.Read(bytes);
                if (verified.MusicId != settings.TargetId || verified.Blocks.Count(block => block.Editable) != family.Length)
                    throw new InvalidDataException("The rebuilt SQ3 does not match the Hook package: " + suffix + id + ".sq3");
                string name = suffix + id + ".sq3";
                string standalone = Path.Combine(staging, name);
                if (package.OriginalGameResources || (!package.PackedChartsOnly && File.Exists(standalone))) WriteChanged(standalone, bytes);
                if (!package.OriginalGameResources || Member(members, name) != null) SetMember(members, replacements, name, bytes);
                UpdateBank(staging, id, package, family, source, members, replacements);
                saved.Add(verified);
            }
            byte[] eventData = settings.Bonus == null ? CustomProjectNative.EventFile(settings) :
                BinaryXml.Encode(CustomPackage.BuildBonus(settings.TargetId, project.Asset(settings.Bonus)));
            if (eventData != null) SetMember(members, replacements, "event" + id + ".ev2", eventData);
            if (replacements.Count > 0)
            {
                var files = members.ToDictionary(asset => asset.Name, asset =>
                {
                    byte[] replacement;
                    return replacements.TryGetValue(asset.Name, out replacement) ? replacement : asset.Read();
                }, Names);
                foreach (var replacement in replacements) files[replacement.Key] = replacement.Value;
                Editor.WriteFileAtomically(archivePath, CustomArchives.CreateIfs(files));
                var rebuilt = Ifs.Members(archivePath);
                if (rebuilt.Count != files.Count) throw new InvalidDataException("Rebuilt IFS has an unexpected member count.");
                foreach (var member in rebuilt)
                    if (!member.ContentEquals(files[member.Name])) throw new InvalidDataException("Rebuilt IFS member does not match: " + member.Name);
            }

            var mdb = CustomProjectXml.Get(project, CustomProjectXml.MdbFile);
            uint resourceId = settings.ResourceSeqId ?? settings.TargetId;
            if ((uint)mdb.Element("music_id") != settings.TargetId || (uint)mdb.Element("seq_id") != resourceId ||
                (!package.OriginalGameResources && resourceId != settings.TargetId))
                throw new InvalidDataException("MDB music_id or seq_id does not match the Hook package.");
            WriteXml(staging, CustomProjectXml.MdbFile, mdb);
            WriteXml(staging, CustomProjectXml.NotesFile, CustomProjectXml.Get(project, CustomProjectXml.NotesFile, true));
            WriteXml(staging, CustomProjectXml.PhraseFile, CustomProjectXml.Phrase(settings));
            return saved.ToArray();
        }

        static void UpdateBank(string staging, string id, CustomHookPackage package, SequenceBlock[] charts, Sequence source,
            List<Asset> members, Dictionary<string, byte[]> replacements)
        {
            var document = package.Project.Document;
            bool strings = charts[0].Strings;
            int index = strings ? 1 : 0;
            string name = "spu" + id + (strings ? "g" : "d") + ".va3";
            var member = Member(members, name);
            string loose = Path.Combine(staging, name);
            var bank = document.SoundBanks[index];
            if (bank == null)
            {
                var read = document.Bank == null ? null : document.Bank(charts[0]);
                if (read != null) bank = new SoundBank(read(), true, name);
            }
            var priorIds = new HashSet<uint>(source == null ? Enumerable.Empty<uint>() : source.Blocks.Where(block => block.Editable)
                .SelectMany(block => block.Original.Where(block.IsNote).Select(block.Sound)));
            var referenced = charts.SelectMany(block => block.Events.Where(block.IsNote).Select(block.Sound)).Where(tone => tone != 0).Distinct();
            var missing = referenced.Where(tone => (bank == null || bank.Find(tone) == null) &&
                (!package.OriginalGameResources || !priorIds.Contains(tone))).ToArray();
            if (missing.Length != 0) throw new InvalidDataException(name + " is missing sound IDs: " + String.Join(", ", missing));
            if (bank == null) return;
            if (File.Exists(loose)) WriteChanged(loose, bank.Bytes);
            if (!package.OriginalGameResources || member != null || bank.Dirty || package.Project.Settings.EditSoundBanks[index])
                SetMember(members, replacements, name, bank.Bytes);
        }

        static Asset Member(List<Asset> members, string name)
        {
            return members.SingleOrDefault(asset => Names.Equals(Path.GetFileName(asset.Name), name));
        }

        static void SetMember(List<Asset> members, Dictionary<string, byte[]> replacements, string name, byte[] bytes)
        {
            var original = Member(members, name);
            if (original == null || !original.ContentEquals(bytes)) replacements[original == null ? name : original.Name] = bytes;
        }

        static void WriteXml(string staging, string name, XElement xml)
        {
            BinaryXml.Encode(xml);
            string path = Path.Combine(staging, name);
            if (File.Exists(path))
                using (var stream = File.OpenRead(path))
                {
                    bool binary;
                    if (XNode.DeepEquals(CustomProjectXml.ReadDocument(stream, out binary), xml)) return;
                }
            Editor.WriteFileAtomically(path, CustomProjectXml.Bytes(xml));
        }

        static void WriteChanged(string path, byte[] bytes)
        {
            if (!File.Exists(path) || !Asset.Loose(path).ContentEquals(bytes)) Editor.WriteFileAtomically(path, bytes);
        }
    }
}
