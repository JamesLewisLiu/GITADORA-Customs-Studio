using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace GfdmChartEditor
{
    static class CustomEditProject
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly HashSet<string> GeneratedFields = new HashSet<string>(new[] { "music_id", "seq_id", "title_name", "artist_name",
            "first_ver", "xg_diff_list", "bpm", "bpm2", "contain_stat", "seq_flag", "xg_seq_flag", "is_classic_seq", "is_enjoy_seq", "ej_diff_list" });

        internal static CustomProject Create(string destination, Document[] documents, string source, string mdbPath, XElement song)
        {
            if (documents == null || documents.Length == 0) throw new InvalidDataException("没有可建立 EDIT 项目的谱面。");
            if (song == null || song.Name != "mdb_data") throw new InvalidDataException("EDIT 项目需要原游戏的单曲 MDB 记录。");
            string firstVersion = (string)song.Element("first_ver");
            byte version;
            var versions = (firstVersion ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (versions.Length != 2 || versions.Any(value => !Byte.TryParse(value, NumberStyles.Integer, Invariant, out version)))
                throw new InvalidDataException("原游戏 MDB 的 first_ver 必须包含两个有效的版本号。");
            string input = Path.GetFullPath(source), root = CustomProject.Folder(destination);
            if (!File.Exists(input)) throw new FileNotFoundException("找不到原谱面或资源包。", input);
            if (CustomProject.Contains(root, input) || CustomProject.Contains(input, root))
                throw new InvalidDataException("EDIT 项目目录必须与原谱面文件分开。");
            uint id = documents[0].Sequence.MusicId;
            if (documents.Any(d => d.Sequence.MusicId != id)) throw new InvalidDataException("请选择同一曲号的谱面建立 EDIT 项目。");
            var sequences = documents.Select(d => CustomCharts.ConvertSequence(d.Sequence, true, false)).ToArray();
            var charts = sequences.SelectMany(s => s.Blocks).Where(b => b.Editable).ToArray();
            if (charts.Length == 0 || charts.GroupBy(b => new { b.Part, b.Level }).Any(g => g.Count() > 1))
                throw new InvalidDataException("EDIT 谱面缺少难度或同一乐器难度重复。");
            var timing = sequences.SelectMany(s => s.Blocks).Where(b => b.Kind == 1).OrderByDescending(b => b.End).First();
            var document = new Document { Name = "EDIT 项目谱面.sq3", Sequence = Sequence.Combine(id, timing, charts) };
            var settings = new ProjectSettings { SourceId = id, TargetId = id, EditMode = true, EditSource = input,
                DtxVolumeEncoding = CustomNativeVolume.CurrentEncoding,
                GameMdbPath = String.IsNullOrWhiteSpace(mdbPath) ? null : Path.GetFullPath(mdbPath), ResourceSeqId = id,
                Title = Path.GetFileNameWithoutExtension(input), Artist = "", EditMdbXml = song.ToString(SaveOptions.DisableFormatting) };
            var originalNotes = CustomGameMetadata.FindNotes(settings.GameMdbPath ?? input, id);
            if (originalNotes == null && settings.GameMdbPath != null) originalNotes = CustomGameMetadata.FindNotes(input, id);
            if (originalNotes != null) settings.EditNotesXml = originalNotes.ToString(SaveOptions.DisableFormatting);
            {
                if ((uint?)song.Element("music_id") != id) throw new InvalidDataException("原版 MDB 的曲号与谱面不符。");
                string title = (string)song.Element("title_name");
                if (!String.IsNullOrWhiteSpace(title)) settings.Title = title;
                settings.Artist = (string)song.Element("artist_name") ?? "";
                settings.ResourceSeqId = (uint?)song.Element("seq_id") ?? id;
                settings.FirstVersion = firstVersion;
                var fields = new HashSet<string>(CustomHookExport.CatalogTemplate().Element("mdb_data").Elements().Select(e => e.Name.LocalName));
                settings.MdbFields = song.Elements().Where(e => fields.Contains(e.Name.LocalName) && !GeneratedFields.Contains(e.Name.LocalName))
                    .ToDictionary(e => e.Name.LocalName, e => e.Value);
            }
            int[] levels = song.Element("xg_diff_list") == null ? new int[0] : song.Element("xg_diff_list").Value
                .Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(value => Int32.Parse(value, Invariant)).ToArray();
            foreach (var family in charts.GroupBy(b => b.Part))
                settings.Ratings[CustomPackage.Parts[family.Key]] = family.ToDictionary(b => CustomPackage.Levels[b.Level], b =>
                {
                    int index = (b.Part == 0 ? 1 : b.Part == 1 ? 0 : 2) * 5 + b.Level;
                    return index < levels.Length && levels[index] > 0 ? levels[index] : 100;
                });
            var phrases = documents.Select(d => d.Phrases).FirstOrDefault(p => p != null && p.Length != 0);
            if (phrases != null)
            {
                settings.Phrases = phrases.Select(p => new ProjectPhrase { Milliseconds = p.Milliseconds, Type = p.Type }).ToArray();
                settings.PhraseConfirmed = true;
            }
            document.Phrases = CustomProject.ToPhrases(settings);
            AttachAudio(document, documents);
            return CustomProject.Create(root, settings, document, null);
        }

        internal static void RestoreAudio(CustomProject project)
        {
            if (!project.Settings.EditMode || String.IsNullOrWhiteSpace(project.Settings.EditSource) || !File.Exists(project.Settings.EditSource)) return;
            try
            {
                var sources = Editor.ReadPath(project.Settings.EditSource);
                if (sources.Length != 0 && sources.All(d => d.Sequence.MusicId == project.Settings.SourceId)) AttachAudio(project.Document, sources);
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is ArgumentException || e is InvalidOperationException)) throw;
            }
        }

        static void AttachAudio(Document document, Document[] sources)
        {
            Func<SequenceBlock, Document> owner = chart => sources.FirstOrDefault(d => d.Sequence.Blocks.Any(b => b.Editable && b.Strings == chart.Strings));
            document.Bank = chart => { var source = owner(chart); return source == null || source.Bank == null ? null : source.Bank(chart); };
            document.Backing = chart => { var source = owner(chart); return source == null || source.Backing == null ? null : source.Backing(chart); };
            document.IfsBacking = chart => { var source = owner(chart); return source == null || source.IfsBacking == null ? null : source.IfsBacking(chart); };
            document.LooseBankPath = chart => { var source = owner(chart); return source == null || source.LooseBankPath == null ? null : source.LooseBankPath(chart); };
            document.BaseBacking = sources.Select(d => d.BaseBacking).FirstOrDefault(read => read != null);
            document.DrumDefaults = sources.Select(d => d.DrumDefaults).FirstOrDefault(read => read != null);
            if (document.ImportedBacking == null) document.ImportedBacking = sources.Select(d => d.ImportedBacking).FirstOrDefault(pcm => pcm != null);
            for (int i = 0; i < document.SoundBanks.Length; i++)
                if (document.SoundBanks[i] == null)
                    document.SoundBanks[i] = sources.Select(d => d.SoundBanks[i]).FirstOrDefault(bank => bank != null);
        }

        internal static Dictionary<string, byte[]> ChartFiles(CustomProject project, Sequence edited = null)
        {
            var sequence = edited ?? project.Document.Sequence;
            var timing = sequence.Blocks.First(b => b.Kind == 1);
            return sequence.Blocks.Where(b => b.Editable).GroupBy(b => b.Strings).ToDictionary(group =>
                (group.Key ? "g" : "d") + project.Settings.TargetId.ToString(Invariant) + ".sq3",
                group => Sequence.Combine(project.Settings.TargetId, timing, group.ToArray()).Encode());
        }

        internal static void Validate(CustomProject project)
        {
            var settings = project.Settings;
            if (settings.TargetId != settings.SourceId || project.Document.Sequence.MusicId != settings.SourceId)
                throw new InvalidDataException("EDIT 项目沿用原游戏曲号，不能修改目标曲号。");
            if (settings.OffsetMs != 0) throw new InvalidDataException("EDIT 项目沿用原游戏音频，导出延迟必须为 0。");
        }
    }
}
