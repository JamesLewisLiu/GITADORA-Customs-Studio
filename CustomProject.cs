using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    public sealed class ProjectDiagnostic
    {
        public string Source, Reference, File, Replacement;
        public int Level, Measure, Channel, Id, Part, Lane, Volume, Pan;
        public int? BankVolume;
        public double? LinearGain;
        public uint Tick;
        public bool Automatic;

        internal ProjectDiagnostic ForReport()
        {
            var copy = (ProjectDiagnostic)MemberwiseClone();
            copy.Source = CustomHookReport.PublicPath(Source);
            copy.File = CustomHookReport.PublicPath(File);
            copy.Replacement = CustomHookReport.PublicPath(Replacement);
            return copy;
        }
    }

    public sealed class ProjectPhrase
    {
        public int Milliseconds, Type;
    }

    public sealed class ProjectSettings
    {
        public int Version = 1;
        public uint SourceId, TargetId;
        public string Title, Artist, Backing, Preview, Cover, Video, CompatibleVideo, CompatibleVideoHash, Bonus;
        public int OffsetMs;
        public double PreviewStart;
        public bool AcceptMissing, PhraseConfirmed;
        public string[] Charts = new string[0];
        public string[] MediaWarnings = new string[0];
        public ProjectDiagnostic[] Diagnostics = new ProjectDiagnostic[0];
        public ProjectPhrase[] Phrases = { new ProjectPhrase { Type = 1 } };
        public Dictionary<string, Dictionary<string, int>> Ratings = new Dictionary<string, Dictionary<string, int>>();
        public Dictionary<string, string> MdbFields = new Dictionary<string, string>();
        public string NotesXml;
        public string NativeBgm, NativeEvent;
        public uint NativeAudioId;
        public bool EditMode;
        public string EditSource, GameMdbPath, EditMdbXml, EditNotesXml;
        public uint? ResourceSeqId;
        public int? ThemeMovieId;
        public string FirstVersion = "30 29";
        public string[] PartBackings = new string[3];
        public bool[] EditSoundBanks = new bool[2];
        public bool EditBgmChanged;
        public string[] DtxSlots;
        public int DtxVolumeEncoding;
    }

    public sealed class ProjectHistory
    {
        public int Version = 1;
        public string Current, Previous, Recovery;
        public uint? NativeId;
    }

    sealed partial class CustomProject
    {
        internal const string FileName = "project.json";
        const string SnapshotSettings = "settings.json";
        const string SnapshotReceipt = "sha256.json";
        internal readonly string Root;
        internal readonly Document Document;
        internal readonly ProjectSettings Settings;
        internal CustomHookPackage HookPackage { get; set; }
        internal string HookBackupPath { get; private set; }
        internal string Notice { get; private set; }
        internal readonly bool HasRecovery;
        string expectedCurrent, expectedRecovery;
        string lastSignature, savedSignature;
        bool hasXmlFiles;

        internal CustomProject(string root, ProjectSettings settings, Document document, string current, string notice, bool recovery)
        {
            Root = root; Settings = settings; Document = document; expectedCurrent = current; Notice = notice; HasRecovery = recovery;
        }

        internal static string Folder(string path)
        {
            path = Path.GetFullPath(path);
            if (path.Equals(Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择独立的项目目录。");
            path = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (String.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase)) path = Path.GetDirectoryName(path);
            EnsureNoLinks(path);
            return path;
        }

        internal static void EnsureNoLinks(string path)
        {
            var dir = new DirectoryInfo(Path.GetFullPath(path));
            for (; dir != null; dir = dir.Parent)
                if ((dir.Exists || File.Exists(dir.FullName)) && (File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("不能使用链接路径：" + dir.FullName);
        }

        internal static bool Contains(string root, string path)
        {
            root = Path.GetFullPath(root).TrimEnd('\\', '/');
            path = Path.GetFullPath(path).TrimEnd('\\', '/');
            return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        internal static string Publish(string target, Action<string> build)
        {
            EnsureNoLinks(target);
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("目标已存在：" + target);
            string parent = Path.GetDirectoryName(target);
            Directory.CreateDirectory(parent);
            string staging = Path.Combine(parent, ".studio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try { build(staging); Directory.Move(staging, target); return target; }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        }

        internal static CustomProject CreateBlank(string destination, string title, string artist, uint targetId, int instrument, double bpm, int measures)
        {
            if (String.IsNullOrWhiteSpace(title) || targetId > Int32.MaxValue || (instrument != 0 && instrument != 1) ||
                Double.IsNaN(bpm) || bpm < 20 || bpm > 1000 || measures < 1 || measures > 1000)
                throw new InvalidDataException("请检查曲名、目标曲号、乐器、BPM 和小节数。");
            var settings = new ProjectSettings { Title = title.Trim(), Artist = (artist ?? "").Trim(), TargetId = targetId, DtxSlots = new string[0],
                DtxVolumeEncoding = CustomNativeVolume.CurrentEncoding };
            var document = new Document { Sequence = Sequence.New(true, instrument, targetId, bpm, measures, false, null) };
            return Create(Folder(destination), settings, document, null);
        }

        internal static CustomProject Create(string root, ProjectSettings settings, Document document, Action<string> copyAssets)
        {
            CustomProjectVideo.EnsureTheme(settings);
            Publish(root, staging =>
            {
                if (copyAssets != null) copyAssets(staging);
                new CustomProject(staging, settings, document, null, null, false).Save(false);
            });
            return Open(root, false);
        }

        internal static CustomProject Import(DtxZip archive, int song, string destination, uint? sourceId, uint? targetId)
        {
            string root = Folder(destination);
            if (Contains(archive.PathName, root) || Contains(root, archive.PathName))
                throw new InvalidDataException("项目目录必须与导入来源分开。");
            var songs = archive.Songs();
            if (song < 0 && songs.Length != 1) throw new InvalidDataException("来源包含多首歌曲。请用 project-songs 查看并选择歌曲。");
            int index = Math.Max(0, song);
            if (index >= songs.Length) throw new InvalidDataException("歌曲编号超出范围。");
            var inputs = songs[index];
            var document = archive.Convert(inputs);
            var first = inputs[0];
            var options = new PackageOptions();
            CustomCli.Prefill(options, new[] { document });
            var settings = new ProjectSettings { SourceId = sourceId ?? document.Sequence.MusicId,
                TargetId = targetId ?? document.Sequence.MusicId, Title = first.Title, Artist = first.Artist,
                Charts = inputs.Select(d => "source/" + d.Member).ToArray(),
                DtxSlots = document.Sequence.Blocks.Where(chart => chart.Editable).Select(CustomDrumVolume.Slot).ToArray(),
                DtxVolumeEncoding = CustomNativeVolume.CurrentEncoding,
                Diagnostics = inputs.SelectMany(d => d.Diagnostics()).ToArray(), Ratings = options.Difficulty,
                MediaWarnings = archive.MediaWarnings(inputs).Concat(archive.ImportWarnings).Distinct().ToArray() };
            document.Sequence = document.Sequence.WithMusicId(settings.TargetId);
            CustomProjectAudio.MaskUnresolved(document, settings.Diagnostics);
            return Create(root, settings, document, staging =>
            {
                settings.Video = archive.CopySources(staging, inputs);
                settings.Cover = CopyAsset(staging, inputs.Select(d => d.Cover).FirstOrDefault(p => p != null), "cover");
                settings.Preview = CopyAsset(staging, inputs.Select(d => d.Preview).FirstOrDefault(p => p != null), "preview");
                if (document.ImportedPartBackings.Any(pcm => pcm != null))
                {
                    Directory.CreateDirectory(Path.Combine(staging, "assets"));
                    for (int part = 0; part < document.ImportedPartBackings.Length; part++)
                        if (document.ImportedPartBackings[part] != null)
                        {
                            settings.PartBackings[part] = "assets/backing-" + CustomPackage.Parts[part] + ".wav";
                            document.ImportedPartBackings[part].WriteWave(CustomArchives.SafePath(staging, settings.PartBackings[part]));
                        }
                }
                else if (document.ImportedBacking != null)
                {
                    Directory.CreateDirectory(Path.Combine(staging, "assets"));
                    settings.Backing = "assets/backing.wav";
                    document.ImportedBacking.WriteWave(CustomArchives.SafePath(staging, settings.Backing));
                }
            });
        }

        internal static string CopyAsset(string root, string source, string name)
        {
            if (String.IsNullOrEmpty(source)) return null;
            string relative = "assets/" + name + "-" + Guid.NewGuid().ToString("N") + Path.GetExtension(source);
            string output = CustomArchives.SafePath(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            File.Copy(source, output);
            return relative;
        }

        internal string Asset(string relative)
        {
            return relative == null ? null : CustomArchives.SafePath(Root, relative);
        }

        static ProjectHistory ReadHistory(string root)
        {
            var value = CustomPackage.Json().Deserialize<ProjectHistory>(File.ReadAllText(CustomArchives.SafePath(root, FileName)));
            if (value == null || value.Version != 1) throw new InvalidDataException("项目版本不受支持。");
            return value;
        }

        internal static string Sha(byte[] bytes)
        {
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal static string ShaFile(string path)
        {
            // Full package fingerprints include multi-megabyte IFS archives.
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        static string Revision(string root, string token)
        {
            Guid parsed;
            if (!Guid.TryParseExact(token, "N", out parsed)) throw new InvalidDataException("项目版本标识无效。");
            return CustomArchives.SafePath(root, "revisions/" + token);
        }

        static Dictionary<string, byte[]> ReadRevision(string root, string key)
        {
            string path = Revision(root, key);
            var receipt = CustomPackage.Json().Deserialize<Dictionary<string, string>>(File.ReadAllText(CustomArchives.SafePath(path, SnapshotReceipt)));
            if (receipt == null || !receipt.ContainsKey(SnapshotSettings) || !receipt.ContainsKey("chart.sq3") ||
                receipt.Keys.Any(f => f != SnapshotSettings && f != "chart.sq3" && f != "drum.va3" && f != "strings.va3" && !CustomProjectXml.Files.Contains(f)) ||
                (CustomProjectXml.Files.Any(receipt.ContainsKey) && !CustomProjectXml.Files.All(receipt.ContainsKey)))
                throw new InvalidDataException("项目版本清单损坏。");
            var data = new Dictionary<string, byte[]>();
            foreach (var entry in receipt)
            {
                byte[] file = File.ReadAllBytes(CustomArchives.SafePath(path, entry.Key));
                if (!String.Equals(Sha(file), entry.Value, StringComparison.Ordinal))
                    throw new InvalidDataException("项目版本校验失败：" + entry.Key);
                data.Add(entry.Key, file);
            }
            var settings = CustomPackage.Json().Deserialize<ProjectSettings>(Encoding.UTF8.GetString(data[SnapshotSettings]));
            if (settings == null || settings.Version != 1) throw new InvalidDataException("项目设置版本不受支持。");
            data[SnapshotSettings] = CustomPackage.JsonBytes(settings);
            return data;
        }

        static Dictionary<string, byte[]> TryRevision(string root, string key)
        {
            if (key == null) return null;
            try { return ReadRevision(root, key); }
            catch (Exception e)
            {
                if (!(e is IOException || e is InvalidDataException || e is ArgumentException || e is InvalidOperationException)) throw;
                return null;
            }
        }

        internal static CustomProject Open(string path, bool recover)
        {
            string root = Folder(path);
            if (!File.Exists(Path.Combine(root, FileName)))
                throw new InvalidDataException("该目录不是工作台项目。请新建项目或从 DTX 导入到独立目录后再打开。");
            var history = ReadHistory(root);
            var current = TryRevision(root, history.Current);
            var autosave = TryRevision(root, history.Recovery);
            var data = recover && autosave != null ? autosave : current ?? TryRevision(root, history.Previous) ?? autosave;
            if (data == null) throw new InvalidDataException("项目没有有效的保存版本。");
            var settings = CustomPackage.Json().Deserialize<ProjectSettings>(Encoding.UTF8.GetString(data[SnapshotSettings]));
            if (settings == null || settings.Version != 1) throw new InvalidDataException("项目设置版本不受支持。");
            var seq = Sequence.Read(data["chart.sq3"]);
            var document = new Document { Name = "项目谱面.sq3", Sequence = seq, Source = Path.Combine(root, FileName),
                Phrases = ToPhrases(settings) };
            foreach (var item in new[] { settings.Backing, settings.Preview, settings.Cover, settings.Video, settings.CompatibleVideo, settings.Bonus }
                .Concat(settings.PartBackings ?? new string[0]).Concat(settings.Charts).Concat(settings.Diagnostics.Select(d => d.Replacement)).Where(s => s != null))
                if (!File.Exists(CustomArchives.SafePath(root, item))) throw new FileNotFoundException("项目缺少素材：" + item);
            if (settings.Backing != null) document.ImportedBacking = CustomAudio.Read(CustomArchives.SafePath(root, settings.Backing));
            if (settings.PartBackings != null)
                for (int part = 0; part < Math.Min(3, settings.PartBackings.Length); part++)
                    if (settings.PartBackings[part] != null) document.ImportedPartBackings[part] = CustomAudio.Read(CustomArchives.SafePath(root, settings.PartBackings[part]));
            byte[] bytes;
            if (data.TryGetValue("drum.va3", out bytes)) document.SoundBanks[0] = new SoundBank(bytes, true, "drum.va3");
            if (data.TryGetValue("strings.va3", out bytes)) document.SoundBanks[1] = new SoundBank(bytes, true, "strings.va3");
            document.MarkSaved();
            string notice = data == autosave ? "已载入自动保存版本。" : current == null ? "当前版本损坏，已载入上一有效版本。" : null;
            string activeSignature = Signature(data);
            var project = new CustomProject(root, settings, document, history.Current, notice, autosave != null && data != autosave) {
                lastSignature = activeSignature, savedSignature = data == current ? activeSignature : current == null ? null : Signature(current),
                expectedRecovery = history.Recovery,
                hasXmlFiles = current != null && CustomProjectXml.Files.All(current.ContainsKey) && history.NativeId.HasValue };
            project.hasXmlFiles = project.hasXmlFiles && CustomProjectNative.HasLayout(project);
            if (settings.NativeBgm != null && document.ImportedBacking == null)
                CustomProjectNative.AttachBacking(project);
            if (data == current && history.NativeId == settings.TargetId) CustomProjectNative.ApplyExternalFiles(project, data);
            CustomProjectVideo.EnsureTheme(settings);
            if (settings.EditMode) CustomEditProject.RestoreAudio(project);
            string volumeNotice = CustomNativeVolume.Upgrade(settings, document);
            if (volumeNotice != null) project.Notice = String.IsNullOrEmpty(project.Notice) ? volumeNotice : project.Notice + Environment.NewLine + volumeNotice;
            return project;
        }

        internal static PhraseSection[] ToPhrases(ProjectSettings settings)
        {
            return settings.Phrases.Select((p, i) => new PhraseSection(i + 1, p.Milliseconds, p.Type)).ToArray();
        }

        internal static void ValidatePhrases(ProjectPhrase[] segments)
        {
            int previous = -1;
            if (segments.Length < 1 || segments.Length > 16) throw new InvalidDataException("Phrase 需要 1–16 个段落。");
            foreach (var segment in segments)
            {
                if (segment.Milliseconds <= previous || segment.Type < 0 || segment.Type > Byte.MaxValue)
                    throw new InvalidDataException("Phrase 时间应为递增的非负毫秒值，类型范围为 0–255。");
                previous = segment.Milliseconds;
            }
        }

        static string Signature(Dictionary<string, byte[]> files, Dictionary<string, string> receipt = null)
        {
            var entries = new List<string>();
            foreach (var file in files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (CustomProjectXml.Files.Contains(file.Key)) continue;
                string digest = Sha(file.Value);
                if (receipt != null) receipt.Add(file.Key, digest);
                entries.Add(file.Key + ":" + digest);
            }
            return String.Join(",", entries);
        }

        Dictionary<string, byte[]> Snapshot()
        {
            var files = new Dictionary<string, byte[]> {
                { SnapshotSettings, CustomPackage.JsonBytes(Settings) },
                { "chart.sq3", Document.Sequence.WithMusicId(Settings.TargetId).Encode() }
            };
            if (Document.SoundBanks[0] != null) files.Add("drum.va3", Document.SoundBanks[0].Bytes);
            if (Document.SoundBanks[1] != null) files.Add("strings.va3", Document.SoundBanks[1].Bytes);
            return files;
        }

        internal bool HasChanges() { return Signature(Snapshot()) != savedSignature; }

        internal void MarkHookPackageSaved()
        {
            savedSignature = Signature(Snapshot());
            Document.MarkSaved();
        }

        internal void Save(bool automatic, Action beforePublish = null)
        {
            if (HookPackage != null)
            {
                if (automatic) return;
                HookBackupPath = CustomHookPackageSave.Save(HookPackage) ?? HookBackupPath;
                MarkHookPackageSaved();
                return;
            }
            if (!automatic) CustomProjectNative.StashBacking(this);
            var files = Snapshot();
            var receipt = new Dictionary<string, string>();
            string signature = Signature(files, receipt);
            if (automatic && signature == lastSignature) return;
            if (!automatic && signature == savedSignature && expectedRecovery == null && hasXmlFiles && CustomProjectNative.HasLayout(this)) return;
            foreach (var file in CustomProjectXml.Files)
            {
                byte[] xml = CustomProjectXml.Bytes(CustomProjectXml.Get(this, file));
                files.Add(file, xml);
                receipt.Add(file, Sha(xml));
            }
            using (var lease = new FileStream(CustomArchives.SafePath(Root, ".save.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                string pointer = CustomArchives.SafePath(Root, FileName);
                var history = File.Exists(pointer) ? ReadHistory(Root) : new ProjectHistory();
                if (expectedCurrent != history.Current || expectedRecovery != history.Recovery)
                    throw new IOException("项目已在另一个窗口保存，请重新打开。");
                string key = Guid.NewGuid().ToString("N");
                string folder = Revision(Root, key);
                Publish(folder, staging =>
                {
                    foreach (var file in files) Editor.WriteFileAtomically(CustomArchives.SafePath(staging, file.Key), file.Value);
                    Editor.WriteFileAtomically(Path.Combine(staging, SnapshotReceipt), CustomPackage.JsonBytes(receipt));
                });
                if (beforePublish != null) beforePublish();
                var obsolete = new[] { history.Current, history.Previous, history.Recovery };
                if (automatic) history.Recovery = key;
                else
                {
                    var previous = TryRevision(Root, history.Current);
                    CustomProjectNative.Write(this, history.NativeId ?? (Settings.NativeBgm == null ? (uint?)null : Settings.NativeAudioId), previous);
                    if (previous != null) history.Previous = history.Current;
                    history.Current = key;
                    history.Recovery = null;
                    history.NativeId = Settings.TargetId;
                }
                Editor.WriteFileAtomically(pointer, CustomPackage.JsonBytes(history));
                expectedCurrent = history.Current;
                expectedRecovery = history.Recovery;
                lastSignature = signature;
                if (!automatic) { savedSignature = signature; hasXmlFiles = true; Document.MarkSaved(); }
                foreach (var old in obsolete.Where(t => t != null && t != history.Current && t != history.Previous && t != history.Recovery).Distinct())
                    try { Directory.Delete(Revision(Root, old), true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (InvalidDataException) { }
            }
        }
    }
}
