using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomProjectXml
    {
        internal const string MdbFile = "mdb.xml";
        internal const string NotesFile = NotesInfo.FileName;
        internal const string PhraseFile = PhraseTable.FileName;
        internal static readonly string[] Files = { MdbFile, NotesFile, PhraseFile };
        const int XmlLimit = 16 * 1024 * 1024;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly HashSet<string> GeneratedMdb = new HashSet<string>(new[] { "music_id", "seq_id", "bpm", "bpm2", "contain_stat",
            "seq_flag", "xg_seq_flag", "is_classic_seq", "is_enjoy_seq", "ej_diff_list", "xg_movie_disp_type", "xg_movie_disp_id" });
        static readonly HashSet<string> HookEditableMdb = new HashSet<string>(new[] { "bpm", "bpm2", "xg_movie_disp_type", "xg_movie_disp_id" });

        internal static XElement Get(CustomProject project, string file, bool generated = false)
        {
            var settings = project.Settings;
            if (file == MdbFile) return Mdb(settings, project.Document.Sequence.Blocks, !generated);
            if (file == NotesFile)
            {
                var row = generated || settings.NotesXml == null
                    ? MeasuredNotes(project, project.Document.Sequence.Blocks) : ParseText(settings.NotesXml);
                row.Element("music_id").Value = settings.TargetId.ToString(Invariant);
                return row;
            }
            return Phrase(settings);
        }

        internal static XElement Mdb(ProjectSettings settings, IEnumerable<SequenceBlock> blocks, bool applyOverrides = true)
        {
            var all = blocks.ToArray();
            var charts = all.Where(b => b.Editable).ToList();
            var tempos = all.Where(b => b.Kind == 1).SelectMany(b => b.Events.Where(e => b.Type(e) == 1))
                .Select(e => Bin.UInt(e.Bytes, 52)).Where(u => u != 0).Select(u => (int)Math.Round(60000000.0 / u)).ToArray();
            var ratings = new Dictionary<string, object>();
            foreach (var part in charts.GroupBy(b => b.Part))
            {
                string key = CustomPackage.Parts[part.Key];
                Dictionary<string, int> saved;
                settings.Ratings.TryGetValue(key, out saved);
                ratings.Add(key, part.Where(b => b.Level < CustomPackage.Levels.Length).ToDictionary(b => CustomPackage.Levels[b.Level], b =>
                {
                    int score;
                    return (object)(saved != null && saved.TryGetValue(CustomPackage.Levels[b.Level], out score) ? score : 100);
                }));
            }
            var fields = new Dictionary<string, object> {
                { "title", settings.Title }, { "artist", settings.Artist ?? "" }, { "title_ascii", CustomPackage.Ascii(settings.Title) },
                { "artist_ascii", CustomPackage.Ascii(settings.Artist) }, { "difficulty", ratings },
                { "bpm", tempos.Length == 0 ? 0 : tempos.Min() }, { "bpm2", tempos.Length == 0 ? 0 : tempos.Max() }
            };
            var row = CustomStage.CatalogRow(CustomHookExport.CatalogTemplate(), fields, charts, (int)settings.TargetId);
            int flags = (charts.Any(c => c.Part == 1) ? 1 : 0) | (charts.Any(c => c.Part == 2) ? 2 : 0) | (charts.Any(c => c.Part == 0) ? 8 : 0);
            row.Element("xg_seq_flag").Value = flags.ToString(Invariant);
            row.Element("data_ver").Value = "115";
            row.Element("first_ver").Value = settings.FirstVersion ?? "30 29";
            row.Element("xg_movie_disp_type").Value = "4";
            row.Element("xg_movie_disp_id").Value = "-1";
            if (settings.EditMode && settings.EditMdbXml != null)
            {
                var original = Normalize(row, ParseText(settings.EditMdbXml));
                int[] originalRatings = Numbers(original.Element("xg_diff_list")), measuredRatings = Numbers(row.Element("xg_diff_list"));
                foreach (var chart in charts) originalRatings[RatingIndex(chart)] = measuredRatings[RatingIndex(chart)];
                row.Element("xg_diff_list").Value = String.Join(" ", originalRatings);
                row.Element("xg_seq_flag").Value = ((int)original.Element("xg_seq_flag") | flags).ToString(Invariant);
                row.Element("contain_stat").Value = String.Join(" ", Numbers(original.Element("contain_stat"))
                    .Zip(Numbers(row.Element("contain_stat")), (a, b) => Math.Max(a, b)));
                foreach (string field in new[] { "seq_flag", "is_classic_seq", "is_enjoy_seq", "ej_diff_list", "xg_movie_disp_type", "xg_movie_disp_id" })
                    row.Element(field).Value = original.Element(field).Value;
            }
            if (applyOverrides)
                foreach (var field in settings.MdbFields) row.Element(field.Key).Value = field.Value;
            if (settings.EditMode && settings.ResourceSeqId.HasValue)
                row.Element("seq_id").Value = settings.ResourceSeqId.Value.ToString(Invariant);
            if (settings.CompatibleVideo != null && !settings.EditMode)
            {
                row.Element("xg_movie_disp_type").Value = "0";
                row.Element("xg_movie_disp_id").Value = "-1";
            }
            else if (settings.ThemeMovieId.HasValue && !settings.EditMode)
            {
                if (!CustomProjectVideo.Themes.Contains(settings.ThemeMovieId.Value)) throw new InvalidDataException("不可用的主题视频编号。");
                row.Element("xg_movie_disp_type").Value = "4";
                row.Element("xg_movie_disp_id").Value = settings.ThemeMovieId.Value.ToString(Invariant);
            }
            return row;
        }

        internal static XElement NotesForHook(CustomProject project, IEnumerable<Sequence> sequences)
        {
            var measured = MeasuredNotes(project, sequences.Where(sequence => sequence.Modern && sequence.MusicId == project.Settings.TargetId)
                .SelectMany(sequence => sequence.Blocks));
            if (project.Settings.NotesXml == null) return measured;
            var saved = Get(project, NotesFile);
            // Older custom packages stored the nine drum counts in screen order.
            var legacySlots = new[] { 1, 3, 5, 4, 6, 8, 0, 7, 2 };
            foreach (var difficulty in measured.Element("dm").Elements())
            {
                var expected = difficulty.Element("pad");
                var present = saved.Element("dm").Element(difficulty.Name).Element("pad");
                if (present.Value == expected.Value) continue;
                var counts = Numbers(present);
                if (counts.Length == legacySlots.Length && legacySlots.Select(i => counts[i]).SequenceEqual(Numbers(expected)))
                    present.Value = expected.Value;
            }
            if (!XNode.DeepEquals(measured, saved))
                throw new InvalidDataException("notes_info.xml 与谱面统计不符。请在 XML 编辑器中用「按谱面重新统计」同步后再导出 Hook。");
            return saved;
        }

        static XElement MeasuredNotes(CustomProject project, IEnumerable<SequenceBlock> blocks)
        {
            var info = new NotesInfo(project.Settings.TargetId, blocks, true);
            var measured = info.CreateRow();
            if (!project.Settings.EditMode || project.Settings.EditNotesXml == null) return measured;
            var original = Normalize(measured, ParseText(project.Settings.EditNotesXml));
            original.Element("music_id").Value = project.Settings.TargetId.ToString(Invariant);
            return info.Merge(new XDocument(new XElement("seq_xg", original))).Root.Element("seq_info");
        }

        internal static XElement Phrase(ProjectSettings settings, int delay = 0)
        {
            CustomProject.ValidatePhrases(settings.Phrases);
            return CustomStage.PhraseRow(new Dictionary<string, object> { { "version", 1 }, { "phrases", settings.Phrases.Select(p =>
                new Dictionary<string, object> { { "address", checked(p.Milliseconds + delay) }, { "type", p.Type } }).ToArray() } }, (int)settings.TargetId);
        }

        static XmlReaderSettings ReaderSettings()
        { return new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = XmlLimit }; }

        internal static XElement ParseText(string xml)
        {
            using (var text = new StringReader(xml))
            using (var reader = XmlReader.Create(text, ReaderSettings())) return XElement.Load(reader);
        }

        internal static byte[] Bytes(XElement row)
        {
            using (var buffer = new MemoryStream())
            {
                using (var writer = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true })) row.Save(writer);
                return buffer.ToArray();
            }
        }

        internal static XElement ReadDocument(Stream stream, out bool binary)
        {
            if (stream.Length > XmlLimit) throw new InvalidDataException("XML 文件超出大小限制。");
            binary = stream.ReadByte() == 0xa0;
            stream.Position = 0;
            if (binary)
            {
                using (var bytes = new MemoryStream()) { stream.CopyTo(bytes); return BinaryXml.Decode(bytes.ToArray()); }
            }
            using (var reader = XmlReader.Create(stream, ReaderSettings())) return XElement.Load(reader);
        }

        internal static XElement ReadFile(CustomProject project, string file, string path)
        {
            XElement root;
            bool binary;
            using (var stream = File.OpenRead(path)) root = ReadDocument(stream, out binary);
            var expected = Get(project, file, true);
            if (root.Name != expected.Name)
            {
                var table = file == PhraseFile && root.Name == "phrase_data" ? root.Element("scene_data") : root;
                var ids = new[] { project.Settings.TargetId, project.Settings.SourceId }.Where(n => n > 0).Distinct();
                if (table == null) throw new InvalidDataException("Phrase 表缺少 scene_data。");
                var candidates = table.Elements(expected.Name).ToArray();
                root = ids.Select(id => candidates.SingleOrDefault(r => (uint?)r.Element("music_id") == id)).FirstOrDefault(r => r != null);
                if (root == null) throw new InvalidDataException("XML 中找不到目标或来源曲号。");
            }
            if (file == PhraseFile && project.HookPackage != null)
                root = PhraseTable.CanonicalRow(root);
            var normalized = Normalize(expected, root);
            normalized.Element("music_id").Value = expected.Element("music_id").Value;
            if (file == MdbFile)
            {
                var locked = project.HookPackage == null ? expected : Get(project, MdbFile);
                foreach (var name in GeneratedMdb.Where(name => !EditableHookField(project, name)))
                    normalized.Element(name).Value = locked.Element(name).Value;
                var values = Numbers(normalized.Element("xg_diff_list"));
                var retained = Numbers(expected.Element("xg_diff_list"));
                var present = new HashSet<int>(project.Document.Sequence.Blocks.Where(b => b.Editable).Select(RatingIndex));
                normalized.Element("xg_diff_list").Value = String.Join(" ", values.Select((v, i) => present.Contains(i) ? v : project.Settings.EditMode ? retained[i] : 0));
            }
            return normalized;
        }

        static XElement Normalize(XElement expected, XElement input)
        {
            if (input.Name != expected.Name) throw new InvalidDataException("需要 XML 节点 " + expected.Name + "。");
            var row = new XElement(expected.Name, expected.Attributes());
            if (!expected.HasElements)
            {
                if (input.HasElements) throw new InvalidDataException("字段不能包含子节点：" + expected.Name);
                string type = (string)expected.Attribute("__type");
                row.Value = type == "str" ? input.Value : String.Join(" ", input.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(value => type == "bool" ? BooleanValue(value) : Int64.Parse(value, Invariant).ToString(Invariant)));
                return row;
            }
            if (input.Elements().Count() != expected.Elements().Count()) throw new InvalidDataException("字段数量不符：" + expected.Name);
            foreach (var field in expected.Elements())
            {
                var found = input.Elements(field.Name).ToArray();
                if (found.Length != 1) throw new InvalidDataException("缺少或重复字段：" + field.Name);
                row.Add(Normalize(field, found[0]));
            }
            return row;
        }

        static int[] Numbers(XElement node)
        { return node.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(s => Int32.Parse(s, Invariant)).ToArray(); }

        static string BooleanValue(string value)
        {
            if (value == "true" || value == "1") return "1";
            if (value == "false" || value == "0") return "0";
            throw new InvalidDataException("布尔字段需填写 0 或 1。");
        }

        static int RatingIndex(SequenceBlock b) { return (b.Part == 0 ? 1 : b.Part == 1 ? 0 : 2) * 5 + b.Level; }

        static bool EditableHookField(CustomProject project, string field)
        { return project.HookPackage != null && HookEditableMdb.Contains(field); }

        internal static void Apply(CustomProject project, string file, string xml, bool native = false)
        {
            var blueprint = Get(project, file, true);
            var row = Normalize(blueprint, ParseText(xml));
            BinaryXml.Encode(row);
            if ((uint)row.Element("music_id") != project.Settings.TargetId)
                throw new InvalidDataException("music_id 使用项目目标曲号，可在项目设置中修改。");
            var settings = project.Settings;
            if (file == MdbFile)
            {
                var current = Get(project, file);
                var locked = GeneratedMdb.FirstOrDefault(name => !EditableHookField(project, name) && row.Element(name).Value != current.Element(name).Value);
                if (locked != null && !native) throw new InvalidDataException(locked + " 由谱面或项目设置生成。");
                string title = (string)row.Element("title_name");
                if (String.IsNullOrWhiteSpace(title)) throw new InvalidDataException("请输入曲名。");
                var values = Numbers(row.Element("xg_diff_list"));
                var charts = project.Document.Sequence.Blocks.Where(b => b.Editable).ToArray();
                var present = new HashSet<int>(charts.Select(RatingIndex));
                var retained = Numbers(blueprint.Element("xg_diff_list"));
                if (values.Where((n, i) => present.Contains(i) ? n < 1 || n > 999 : settings.EditMode ? n != retained[i] : n != 0).Any())
                    throw new InvalidDataException(settings.EditMode ? "已编辑难度等级需要为 1–999，其他难度沿用原游戏等级。" :
                        "有谱难度的等级需要为 1–999，缺席难度填 0。");
                var ratings = settings.Ratings.ToDictionary(p => p.Key, p => new Dictionary<string, int>(p.Value));
                foreach (var b in charts)
                {
                    string part = CustomPackage.Parts[b.Part];
                    if (!ratings.ContainsKey(part)) ratings.Add(part, new Dictionary<string, int>());
                    ratings[part][CustomPackage.Levels[b.Level]] = values[RatingIndex(b)];
                }
                var overrides = row.Elements().Where(e => (!GeneratedMdb.Contains(e.Name.LocalName) || EditableHookField(project, e.Name.LocalName) ||
                    (native && e.Name != "music_id" && e.Name != "seq_id")) && e.Name != "title_name" &&
                    e.Name != "artist_name" && e.Name != "xg_diff_list" && e.Value != blueprint.Element(e.Name).Value)
                    .ToDictionary(e => e.Name.LocalName, e => e.Value);
                if (!native)
                    foreach (var field in settings.MdbFields.Where(f => GeneratedMdb.Contains(f.Key) && !EditableHookField(project, f.Key))) overrides[field.Key] = field.Value;
                settings.Title = title;
                settings.Artist = (string)row.Element("artist_name");
                settings.Ratings = ratings;
                settings.MdbFields = overrides;
            }
            else if (file == NotesFile)
            {
                foreach (var value in row.Descendants().Where(n => !n.HasElements).SelectMany(Numbers))
                    if (value < 0) throw new InvalidDataException("音符统计不能为负数。");
                if (project.HookPackage != null && !XNode.DeepEquals(blueprint, row))
                    throw new InvalidDataException("notes_info.xml 与谱面统计不符。请在 XML 编辑器中用「按谱面重新统计」同步后再导出 Hook。");
                settings.NotesXml = XNode.DeepEquals(blueprint, row) ? null : row.ToString(SaveOptions.DisableFormatting);
            }
            else
            {
                int count = (int)row.Element("num");
                if ((int)row.Element("version") != 1 || count < 1 || count > 16)
                    throw new InvalidDataException("Phrase 版本应为 1，段落数为 1–16。");
                var phrases = Enumerable.Range(1, count).Select(i => new ProjectPhrase { Milliseconds = (int)row.Element("address" + i),
                    Type = (int)row.Element("type" + i) }).ToArray();
                CustomProject.ValidatePhrases(phrases);
                if (!phrases.Zip(settings.Phrases, (a, b) => a.Milliseconds == b.Milliseconds && a.Type == b.Type).All(x => x) || count != settings.Phrases.Length)
                    settings.PhraseConfirmed = false;
                settings.Phrases = phrases;
                project.Document.Phrases = CustomProject.ToPhrases(settings);
            }
        }
    }
}
