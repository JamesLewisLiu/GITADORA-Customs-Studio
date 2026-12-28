using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;
using Asset = GitadoraAudio.Asset;

namespace GfdmChartEditor
{
    static class CustomProjectNative
    {
        static readonly byte[] BlankCover = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGBgAAAABQABpfZFQAAAAABJRU5ErkJggg==");
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        static XElement ReadRow(string root, string name)
        {
            var path = CustomArchives.SafePath(root, name);
            if (!File.Exists(path)) throw new InvalidDataException("项目目录缺少 " + name + "。");
            bool binary;
            using (var stream = File.OpenRead(path)) return CustomProjectXml.ReadDocument(stream, out binary);
        }

        static Document ReadSequence(string root, uint id, out string ev2)
        {
            string tag = id.ToString(Invariant);
            string archive = CustomArchives.SafePath(root, "m" + tag + "_seq.ifs");
            var members = File.Exists(archive) ? Ifs.Members(archive) : new List<Asset>();
            Func<string, Asset> lookup = name => members.SingleOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var document = new Document { Name = "项目谱面.sq3", Source = Path.Combine(root, CustomProject.FileName) };
            var sequences = new List<Sequence>();
            foreach (string suffix in new[] { "d", "g" })
            {
                string file = suffix + tag + ".sq3";
                string local = CustomArchives.SafePath(root, file);
                var member = lookup(file);
                if (!File.Exists(local) && member == null) continue;
                var sequence = Sequence.Read(File.Exists(local) ? File.ReadAllBytes(local) : member.Read());
                if (!sequence.Modern || sequence.MusicId != id) throw new InvalidDataException(file + " 的格式或曲号不匹配。");
                sequences.Add(sequence);
                var bank = lookup("spu" + tag + suffix + ".va3");
                if (bank != null) document.SoundBanks[suffix == "d" ? 0 : 1] = new SoundBank(bank.Read(), true, bank.Name);
            }
            if (sequences.Count == 0) throw new InvalidDataException("项目没有可读取的同曲号 SQ3。");
            document.Sequence = sequences.Count == 1 ? sequences[0] : Sequence.Combine(id,
                sequences.SelectMany(s => s.Blocks).Where(b => b.Kind == 1).OrderByDescending(b => b.End).First(),
                sequences.SelectMany(s => s.Blocks).Where(b => b.Editable).ToArray());
            var bonus = lookup("event" + tag + ".ev2");
            ev2 = bonus == null ? null : Convert.ToBase64String(bonus.Read());
            return document;
        }

        internal static void ApplyExternalFiles(CustomProject project, Dictionary<string, byte[]> revision)
        {
            var original = project.Document.Sequence;
            string id = project.Settings.TargetId.ToString(Invariant);
            var timing = original.Blocks.First(b => b.Kind == 1);
            var sides = original.DifficultyParts().Select(p => p != 0).Distinct().ToArray();
            if (new[] { false, true }.Any(strings =>
                {
                    string path = CustomArchives.SafePath(project.Root, (strings ? "g" : "d") + id + ".sq3");
                    return File.Exists(path) && (!sides.Contains(strings) || !File.ReadAllBytes(path).SequenceEqual(Sequence.Combine(project.Settings.TargetId,
                        timing, original.Blocks.Where(b => b.Editable && b.Strings == strings).ToArray()).Encode()));
                }))
            {
                string ev2;
                var loaded = ReadSequence(project.Root, project.Settings.TargetId, out ev2);
                project.Document.Sequence = loaded.Sequence;
                if (!project.Settings.EditMode) Array.Copy(loaded.SoundBanks, project.Document.SoundBanks, loaded.SoundBanks.Length);
            }
            foreach (string file in CustomProjectXml.Files)
            {
                byte[] before;
                string path = CustomArchives.SafePath(project.Root, file);
                if (revision.TryGetValue(file, out before) && File.Exists(path) && !before.SequenceEqual(File.ReadAllBytes(path)))
                    CustomProjectXml.Apply(project, file, ReadRow(project.Root, file).ToString(), true);
            }
            string cover = CustomArchives.SafePath(project.Root, "cover.png");
            if (!project.Settings.EditMode && File.Exists(cover))
            {
                byte[] actual = File.ReadAllBytes(cover);
                string originalCover = project.Asset(project.Settings.Cover);
                var expected = originalCover == null ? BlankCover : File.ReadAllBytes(originalCover);
                if (!actual.SequenceEqual(expected)) project.Settings.Cover = actual.SequenceEqual(BlankCover) ? null : "cover.png";
            }
        }

        internal static void AttachBacking(CustomProject project)
        {
            var settings = project.Settings;
            if (settings.NativeBgm == null) return;
            var asset = Ifs.Members(project.Asset(settings.NativeBgm)).FirstOrDefault(a =>
                a.Name.Equals("bgm" + settings.NativeAudioId.ToString(Invariant) + "___k.bin", StringComparison.OrdinalIgnoreCase));
            if (asset != null) project.Document.ImportedBacking = Adpcm.ReadBgm(asset.Read());
        }

        internal static void StashBacking(CustomProject project)
        {
            var settings = project.Settings;
            if (settings.NativeBgm != null && Path.GetDirectoryName(settings.NativeBgm) == "")
                settings.NativeBgm = CustomProject.CopyAsset(project.Root, project.Asset(settings.NativeBgm), "original-bgm");
        }

        internal static bool KeepBgm(ProjectSettings settings)
        { return settings.NativeBgm != null && settings.Backing == null && settings.Preview == null; }

        internal static bool HasLayout(CustomProject project)
        {
            string id = project.Settings.TargetId.ToString(Invariant);
            if (project.Settings.EditMode)
                return CustomProjectXml.Files.Concat(CustomEditProject.ChartFiles(project).Keys)
                    .Concat(project.Settings.EditSoundBanks != null && project.Settings.EditSoundBanks.Any(changed => changed) ? new[] { "m" + id + "_seq.ifs" } : new string[0])
                    .Concat(project.Settings.EditBgmChanged ? new[] { "m" + id + "_bgm.ifs" } : new string[0])
                    .All(file => File.Exists(CustomArchives.SafePath(project.Root, file)));
            var files = CustomProjectXml.Files.Concat(new[] { "m" + id + "_seq.ifs", "m" + id + "_bgm.ifs", "cover.png" })
                .Concat(project.Document.Sequence.DifficultyParts().Select(part => (part == 0 ? "d" : "g") + id + ".sq3"))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            return files.All(file => File.Exists(CustomArchives.SafePath(project.Root, file)));
        }

        internal static Dictionary<string, byte[]> NativeBgm(CustomProject project)
        {
            string old = project.Settings.NativeAudioId.ToString(Invariant);
            string next = project.Settings.TargetId.ToString(Invariant);
            return Ifs.Members(project.Asset(project.Settings.NativeBgm)).ToDictionary(a => Rekey(a.Name, old, next), a => a.Read());
        }

        static string Rekey(string name, string old, string next)
        {
            foreach (string prefix in new[] { "bgm", "i" })
                if (name.StartsWith(prefix + old, StringComparison.OrdinalIgnoreCase)) return prefix + next + name.Substring(prefix.Length + old.Length);
            return name;
        }

        internal static byte[] EventFile(ProjectSettings settings)
        {
            if (settings.Bonus != null || settings.NativeEvent == null) return null;
            var root = BinaryXml.Decode(Convert.FromBase64String(settings.NativeEvent));
            var id = root.Element("music").Element("musicid");
            if ((uint)id == settings.TargetId) return Convert.FromBase64String(settings.NativeEvent);
            id.Value = settings.TargetId.ToString(Invariant);
            return BinaryXml.Encode(root);
        }

        static Dictionary<string, byte[]> DraftBgm(CustomProject project, bool[] sides, string id)
        {
            var s = project.Settings;
            if (KeepBgm(s)) return NativeBgm(project);
            if (project.Document.Sequence.Blocks.Any(b => b.Editable) && (project.Document.ImportedBacking != null || s.Preview != null ||
                project.Document.Sequence.Blocks.Any(b => b.Editable && b.Events.Any(b.IsNote))))
            {
                uint renderId = Math.Max(1u, s.TargetId);
                var options = new PackageOptions { MusicId = renderId, Title = s.Title, Artist = s.Artist, Preview = project.Asset(s.Preview), PreviewStart = s.PreviewStart };
                return CustomPackage.BuildFiles(new[] { project.Document }, options, true).Where(f => f.Key.EndsWith(".bin"))
                    .ToDictionary(f => Rekey(f.Key, renderId.ToString(Invariant), id), f => f.Value);
            }
            var silence = CustomAudio.EncodeBmp(new Pcm(new short[48000 * 2], 48000, 2));
            var bgm = CustomPackage.Variants.ToDictionary(suffix => "bgm" + id + suffix + ".bin", suffix => silence);
            foreach (bool strings in sides) bgm.Add("i" + id + (strings ? "gf" : "dm") + ".bin", silence);
            return bgm;
        }

        internal static void Write(CustomProject project, uint? previousId, Dictionary<string, byte[]> previous)
        {
            var s = project.Settings;
            string id = s.TargetId.ToString(Invariant);
            var files = CustomProjectXml.Files.ToDictionary(name => name, name => CustomProjectXml.Bytes(CustomProjectXml.Get(project, name)));
            if (s.EditMode)
            {
                CustomEditProject.Validate(project);
                foreach (var chartFile in CustomEditProject.ChartFiles(project)) files.Add(chartFile.Key, chartFile.Value);
                bool reuseEditBacking = CanReuseBgm(project, previousId, previous, "m" + id + "_bgm.ifs", false);
                foreach (var media in CustomEditMedia.Files(project, false, reuseEditBacking))
                {
                    string path = Path.Combine(project.Root, media.Key);
                    if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(media.Value)) files.Add(media.Key, media.Value);
                }
                PublishFiles(project.Root, files, new[] { "d" + id + ".sq3", "g" + id + ".sq3" }.Where(file => !files.ContainsKey(file)));
                return;
            }
            var seq = new Dictionary<string, byte[]>();
            var original = project.Document.Sequence;
            var sides = original.DifficultyParts().Select(part => part != 0).Distinct().ToArray();
            var timing = original.Blocks.First(b => b.Kind == 1);
            foreach (bool strings in sides)
            {
                string suffix = strings ? "g" : "d";
                var chart = original.Blocks.Where(b => b.Editable && b.Strings == strings).ToArray();
                var song = Sequence.Combine(s.TargetId, timing, chart);
                byte[] bytes = song.Encode();
                string name = suffix + id + ".sq3";
                files.Add(name, bytes);
                seq.Add(name, bytes);
                var bank = project.Document.SoundBanks[strings ? 1 : 0];
                seq.Add("spu" + id + suffix + ".va3", bank == null ? DtxAudio.CreateBank(new[] { new DtxAudio.Sample { Id = 0,
                    Name = "Silent", Pan = 64, Pcm = new Pcm(new short[2], 48000, 1) } }, strings) : bank.Bytes);
            }
            seq.Add("event" + id + ".ev2", EventFile(s) ?? BinaryXml.Encode(CustomPackage.BuildBonus(s.TargetId, project.Asset(s.Bonus))));
            files.Add("m" + id + "_seq.ifs", CustomArchives.CreateIfs(seq));
            string bgm = "m" + id + "_bgm.ifs";
            if (!CanReuseBgm(project, previousId, previous, bgm)) files.Add(bgm,
                KeepBgm(s) && s.NativeAudioId == s.TargetId ? File.ReadAllBytes(project.Asset(s.NativeBgm)) : CustomArchives.CreateIfs(DraftBgm(project, sides, id)));
            files.Add("cover.png", s.Cover == null ? BlankCover : File.ReadAllBytes(project.Asset(s.Cover)));
            if (s.CompatibleVideo != null) files.Add("mv" + id + ".wmv", File.ReadAllBytes(project.Asset(s.CompatibleVideo)));
            var obsolete = new List<string>();
            if (previousId.HasValue)
            {
                string before = previousId.Value.ToString(Invariant);
                obsolete.AddRange(new[] { "d" + before + ".sq3", "g" + before + ".sq3", "m" + before + "_seq.ifs",
                    "m" + before + "_bgm.ifs" }.Where(f => !files.ContainsKey(f) && f != bgm));
                if (s.CompatibleVideo != null && before != id) obsolete.Add("mv" + before + ".wmv");
            }
            PublishFiles(project.Root, files, obsolete);
        }

        static bool CanReuseBgm(CustomProject project, uint? previousId, Dictionary<string, byte[]> previous, string bgm, bool chartChangesMatter = true)
        {
            if (previousId != project.Settings.TargetId || previous == null || !File.Exists(CustomArchives.SafePath(project.Root, bgm))) return false;
            var s = project.Settings;
            if (KeepBgm(s)) return true;
            var old = CustomPackage.Json().Deserialize<ProjectSettings>(Encoding.UTF8.GetString(previous["settings.json"]));
            if (s.DtxVolumeEncoding != old.DtxVolumeEncoding || s.Backing != old.Backing || s.Preview != old.Preview || s.PreviewStart != old.PreviewStart ||
                !(s.PartBackings ?? new string[3]).SequenceEqual(old.PartBackings ?? new string[3]) || s.EditBgmChanged != old.EditBgmChanged ||
                (chartChangesMatter && !project.Document.Sequence.WithMusicId(s.TargetId).Encode().SequenceEqual(previous["chart.sq3"]))) return false;
            var names = new[] { "drum.va3", "strings.va3" };
            for (int i = 0; i < names.Length; i++)
            {
                if (!chartChangesMatter && s.EditMode && (s.EditSoundBanks == null || s.EditSoundBanks.Length <= i || !s.EditSoundBanks[i])) continue;
                byte[] before;
                previous.TryGetValue(names[i], out before);
                byte[] after = project.Document.SoundBanks[i] == null ? null : project.Document.SoundBanks[i].Bytes;
                if (!(before == after || (before != null && after != null && before.SequenceEqual(after)))) return false;
            }
            return true;
        }

        static void PublishFiles(string root, Dictionary<string, byte[]> files, IEnumerable<string> obsolete)
        {
            string staging = Path.Combine(root, ".publish-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var changed = new List<Tuple<string, string>>();
            bool discard = true;
            try
            {
                foreach (var file in files) File.WriteAllBytes(Path.Combine(staging, file.Key), file.Value);
                foreach (var name in files.Keys.Concat(obsolete))
                {
                    string path = CustomArchives.SafePath(root, name);
                    string ready = Path.Combine(staging, name);
                    string backup = File.Exists(path) ? ready + ".bak" : null;
                    if (files.ContainsKey(name))
                    {
                        if (backup == null) File.Move(ready, path);
                        else File.Replace(ready, path, backup);
                    }
                    else if (backup != null) File.Move(path, backup);
                    changed.Add(Tuple.Create(path, backup));
                }
            }
            catch
            {
                discard = false;
                for (int i = changed.Count - 1; i >= 0; i--)
                {
                    var item = changed[i];
                    if (item.Item2 == null) File.Delete(item.Item1);
                    else if (File.Exists(item.Item1)) File.Replace(item.Item2, item.Item1, null);
                    else File.Move(item.Item2, item.Item1);
                }
                discard = true;
                throw;
            }
            finally { if (discard) Directory.Delete(staging, true); }
        }
    }
}
