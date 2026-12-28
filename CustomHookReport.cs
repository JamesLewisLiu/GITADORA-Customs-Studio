using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GfdmChartEditor
{
    static class CustomHookReport
    {
        internal const string FileName = "export-report.json";
        internal const string PendingPhrase = "The provisional Phrase sections need confirmation.";

        static readonly Dictionary<string, string> FixedWarnings = new Dictionary<string, string>(StringComparer.Ordinal) {
            { "临时 Phrase 段落待确认。", PendingPhrase },
            { "未提供独立底轨。BGM 由已关联的谱面音色生成。", "No separate backing track was supplied. BGM was generated from the linked chart sounds." },
            { CustomDtxBacking.ReconstructionWarning, "Separate instrument-minus backing tracks were supplied. Matching mixes keep their original backing. Other BGM mixes were reconstructed from keysound stems. Please preview playback. A common backing track can be selected in project settings." },
            { "各乐器的局部 BPM 或拍点不同，已按绝对演奏时间映射到统一节拍，音符与 HOLD 的时间保持不变。", "The instruments use different local BPM or beat positions. They were mapped to a shared timing grid, preserving note and HOLD times." },
            { "追加谱面使用不同的节拍网格，已保留音符绝对时间并映射到当前项目网格。", "The appended charts use a different timing grid. Their notes were mapped to the project grid at their original times." }
        };

        // Exported files need useful source names, but never the author's local directory tree.
        static readonly Regex LocalDirectory = new Regex(
            @"(?:^|(?<=[\s""'=:：]))(?:file:/+(?:[a-z]:[\\/])?|[a-z]:[\\/]|[\\/]{1,2}(?=\S))(?:[^\\/:""<>|\r\n]+[\\/])*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string PublicPath(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return value;
            string path = value.Trim().Trim('"', '\'');
            if (path.Length == 0 || !(path[0] == '/' || path[0] == '\\' || (path.Length > 1 && path[1] == ':') ||
                path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))) return value;
            return path.Substring(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1);
        }

        internal static string SanitizeWarning(string text)
        {
            return String.IsNullOrEmpty(text) ? text : LocalDirectory.Replace(text, "");
        }

        static void SanitizePreviousPaths(Dictionary<string, object> report)
        {
            foreach (string key in new[] { "source_chart", "source_mdb", "source_video" })
                if (report.ContainsKey(key)) report[key] = PublicPath(report[key] as string);
            object items;
            if (!report.TryGetValue("missing_audio", out items) || !(items is object[])) return;
            foreach (var diagnostic in ((object[])items).OfType<Dictionary<string, object>>())
                foreach (string key in new[] { "Source", "File", "Replacement" })
                    if (diagnostic.ContainsKey(key)) diagnostic[key] = PublicPath(diagnostic[key] as string);
        }

        // Translate only Studio-generated warning syntax. Keep authored labels and IDs verbatim.
        static readonly KeyValuePair<Regex, string>[] WarningPatterns = new[] {
            Warning(@"(.+) · 找不到素材 (.+)", "$1: Asset not found: $2"),
            Warning(@"追加的 (.+) 伴奏与当前项目不同，已保留现有伴奏；可在项目设置中指定统一底轨。", "The appended $1 backing differs from the project's existing track. The existing backing was retained. A common backing track can be selected in project settings."),
            Warning(@"已接受 (\d+) 个缺音引用。", "Accepted $1 missing audio references."),
            Warning(@"(\d+) 个旧 DTX 音量超出可表示范围，已限制为 127。", "Clamped $1 out-of-range legacy DTX volume values to 127."),
            Warning(@"重建 BGM 缺少 (.+) 键音分轨，请提供统一纯底轨。", "BGM reconstruction is missing the $1 keysound stem. Supply a common backing track."),
            Warning(@"(.+) 缺失音色 (.+)", "$1: Missing sound IDs $2."),
            Warning(@"(.+) 未填写等级，暂用 1\.00。", "$1: No difficulty rating was set. Using 1.00."),
            Warning(@"EV2 无匹配音符：乐器 (.+)，拍点 (.+)，音色 (.+)", "EV2 has no matching note for instrument $1, beat $2, and sound ID $3.")
        };

        static KeyValuePair<Regex, string> Warning(string pattern, string english)
        {
            return new KeyValuePair<Regex, string>(new Regex("\\A" + pattern + "\\z", RegexOptions.CultureInvariant), english);
        }

        static string EnglishWarning(string value)
        {
            string translated;
            if (FixedWarnings.TryGetValue(value, out translated)) return translated;
            foreach (var pattern in WarningPatterns)
            {
                Match match = pattern.Key.Match(value);
                if (match.Success) return match.Result(pattern.Value);
            }
            return value;
        }

        internal static string[] EnglishWarnings(IEnumerable<string> warnings)
        {
            return warnings.Where(value => !String.IsNullOrWhiteSpace(value)).Select(EnglishWarning)
                .Select(SanitizeWarning).Distinct(StringComparer.Ordinal).ToArray();
        }

        internal static object[] Files(string staging)
        {
            string prefix = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Directory.EnumerateFiles(prefix, "*", SearchOption.AllDirectories)
                .Select(path => new { Path = path, Name = path.Substring(prefix.Length).Replace('\\', '/') })
                .Where(file => !file.Name.Equals(FileName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => file.Name, StringComparer.Ordinal)
                .Select(file => (object)new { file = file.Name, bytes = new FileInfo(file.Path).Length, sha256 = CustomProject.ShaFile(file.Path) }).ToArray();
        }

        internal static void Write(string staging, object receipt)
        {
            File.WriteAllBytes(Path.Combine(staging, FileName), CustomPackage.JsonBytes(receipt));
        }

        internal static void Refresh(string staging, ProjectSettings settings, IEnumerable<string> warnings = null)
        {
            var report = new Dictionary<string, object>(StringComparer.Ordinal);
            var notes = new List<string>();
            string reportPath = Path.Combine(staging, FileName);
            if (File.Exists(reportPath))
            {
                string json = File.ReadAllText(reportPath);
                try { report = CustomPackage.Object(CustomPackage.Json().DeserializeObject(json)); }
                catch (Exception error)
                {
                    if (!(error is ArgumentException || error is InvalidOperationException || error is InvalidDataException)) throw;
                    notes.Add("The previous export report was invalid and has been regenerated.");
                }
            }

            SanitizePreviousPaths(report);
            object previousWarnings;
            if (report.TryGetValue("warnings", out previousWarnings) && previousWarnings is object[])
                notes.AddRange(((object[])previousWarnings).OfType<string>());
            notes.AddRange(settings.MediaWarnings ?? new string[0]);
            if (warnings != null) notes.AddRange(warnings);
            var english = EnglishWarnings(notes).Where(line => line != PendingPhrase).ToList();
            if (!settings.PhraseConfirmed) english.Add(PendingPhrase);

            var mdb = CustomPackage.ReadXml(Path.Combine(staging, CustomProjectXml.MdbFile));
            string id = settings.TargetId.ToString(CultureInfo.InvariantCulture);
            if (!report.ContainsKey("source_id")) report["source_id"] = settings.SourceId;
            report["target_id"] = settings.TargetId;
            report["title"] = (string)mdb.Element("title_name") ?? settings.Title;
            report["artist"] = (string)mdb.Element("artist_name") ?? settings.Artist;
            report["phrase_status"] = settings.PhraseConfirmed ? "confirmed" : "needs_confirmation";
            if (String.Equals(CustomPackage.StringValue(report, "project_mode"), "edit", StringComparison.Ordinal))
                report["resource_seq_id"] = (uint?)mdb.Element("seq_id") ?? settings.ResourceSeqId ?? settings.TargetId;

            string video = "mv" + id + ".wmv";
            bool bundledVideo = File.Exists(Path.Combine(staging, video));
            bool verifiedVideo = bundledVideo && String.Equals(CustomPackage.StringValue(report, "verified_game_video"), video, StringComparison.OrdinalIgnoreCase);
            int theme;
            string themeFile = !bundledVideo && (string)mdb.Element("xg_movie_disp_type") == "4" &&
                Int32.TryParse((string)mdb.Element("xg_movie_disp_id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out theme) && theme >= 0
                ? "tm" + theme.ToString("0000", CultureInfo.InvariantCulture) + ".wmv" : null;
            report["verified_game_video"] = verifiedVideo ? video : null;
            report["theme_movie"] = themeFile;
            report["video_status"] = verifiedVideo ? "verified_wvc1" : bundledVideo ? "bundled_game_video" : themeFile != null ? "game_theme" :
                CustomPackage.StringValue(report, "source_video") != null ? "source_only_not_exported" : "not_exported";
            report["warnings"] = english.ToArray();
            report["files"] = Files(staging);
            Write(staging, report);
        }
    }
}
