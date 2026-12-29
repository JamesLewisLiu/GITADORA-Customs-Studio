using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace GfdmChartEditor
{
    static class ChartTime
    {
        internal static string Format(double seconds, bool milliseconds)
        {
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return ((int)time.TotalMinutes).ToString("00") + ":" + time.Seconds.ToString("00") +
                (milliseconds ? "." + time.Milliseconds.ToString("000") : "");
        }
    }

    sealed class PhraseSection
    {
        public readonly int Number, Milliseconds, Type;
        public int NativeTick { get { return (int)(Milliseconds * 300L / 1000L); } }
        public double Seconds { get { return NativeTick / 300.0; } }

        public PhraseSection(int number, int milliseconds, int type)
        { Number = number; Milliseconds = milliseconds; Type = type; }

        public override string ToString()
        {
            return "Phrase " + Number.ToString("00") + "     " + ChartTime.Format(Seconds, true) +
                "     类型 " + CustomPhraseTypes.Display(Type) + "     [" + Milliseconds + " ms]";
        }
    }

    sealed class PhraseTable
    {
        public const string FileName = "phrase_address_list.xml";
        public static readonly PhraseSection[] Empty = new PhraseSection[0];
        readonly XElement[] songs;
        public readonly string Path;

        public PhraseTable(string path)
        {
            Path = path;
            XElement root;
            using (var input = XmlReader.Create(path, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 8 * 1024 * 1024
            })) root = XElement.Load(input);
            if (root.Name == "scene_m_data")
            {
                if (Value(root, "music_id") < 0 || Value(root, "version") != 1)
                    throw new InvalidDataException("无法识别 Phrase 表格式。");
                songs = new[] { root };
            }
            else if (root.Name == "phrase_data" && root.Element("scene_data") != null && Value(root, "format") == 100)
                songs = root.Element("scene_data").Elements("scene_m_data").ToArray();
            else throw new InvalidDataException("无法识别 Phrase 表格式。");
        }

        public PhraseSection[] ForSong(uint musicId)
        {
            if (musicId > Int32.MaxValue) return Empty;
            var song = songs.FirstOrDefault(
                row => Value(row, "music_id") == (int)musicId && Value(row, "version") == 1);
            if (song == null) return Empty;
            return ReadSections(song);
        }

        internal static XElement CanonicalRow(XElement row)
        {
            int id = Value(row, "music_id");
            if (row.Name != "scene_m_data" || id < 0 || Value(row, "version") != 1)
                throw new InvalidDataException("无法识别 Phrase 表格式。");
            return CustomProjectXml.Phrase(new ProjectSettings { TargetId = (uint)id,
                Phrases = ReadSections(row).Select(section => new ProjectPhrase { Milliseconds = section.Milliseconds, Type = section.Type }).ToArray() });
        }

        static PhraseSection[] ReadSections(XElement song)
        {
            int count = Value(song, "num");
            if (count < 0 || count > 16)
                throw new InvalidDataException("Phrase 表的分段数量超出范围。");
            var phrases = new PhraseSection[count];
            int previous = -1;
            for (int i = 0; i < count; i++)
            {
                string index = (i + 1).ToString(CultureInfo.InvariantCulture);
                int address = Value(song, "address" + index), type = Value(song, "type" + index);
                if (address <= previous || type < 0)
                    throw new InvalidDataException("Phrase 表的分段位置或类型无效。");
                phrases[i] = new PhraseSection(i + 1, address, type);
                previous = address;
            }
            return phrases;
        }

        static int Value(XElement item, string field)
        {
            int result;
            return Int32.TryParse((string)item.Element(field), NumberStyles.Integer, CultureInfo.InvariantCulture, out result)
                ? result : -1;
        }

        public static string FindNearby(string source)
        { return FindNearbyXml(source, FileName); }

        internal static string FindNearbyXml(string source, string fileName)
        {
            if (String.IsNullOrEmpty(source)) return null;
            var dir = new FileInfo(source).Directory;
            for (int depth = 0; dir != null && depth < 8; dir = dir.Parent, depth++)
                foreach (string relative in new[] { fileName, "product/xml/" + fileName, "data/product/xml/" + fileName })
                {
                    string path = System.IO.Path.Combine(dir.FullName, relative);
                    if (File.Exists(path)) return path;
                }
            return null;
        }

        public static int CurrentNumber(PhraseSection[] phrases, double seconds)
        {
            for (int i = phrases.Length - 1; i >= 0; i--)
                if (seconds >= phrases[i].Seconds) return phrases[i].Number;
            return 0;
        }
    }
}
