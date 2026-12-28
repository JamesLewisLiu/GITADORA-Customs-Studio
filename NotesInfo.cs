using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace GfdmChartEditor
{
    sealed class NotesInfo
    {
        internal const string FileName = "notes_info.xml";
        static readonly int[] xmlPartOrder = { 1, 2, 0 };

        internal sealed class Difficulty
        {
            internal readonly SequenceBlock Chart;
            internal readonly int[] Lanes;
            internal readonly int Total;

            internal Difficulty(SequenceBlock chart)
            {
                Chart = chart;
                Lanes = new int[chart.Strings ? 6 : 9];
                foreach (var note in chart.Events)
                {
                    if (!chart.IsNote(note) || chart.Auto(note)) continue;
                    int lane = chart.Lane(note);
                    if (lane >= (chart.Strings ? 32 : 9))
                        throw new InvalidDataException(chart.Label + " 含无法统计的轨道编号 " + lane + "。");
                    Total++;
                    if (!chart.Strings) Lanes[lane]++;
                    else if (chart.IsOpen(lane)) Lanes[5]++;
                    else
                        for (int fret = 0; fret < 5; fret++)
                            if ((lane & (1 << fret)) != 0) Lanes[fret]++;
                }
            }
        }

        internal readonly uint MusicId;
        internal readonly Difficulty[] Difficulties;

        internal NotesInfo(uint musicId, IEnumerable<Sequence> sequences)
            : this(musicId, sequences.Where(sequence => sequence.Modern && sequence.MusicId == musicId).SelectMany(sequence => sequence.Blocks))
        { }

        internal NotesInfo(uint musicId, IEnumerable<SequenceBlock> charts, bool allowEmpty = false)
        {
            if (musicId > Int32.MaxValue) throw new InvalidDataException("曲号超出 notes_info.xml 的 s32 范围。");
            MusicId = musicId;
            var blocks = charts.Where(block => block.Modern && block.Editable).ToArray();
            if (blocks.Length == 0 && !allowEmpty) throw new InvalidDataException("当前曲目没有可统计的 SQ3 难度。");
            if (blocks.Any(block => block.Level >= SequenceBlock.DifficultyNames.Length))
                throw new InvalidDataException("notes_info.xml 只支持 NOV、BSC、ADV、EXT、MAS。");
            var duplicate = blocks.GroupBy(block => block.Label).FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null) throw new InvalidDataException("已打开的文件中有重复难度：" + duplicate.Key + "。");
            Difficulties = blocks.OrderBy(block => Array.IndexOf(xmlPartOrder, block.Part)).ThenBy(block => block.Level)
                .Select(block => new Difficulty(block)).ToArray();
        }

        internal XElement CreateRow()
        {
            return Merge(new XDocument(new XElement("seq_xg"))).Root.Element("seq_info");
        }

        internal XDocument Merge(XDocument table)
        {
            if (table.Root == null || table.Root.Name != "seq_xg")
                throw new InvalidDataException("请选择游戏的 notes_info.xml（seq_xg）。");
            var entries = table.Root.Elements("seq_info").Where(entry =>
            {
                uint id;
                return UInt32.TryParse((string)entry.Element("music_id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id == MusicId;
            }).ToArray();
            if (entries.Length > 1) throw new InvalidDataException("notes_info.xml 中有重复曲号 " + MusicId + "。");
            bool newRow = entries.Length == 0;
            var row = newRow ? new XElement("seq_info", Typed("music_id", MusicId)) : entries[0];
            foreach (int part in xmlPartOrder)
            {
                var diffs = Difficulties.Where(difficulty => difficulty.Chart.Part == part).ToDictionary(difficulty => difficulty.Chart.Level);
                if (!newRow && diffs.Count == 0) continue;
                var group = part == 0 ? Ensure(row, "dm") : Ensure(Ensure(row, "gf"), "seq_type" + (part - 1));
                for (int level = 0; level < SequenceBlock.DifficultyNames.Length; level++)
                {
                    Difficulty difficulty;
                    if (!diffs.TryGetValue(level, out difficulty) && !newRow) continue;
                    int[] lanes = difficulty == null ? new int[part == 0 ? 9 : 6] : difficulty.Lanes;
                    var node = Ensure(group, "diff_level" + level);
                    SetField(node, Typed("notes_nr", difficulty == null ? 0 : difficulty.Total));
                    var counts = Typed(part == 0 ? "pad" : "fret", String.Join(" ", lanes));
                    counts.SetAttributeValue("__count", lanes.Length);
                    SetField(node, counts);
                }
            }
            if (newRow) table.Root.Add(row);
            return table;
        }

        static XElement Typed(string name, object value)
        { return new XElement(name, new XAttribute("__type", "s32"), value); }

        static XElement Ensure(XElement parent, string name)
        {
            var child = parent.Element(name);
            if (child != null) return child;
            child = new XElement(name);
            parent.Add(child);
            return child;
        }

        static void SetField(XElement parent, XElement value)
        {
            var old = parent.Element(value.Name);
            if (old == null) parent.Add(value);
            else old.ReplaceWith(value);
        }

        internal void Export(string template, string output)
        {
            XDocument table;
            if (template == null) table = new XDocument(new XElement("seq_xg"));
            else
            {
                if (String.Equals(Path.GetFullPath(template), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请另存为其他文件，保留原始 notes_info.xml。");
                using (var reader = XmlReader.Create(template, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    table = XDocument.Load(reader);
            }
            Merge(table);
            using (var buffer = new MemoryStream())
            {
                using (var writer = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = new UTF8Encoding(false),
                    Indent = true, IndentChars = "\t", NewLineChars = "\n" }))
                    table.Save(writer);
                Editor.WriteFileAtomically(output, buffer.ToArray());
            }
        }
    }
}
