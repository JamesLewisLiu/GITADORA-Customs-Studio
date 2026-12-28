using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    internal enum HookExportMode { Edit, Custom }

    static class CustomHookExport
    {
        internal const string EditProjectRequired = "EDIT 包需要基于原曲建立的 EDIT 项目。";
        internal const string CustomProjectRequired = "自制包需要具备完整素材的自制项目。";
        internal const string PackedChartStorage = "seq_ifs";
        const string Schema = "music_id:s32 xg_diff_list:u16:15 ej_diff_list:u16:8 seq_flag:u16 xg_seq_flag:u16 contain_stat:u8:2 " +
            "first_ver:u8:2 b_long:bool b_eemall:bool bpm:u16 bpm2:u16 title_ascii:str order_ascii:u16 order_kana:u16 category_kana:s8 " +
            "artist_title_ascii:str artist_order_ascii:u16 artist_order_kana:u16 artist_category_kana:s8 xg_secret:u8:2 xg_b_session:bool " +
            "speed:u8 life:u8 gf_ofst:s8 dm_ofst:s8 origin:u8 music_type:u8 genre:u8 xg_active_effect_type:u8 xg_movie_disp_type:u8 " +
            "xg_movie_disp_id:s8 is_remaster:u8 is_livesound:u8 title_name:str artist_name:str license_disp:u8 default_music:u8:2 " +
            "disable_area:u8:4 type_category:u32 data_ver:u16 seq_id:s32 is_classic_seq:u8 is_enjoy_seq:u8";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal static XElement CatalogTemplate()
        {
            return new XElement("mdb", new XElement("mdb_data", Schema.Split(' ').Select(field =>
            {
                var columns = field.Split(':');
                var entry = new XElement(columns[0], new XAttribute("__type", columns[1]));
                if (columns.Length == 3) entry.SetAttributeValue("__count", columns[2]);
                return entry;
            })));
        }

        internal static void SetVideo(CustomProject project, string input, string ffprobe)
        {
            if (!Path.GetExtension(input).Equals(".wmv", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("兼容视频需使用 .wmv 扩展名。");
            string sha = CustomProject.ShaFile(input);
            var info = new ProcessStartInfo(Path.GetFullPath(ffprobe),
                "-v error -select_streams v:0 -show_entries stream=codec_name,codec_tag_string:format=format_name -of default=nw=1 \"" +
                Path.GetFullPath(input) + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            string result;
            using (var process = Process.Start(info))
            {
                result = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidDataException("无法验证视频。");
            }
            var fields = result.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (!fields.Contains("codec_name=vc1") || !fields.Contains("codec_tag_string=WVC1") || !fields.Contains("format_name=asf"))
                throw new InvalidDataException("Hook 视频需要 ASF/WMV 容器中的 WVC1。");
            string relative = CustomProject.CopyAsset(project.Root, input, "verified-video");
            if (sha != CustomProject.ShaFile(project.Asset(relative))) throw new IOException("验证期间视频文件发生变化。");
            project.Settings.CompatibleVideo = relative;
            project.Settings.CompatibleVideoHash = sha;
        }

        internal static void ValidateMode(CustomProject project, HookExportMode mode)
        {
            switch (mode)
            {
                case HookExportMode.Edit:
                    if (!project.Settings.EditMode) throw new InvalidDataException(EditProjectRequired);
                    CustomEditProject.Validate(project);
                    break;
                case HookExportMode.Custom:
                    if (project.Settings.EditMode) throw new InvalidDataException(CustomProjectRequired);
                    break;
                default: throw new ArgumentOutOfRangeException("mode");
            }
        }

        internal static string Export(CustomProject project, string destination, bool acceptMissing = false, HookExportMode? mode = null)
        {
            var s = project.Settings;
            var selectedMode = mode ?? (s.EditMode ? HookExportMode.Edit : HookExportMode.Custom);
            ValidateMode(project, selectedMode);
            string id = s.TargetId.ToString(Invariant);
            string root = Path.GetFullPath(destination);
            string target = Path.Combine(root, "customs", id);
            if (CustomProject.Contains(project.Root, root) || CustomProject.Contains(project.Root, target) ||
                CustomProject.Contains(target, project.Root))
                throw new InvalidDataException("Hook 输出必须与项目分开。");
            CustomProject.EnsureNoLinks(target);
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("已存在 Hook 曲包 " + target);
            var unresolved = s.Diagnostics.Where(d => d.Replacement == null).ToArray();
            bool acceptedMissing = s.AcceptMissing || acceptMissing;
            if (unresolved.Length != 0 && !acceptedMissing)
                throw new InvalidDataException("项目有缺音。请修复或明确接受后再导出。");
            if (s.TargetId == 0 || s.TargetId > Int32.MaxValue) throw new InvalidDataException("请填写正 s32 目标曲号。");
            if (s.OffsetMs < 0 || s.OffsetMs > 30000) throw new InvalidDataException("时间偏移必须为 0–30000 毫秒。");
            CustomProject.ValidatePhrases(s.Phrases);
            if (selectedMode == HookExportMode.Edit) return ExportEdit(project, target);
            var document = project.Document;
            var extra = new List<string>(s.MediaWarnings);
            if (unresolved.Length != 0) extra.Add("Accepted " + unresolved.Length.ToString(Invariant) + " missing audio references.");
            if (!s.PhraseConfirmed) extra.Add(CustomHookReport.PendingPhrase);
            var charts = document.Sequence.Blocks.Where(b => b.Editable).ToArray();
            if (s.NotesXml != null) CustomProjectXml.NotesForHook(project, new[] { document.Sequence.WithMusicId(s.TargetId) });
            foreach (var chart in charts)
            {
                var bank = document.SoundBanks[chart.Strings ? 1 : 0];
                var missing = chart.Events.Where(chart.IsNote).Select(chart.Sound).Where(tone => tone != 0 &&
                    (bank == null || bank.Find(tone) == null)).Distinct().ToArray();
                if (missing.Length != 0) throw new InvalidDataException(chart.Label + " 含未关联的音色 ID：" + String.Join(", ", missing));
            }
            var output = Shifted(document, s);
            CustomDrumVolume.Report drumVolume;
            output.Sequence = CustomDrumVolume.ForHook(project, output.Sequence, out drumVolume);
            var options = new PackageOptions { MusicId = s.TargetId, Title = s.Title, Artist = s.Artist, Preview = project.Asset(s.Preview),
                PreviewStart = s.PreviewStart, Bonus = project.Asset(s.Bonus), Warnings = extra,
                Difficulty = s.Ratings.ToDictionary(p => p.Key, p => new Dictionary<string, int>(p.Value)) };
            var files = CustomPackage.BuildFiles(new[] { output }, options, true);
            var seq = new Dictionary<string, byte[]>();
            var bgm = new Dictionary<string, byte[]>();
            var official = new List<Sequence>();
            foreach (var file in files)
            {
                if (file.Key.EndsWith(".sq3", StringComparison.Ordinal))
                {
                    var chartFile = Sequence.Read(file.Value);
                    CustomNativeVolume.Validate(chartFile);
                    if (chartFile.MusicId != s.TargetId) throw new InvalidDataException("SQ3 曲号和导出目录不一致。");
                    string suffix = file.Key.StartsWith("d", StringComparison.Ordinal) ? "d" : "g";
                    var bank = new SoundBank(files["spu" + id + suffix + ".va3"], true, suffix);
                    foreach (var block in chartFile.Blocks.Where(b => b.Editable))
                        if (block.Events.Where(block.IsNote).Any(e => block.Sound(e) != 0 && bank.Find(block.Sound(e)) == null))
                            throw new InvalidDataException("最终 SQ3 含无效的音色引用。");
                    official.Add(chartFile);
                    seq.Add(file.Key, chartFile.Encode());
                }
                else if (file.Key.EndsWith(".va3") || file.Key.EndsWith(".ev2")) seq.Add(file.Key, file.Value);
                else if (file.Key.EndsWith(".bin")) bgm.Add(file.Key, file.Value);
            }
            if (CustomProjectNative.KeepBgm(s) && s.OffsetMs == 0) bgm = CustomProjectNative.NativeBgm(project);
            if (drumVolume != null && drumVolume.limited_notes != 0)
                extra.Add("Clamped " + drumVolume.limited_notes.ToString(Invariant) + " out-of-range legacy DTX volume values to 127.");
            byte[] nativeEvent = CustomProjectNative.EventFile(s);
            if (nativeEvent != null) seq["event" + id + ".ev2"] = nativeEvent;
            var mdb = CustomProjectXml.Mdb(s, official.SelectMany(f => f.Blocks));
            var notes = CustomProjectXml.NotesForHook(project, official);
            var phrases = CustomProjectXml.Phrase(s, s.OffsetMs);
            var cover = s.Cover == null ? null : File.ReadAllBytes(project.Asset(s.Cover));
            if (cover == null || cover.Length < 8 || !cover.Take(8).SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }))
                throw new InvalidDataException("请选择单张源 PNG 封面。");
            string video = project.Asset(s.CompatibleVideo);
            if (video != null && CustomProject.ShaFile(video) != s.CompatibleVideoHash)
                throw new InvalidDataException("兼容视频已变化，请重新验证。");
            return CustomProject.Publish(target, staging =>
            {
                mdb.Save(Path.Combine(staging, "mdb.xml"));
                notes.Save(Path.Combine(staging, "notes_info.xml"));
                phrases.Save(Path.Combine(staging, "phrase_address_list.xml"));
                File.WriteAllBytes(Path.Combine(staging, "m" + id + "_seq.ifs"), CustomArchives.CreateIfs(seq));
                File.WriteAllBytes(Path.Combine(staging, "m" + id + "_bgm.ifs"), CustomArchives.CreateIfs(bgm));
                File.WriteAllBytes(Path.Combine(staging, "cover.png"), cover);
                if (video != null) File.Copy(video, Path.Combine(staging, "mv" + id + ".wmv"));
                var receipt = new { project_mode = "custom", chart_storage = PackedChartStorage,
                    source_id = s.SourceId, target_id = s.TargetId, title = s.Title, artist = s.Artist,
                    source_video = CustomHookReport.PublicPath(s.Video), verified_game_video = video == null ? null : "mv" + id + ".wmv",
                    theme_movie = video == null ? CustomProjectVideo.ThemeFile(s) : null,
                    video_status = video != null ? "verified_wvc1" : s.ThemeMovieId.HasValue ? "game_theme" : s.Video != null ? "source_only_not_exported" : "not_exported",
                    phrase_status = s.PhraseConfirmed ? "confirmed" : "needs_confirmation",
                    missing_audio = s.Diagnostics.Select(item => item.ForReport()).ToArray(),
                    accepted_missing = acceptedMissing, warnings = CustomHookReport.EnglishWarnings(extra),
                    volume_policy = drumVolume,
                    files = CustomHookReport.Files(staging) };
                CustomHookReport.Write(staging, receipt);
            });
        }

        static string ExportEdit(CustomProject project, string target)
        {
            var settings = project.Settings;
            foreach (var source in new[] { settings.EditSource, settings.GameMdbPath }.Where(path => !String.IsNullOrEmpty(path)))
                if (CustomProject.Contains(target, source)) throw new InvalidDataException("EDIT 输出目录不能包含原游戏资源。");
            CustomDrumVolume.Report drumVolume;
            var adjusted = CustomDrumVolume.ForHook(project, project.Document.Sequence, out drumVolume);
            var charts = CustomEditProject.ChartFiles(project, adjusted);
            var sequences = charts.Values.Select(Sequence.Read).ToArray();
            var mdb = CustomProjectXml.Mdb(settings, sequences.SelectMany(s => s.Blocks));
            var notes = CustomProjectXml.NotesForHook(project, sequences);
            var phrases = CustomProjectXml.Phrase(settings);
            var media = CustomEditMedia.Files(project, true);
            return CustomProject.Publish(target, staging =>
            {
                mdb.Save(Path.Combine(staging, CustomProjectXml.MdbFile));
                notes.Save(Path.Combine(staging, CustomProjectXml.NotesFile));
                phrases.Save(Path.Combine(staging, CustomProjectXml.PhraseFile));
                foreach (var chart in charts) File.WriteAllBytes(Path.Combine(staging, chart.Key), chart.Value);
                foreach (var resource in media) File.WriteAllBytes(Path.Combine(staging, resource.Key), resource.Value);
                var receipt = new { project_mode = "edit", chart_storage = "standalone_sq3",
                    source_id = settings.SourceId, target_id = settings.TargetId,
                    resource_seq_id = settings.ResourceSeqId ?? settings.SourceId, title = settings.Title, artist = settings.Artist,
                    source_chart = CustomHookReport.PublicPath(settings.EditSource), source_mdb = CustomHookReport.PublicPath(settings.GameMdbPath),
                    media_status = media.Count == 0 ? "original_game_resources" : "original_game_resources_with_additions",
                    added_sound_banks = settings.EditSoundBanks, added_backing = settings.EditBgmChanged,
                    volume_policy = drumVolume,
                    warnings = CustomHookReport.EnglishWarnings(settings.MediaWarnings.Concat(settings.EditBgmChanged ? new[] { CustomDtxBacking.ReconstructionWarning } : new string[0])),
                    phrase_status = settings.PhraseConfirmed ? "confirmed" : "needs_confirmation",
                    files = CustomHookReport.Files(staging) };
                CustomHookReport.Write(staging, receipt);
            });
        }

        static Document Shifted(Document document, ProjectSettings settings)
        {
            var sequence = document.Sequence;
            var backing = document.ImportedBacking;
            int delay = settings.OffsetMs;
            if (delay > 0)
            {
                var blocks = sequence.Blocks.Select(b =>
                {
                    uint ticks = (uint)Math.Round(delay * b.Rate / 1000.0);
                    var events = b.Events.Select(e =>
                    {
                        var shifted = new Event((byte[])e.Bytes.Clone());
                        int type = b.Type(e);
                        if (!(e.Tick == 0 && (type == 1 || type == 2 || type == 14)))
                            Sequence.Write(shifted.Bytes, 0, checked(e.Tick + ticks));
                        return shifted;
                    }).OrderBy(e => e.Tick).ToArray();
                    return new SequenceBlock(b.Prefix, b.HeaderOffset, events, b.Suffix, true);
                }).ToArray();
                sequence = Sequence.Combine(sequence.MusicId, blocks.Single(b => b.Kind == 1), blocks.Where(b => b.Editable).ToArray());
                if (backing != null)
                {
                    int padding = checked((int)Math.Round(delay * backing.Rate / 1000.0) * backing.Channels);
                    var samples = new short[checked(backing.Samples.Length + padding)];
                    Array.Copy(backing.Samples, 0, samples, padding, backing.Samples.Length);
                    backing = new Pcm(samples, backing.Rate, backing.Channels);
                }
            }
            var output = new Document { Sequence = sequence, ImportedBacking = backing };
            for (int part = 0; part < output.ImportedPartBackings.Length; part++)
                output.ImportedPartBackings[part] = CustomDtxBacking.Delay(document.ImportedPartBackings[part], delay);
            Array.Copy(document.SoundBanks, output.SoundBanks, output.SoundBanks.Length);
            return output;
        }

    }
}
