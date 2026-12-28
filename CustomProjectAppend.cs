using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    sealed partial class CustomProject
    {
        internal static CustomProject Append(CustomProject current, DtxZip archive, int song, bool replace = false)
        {
            if (current == null) throw new InvalidDataException("请先打开或创建要追加的项目。");
            if (Contains(archive.PathName, current.Root) || Contains(current.Root, archive.PathName))
                throw new InvalidDataException("追加来源必须与项目目录分开。");
            var songs = archive.Songs();
            if (song < 0 && songs.Length != 1) throw new InvalidDataException("来源包含多首歌曲，请先选择要追加的歌曲。");
            int index = Math.Max(0, song);
            if (index >= songs.Length) throw new InvalidDataException("歌曲编号超出范围。");
            var existing = new HashSet<string>(current.Document.Sequence.Blocks.Where(b => b.Editable).Select(AppendSlot));
            var inputs = songs[index].Where(input => replace || input.Parts.Any(part => !existing.Contains(AppendSlot(part, input.SuggestedDifficulty)))).ToArray();
            if (inputs.Length == 0) return current;
            var incoming = archive.Convert(inputs);
            var allDiagnostics = inputs.SelectMany(input => input.Diagnostics()).ToArray();
            CustomProjectAudio.MaskUnresolved(incoming, allDiagnostics);
            var added = incoming.Sequence.Blocks.Where(b => b.Editable && (replace || !existing.Contains(AppendSlot(b)))).ToArray();
            if (added.Length == 0) return current;
            var duplicate = added.GroupBy(AppendSlot).FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null) throw new InvalidDataException("追加来源包含重复乐器与难度：" + duplicate.Key);
            var accepted = new HashSet<string>(added.Select(AppendSlot));
            incoming.Sequence = Sequence.Combine(current.Settings.TargetId, incoming.Sequence.Blocks.First(b => b.Kind == 1), added);
            var settings = CustomPackage.Json().Deserialize<ProjectSettings>(Encoding.UTF8.GetString(CustomPackage.JsonBytes(current.Settings)));
            settings.DtxSlots = CustomDrumVolume.DtxSlots(current).Concat(added.Select(CustomDrumVolume.Slot)).Distinct().ToArray();
            var document = new Document { Name = current.Document.Name, Source = Path.Combine(current.Root, FileName),
                OriginalMusicId = current.Document.OriginalMusicId, Sequence = Sequence.Read(current.Document.Sequence.Encode()),
                ImportedBacking = current.Document.ImportedBacking, Phrases = ToPhrases(settings), ImportedDtx = true,
                Backing = current.Document.Backing, Bank = current.Document.Bank, BaseBacking = current.Document.BaseBacking,
                IfsBacking = current.Document.IfsBacking, DrumDefaults = current.Document.DrumDefaults, LooseBankPath = current.Document.LooseBankPath };
            CustomNativeVolume.Upgrade(settings, document);
            settings.DtxVolumeEncoding = CustomNativeVolume.CurrentEncoding;
            for (int family = 0; family < document.SoundBanks.Length; family++)
            {
                var bank = CurrentAppendBank(current, family, added);
                if (bank != null) document.SoundBanks[family] = new SoundBank((byte[])bank.Bytes.Clone(), true, bank.Name);
            }
            bool aligned = CustomDtxTiming.Align(new[] { document, incoming }, document);
            added = incoming.Sequence.Blocks.Where(b => b.Editable).ToArray();
            foreach (bool strings in added.Select(b => b.Strings).Distinct())
            {
                int family = strings ? 1 : 0;
                Dictionary<uint, uint> map;
                var originalBank = document.SoundBanks[family];
                var needed = new HashSet<uint>(added.Where(chart => chart.Strings == strings)
                    .SelectMany(chart => chart.Events.Where(chart.IsNote).Select(chart.Sound)));
                var mergedBank = AppendBank(originalBank, incoming.SoundBanks[family], strings, needed, out map);
                document.SoundBanks[family] = mergedBank;
                if (settings.EditMode && !Object.ReferenceEquals(originalBank, mergedBank) && mergedBank != null)
                    settings.EditSoundBanks[family] = true;
                foreach (var chart in added.Where(b => b.Strings == strings))
                    chart.Events = chart.Events.Select(note =>
                    {
                        uint id;
                        if (!chart.IsNote(note) || chart.Sound(note) == 0 || !map.TryGetValue(chart.Sound(note), out id)) return note;
                        var bytes = (byte[])note.Bytes.Clone();
                        Sequence.Write(bytes, 32, id);
                        return new Event(bytes);
                    }).ToArray();
            }
            var retained = document.Sequence.Blocks.Where(b => b.Editable && (!replace || !accepted.Contains(AppendSlot(b))));
            var charts = retained.Concat(added).OrderBy(b => b.Part).ThenBy(b => b.Level).ToArray();
            document.Sequence = Sequence.Combine(settings.TargetId, document.Sequence.Blocks.First(b => b.Kind == 1), charts);
            if (settings.NotesXml != null)
            {
                var oldNotes = CustomProjectXml.ParseText(settings.NotesXml);
                oldNotes.Element("music_id").Value = settings.TargetId.ToString(CultureInfo.InvariantCulture);
                settings.NotesXml = new NotesInfo(settings.TargetId, added, true).Merge(new XDocument(new XElement("seq_xg", oldNotes)))
                    .Root.Element("seq_info").ToString(SaveOptions.DisableFormatting);
            }
            var ratings = new PackageOptions();
            CustomCli.Prefill(ratings, new[] { incoming });
            foreach (var chart in added)
            {
                string part = CustomPackage.Parts[chart.Part], level = CustomPackage.Levels[chart.Level];
                Dictionary<string, int> values;
                if (!settings.Ratings.TryGetValue(part, out values)) settings.Ratings.Add(part, values = new Dictionary<string, int>());
                Dictionary<string, int> from;
                int rating;
                values[level] = ratings.Difficulty.TryGetValue(part, out from) && from.TryGetValue(level, out rating) ? rating : 100;
            }
            string token = Guid.NewGuid().ToString("N"), prefix = "source/import-" + token;
            settings.Charts = settings.Charts.Concat(inputs.Select(input => prefix + "/" + input.Member)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var diagnostics = allDiagnostics.Where(item => item.Part < 0 || accepted.Contains(AppendSlot(item.Part, item.Level))).ToArray();
            foreach (var diagnostic in diagnostics) diagnostic.Source = prefix + "/" + diagnostic.Source;
            settings.Diagnostics = settings.Diagnostics.Where(item => !replace || item.Part < 0 || !accepted.Contains(AppendSlot(item.Part, item.Level)))
                .Concat(diagnostics).ToArray();
            settings.MediaWarnings = settings.MediaWarnings.Concat(archive.MediaWarnings(inputs)).Concat(aligned ? new[] {
                "追加谱面使用不同的节拍网格，已保留音符绝对时间并映射到当前项目网格。" } : new string[0]).Distinct().ToArray();
            var candidate = new CustomProject(current.Root, settings, document, current.expectedCurrent, current.Notice, current.HasRecovery) {
                expectedRecovery = current.expectedRecovery, lastSignature = current.lastSignature,
                savedSignature = current.savedSignature, hasXmlFiles = current.hasXmlFiles };
            string staging = SafeAppendPath(current.Root, ".append-" + token);
            var promoted = new List<string>();
            Directory.CreateDirectory(staging);
            bool committed = false;
            try
            {
                string video = archive.CopySources(staging, inputs, prefix);
                if (settings.Video == null) settings.Video = video;
                if (settings.Cover == null) settings.Cover = CopyAsset(staging, inputs.Select(input => input.Cover).FirstOrDefault(path => path != null), "cover");
                if (settings.Preview == null) settings.Preview = CopyAsset(staging, inputs.Select(input => input.Preview).FirstOrDefault(path => path != null), "preview");
                var oldParts = new HashSet<int>(current.Document.Sequence.Blocks.Where(b => b.Editable).Select(b => b.Part));
                for (int part = 0; part < 3; part++)
                {
                    var original = current.Document.ImportedPartBackings[part] ?? (oldParts.Contains(part) ? current.Document.ImportedBacking : null);
                    document.ImportedPartBackings[part] = original;
                    if (settings.PartBackings[part] == null && original != null && settings.Backing != null)
                        settings.PartBackings[part] = settings.Backing;
                    if (!added.Any(chart => chart.Part == part)) continue;
                    var backing = incoming.ImportedPartBackings[part] ?? incoming.ImportedBacking;
                    if (backing == null) continue;
                    if (settings.EditMode && original == null)
                    {
                        var chart = added.First(block => block.Part == part);
                        original = current.Document.ReadBacking(chart);
                    }
                    if (settings.EditMode ? CustomDtxBacking.Equal(original, backing) : original != null)
                    {
                        if (!settings.EditMode && !CustomDtxBacking.Equal(original, backing))
                            settings.MediaWarnings = settings.MediaWarnings.Concat(new[] {
                                "追加的 " + CustomPackage.Parts[part] + " 伴奏与当前项目不同，已保留现有伴奏；可在项目设置中指定统一底轨。"
                            }).Distinct().ToArray();
                        continue;
                    }
                    string relative = "assets/backing-" + token + "-" + part.ToString(CultureInfo.InvariantCulture) + ".wav";
                    string file = SafeAppendPath(staging, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    backing.WriteWave(file);
                    settings.PartBackings[part] = relative;
                    document.ImportedPartBackings[part] = backing;
                    if (settings.EditMode) settings.EditBgmChanged = true;
                }
                var backgrounds = charts.GroupBy(chart => chart.Part).Select(group => document.ReadBacking(group.First())).ToArray();
                if (!settings.EditMode && backgrounds.Length != 0 && backgrounds.All(pcm => pcm != null && CustomDtxBacking.Equal(backgrounds[0], pcm)))
                {
                    var common = backgrounds[0];
                    string relative = settings.Backing;
                    if (relative == null || !CustomDtxBacking.Equal(document.ImportedBacking, common))
                        relative = Enumerable.Range(0, 3).Where(part => settings.PartBackings[part] != null &&
                            CustomDtxBacking.Equal(document.ImportedPartBackings[part], common)).Select(part => settings.PartBackings[part]).FirstOrDefault();
                    if (relative == null)
                    {
                        relative = "assets/backing-" + token + "-shared.wav";
                        string file = SafeAppendPath(staging, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(file));
                        common.WriteWave(file);
                    }
                    document.ImportedBacking = common;
                    settings.Backing = relative;
                    Array.Clear(document.ImportedPartBackings, 0, document.ImportedPartBackings.Length);
                    Array.Clear(settings.PartBackings, 0, settings.PartBackings.Length);
                }
                else if (!settings.EditMode && document.ImportedPartBackings.Any(pcm => pcm != null))
                {
                    document.ImportedBacking = null;
                    settings.Backing = null;
                }
                var usedAssets = new HashSet<string>(new[] { settings.Backing, settings.Cover, settings.Preview, settings.Video }
                    .Concat(settings.PartBackings).Where(path => path != null).Select(path => path.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
                string stagedAssets = SafeAppendPath(staging, "assets");
                if (Directory.Exists(stagedAssets))
                    foreach (string file in Directory.GetFiles(stagedAssets, "*", SearchOption.AllDirectories))
                        if (!usedAssets.Contains(file.Substring(staging.Length + 1).Replace('\\', '/'))) File.Delete(file);
                foreach (string file in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
                {
                    string relative = file.Substring(staging.Length + 1);
                    string output = SafeAppendPath(current.Root, relative);
                    EnsureNoLinks(output);
                    Directory.CreateDirectory(Path.GetDirectoryName(output));
                    File.Move(file, output);
                    promoted.Add(output);
                }
                candidate.Save(false);
                committed = true;
                return candidate;
            }
            finally
            {
                if (!committed)
                    foreach (string file in promoted) if (File.Exists(file)) File.Delete(file);
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                string copiedSource = SafeAppendPath(current.Root, prefix);
                if (!committed && Directory.Exists(copiedSource) && !Directory.GetFiles(copiedSource, "*", SearchOption.AllDirectories).Any())
                    Directory.Delete(copiedSource, true);
            }
        }

        static string AppendSlot(SequenceBlock block) { return AppendSlot(block.Part, block.Level); }
        static string AppendSlot(int part, int level) { return part.ToString(CultureInfo.InvariantCulture) + ":" + level.ToString(CultureInfo.InvariantCulture); }

        static string SafeAppendPath(string root, string relative)
        {
            return CustomArchives.SafePath(root, relative.Replace('\\', '/'));
        }

        static SoundBank CurrentAppendBank(CustomProject current, int family, SequenceBlock[] incoming)
        {
            var bank = current.Document.SoundBanks[family];
            if (bank != null || !current.Settings.EditMode) return bank;
            var chart = current.Document.Sequence.Blocks.FirstOrDefault(block => block.Editable && (block.Strings ? 1 : 0) == family)
                ?? incoming.FirstOrDefault(block => (block.Strings ? 1 : 0) == family);
            if (chart == null) return null;
            var read = current.Document.Bank == null ? null : current.Document.Bank(chart);
            if (read != null) return new SoundBank(read(), true, family == 0 ? "drum.va3" : "strings.va3");
            if (!String.IsNullOrEmpty(current.Settings.EditSource) && File.Exists(current.Settings.EditSource))
                foreach (var source in Editor.ReadPath(current.Settings.EditSource))
                {
                    read = source.Bank == null ? null : source.Bank(chart);
                    if (read != null) return new SoundBank(read(), true, family == 0 ? "drum.va3" : "strings.va3");
                }
            if (current.Document.Sequence.Blocks.Any(block => block.Editable && (block.Strings ? 1 : 0) == family &&
                block.Events.Any(note => block.IsNote(note) && block.Sound(note) != 0)))
                throw new InvalidDataException("找不到原游戏音色库，无法安全追加到 EDIT 项目。");
            return null;
        }

        static SoundBank AppendBank(SoundBank original, SoundBank incoming, bool strings, HashSet<uint> needed, out Dictionary<uint, uint> map)
        {
            var unchanged = original;
            if (original != null)
            {
                var normalized = CustomNativeVolume.ModernizeBank(original.Bytes);
                if (!Object.ReferenceEquals(normalized, original.Bytes)) original = new SoundBank(normalized, true, original.Name);
            }
            map = new Dictionary<uint, uint>();
            if (incoming == null) return unchanged;
            var used = new HashSet<int>(original == null ? Enumerable.Empty<int>() : original.Decoder.Samples.Select(sample => sample.Id));
            var hashes = new Dictionary<string, int>(StringComparer.Ordinal);
            if (original != null)
                foreach (var sample in original.Decoder.Samples.Where(sample => sample.Valid && sample.Id > 0 && sample.Id <= 0xffef))
                {
                    string hash = AppendSampleHash(original, sample);
                    if (!hashes.ContainsKey(hash)) hashes.Add(hash, sample.Id);
                }
            var additions = new List<Tuple<byte[], byte[]>>();
            foreach (var sample in incoming.Decoder.Samples.Where(sample => sample.Valid && sample.Id != 0 && needed.Contains((uint)sample.Id)))
            {
                string hash = AppendSampleHash(incoming, sample);
                int id;
                if (!hashes.TryGetValue(hash, out id))
                {
                    id = sample.Id;
                    if (id < 1 || id > 0xffef || used.Contains(id))
                        id = Enumerable.Range(1, 0xffef).FirstOrDefault(number => !used.Contains(number));
                    if (id == 0) throw new InvalidDataException("追加音色超出游戏的 ID 范围。");
                    used.Add(id);
                    hashes.Add(hash, id);
                    var record = AppendSampleRecord(incoming, sample);
                    Sequence.Write(record, 4, (uint)sample.Size);
                    Sequence.WriteShort(record, 26, (uint)id);
                    var data = new byte[sample.Size];
                    Buffer.BlockCopy(incoming.Bytes, sample.Offset, data, 0, data.Length);
                    additions.Add(Tuple.Create(record, data));
                }
                map[(uint)sample.Id] = (uint)id;
            }
            if (additions.Count == 0) return unchanged;
            byte[] before = original == null ? DtxAudio.CreateBank(new DtxAudio.Sample[0], strings) : original.Bytes;
            int count = Bin.Int(before, 8), directory = Bin.Int(before, 20), payload = Bin.Int(before, 24);
            int insertion = directory + 64 * count, gap = additions.Count * 64;
            using (var body = new MemoryStream())
            {
                body.Write(before, payload, before.Length - payload);
                foreach (var item in additions)
                {
                    int padding = (16 - (int)(body.Length % 16)) % 16;
                    for (int i = 0; i < padding; i++) body.WriteByte(0);
                    Sequence.Write(item.Item1, 0, (uint)body.Length);
                    body.Write(item.Item2, 0, item.Item2.Length);
                }
                var bytes = new byte[checked(payload + gap + (int)body.Length)];
                Buffer.BlockCopy(before, 0, bytes, 0, insertion);
                Buffer.BlockCopy(before, insertion, bytes, insertion + gap, payload - insertion);
                if (original != null)
                    foreach (var sample in original.Decoder.Samples.Where(sample => sample.Valid))
                    {
                        int record = directory + original.Decoder.Samples.IndexOf(sample) * 64;
                        if (Bin.Int(before, record + 4) > sample.Size) Sequence.Write(bytes, record + 4, (uint)sample.Size);
                    }
                for (int i = 0; i < additions.Count; i++) Buffer.BlockCopy(additions[i].Item1, 0, bytes, insertion + 64 * i, 64);
                Buffer.BlockCopy(body.GetBuffer(), 0, bytes, payload + gap, (int)body.Length);
                Sequence.Write(bytes, 8, (uint)(count + additions.Count));
                Sequence.Write(bytes, 24, (uint)(payload + gap));
                return new SoundBank(bytes, true, strings ? "strings.va3" : "drum.va3");
            }
        }

        static byte[] AppendSampleRecord(SoundBank bank, Sample sample)
        {
            var bytes = new byte[64];
            Buffer.BlockCopy(bank.Bytes, Bin.Int(bank.Bytes, 20) + bank.Decoder.Samples.IndexOf(sample) * 64, bytes, 0, bytes.Length);
            return bytes;
        }

        static string AppendSampleHash(SoundBank bank, Sample sample)
        {
            var record = AppendSampleRecord(bank, sample);
            Array.Clear(record, 0, 4);
            Sequence.Write(record, 4, (uint)sample.Size);
            Array.Clear(record, 26, 2);
            Array.Clear(record, 32, 32);
            var bytes = new byte[checked(record.Length + sample.Size)];
            Buffer.BlockCopy(record, 0, bytes, 0, record.Length);
            Buffer.BlockCopy(bank.Bytes, sample.Offset, bytes, record.Length, sample.Size);
            return Sha(bytes);
        }
    }
}
