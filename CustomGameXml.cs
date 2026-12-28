using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using GitadoraAudio;

namespace GfdmChartEditor
{
    sealed class GameXmlFile
    {
        internal readonly string Name, Source, Kind;
        internal readonly bool IsTable, Binary;
        readonly XElement root;
        readonly Dictionary<int, List<XElement>> rows;

        internal GameXmlFile(string name, string source, Stream stream)
        {
            Name = name;
            Source = source;
            root = CustomProjectXml.ReadDocument(stream, out Binary);
            string tag;
            XElement parent = root;
            switch (root.Name.ToString())
            {
                case "mdb": case "mdb_data": Kind = CustomProjectXml.MdbFile; tag = "mdb_data"; break;
                case "seq_xg": case "seq_info": Kind = CustomProjectXml.NotesFile; tag = "seq_info"; break;
                case "phrase_data":
                    parent = root.Element("scene_data");
                    if (parent == null) throw new InvalidDataException("Phrase 整表缺少 scene_data。");
                    goto case "scene_m_data";
                case "scene_m_data": Kind = CustomProjectXml.PhraseFile; tag = "scene_m_data"; break;
                default: throw new InvalidDataException("不支持的游戏 XML 根节点：" + root.Name);
            }
            IsTable = root.Name != tag;
            var entries = IsTable ? parent.Elements(tag) : new[] { root };
            rows = entries.GroupBy(e => (int)e.Element("music_id")).ToDictionary(g => g.Key, g => g.ToList());
            if (rows.Count == 0) throw new InvalidDataException(Name + " 没有曲目记录。");
        }

        internal IEnumerable<int> Ids { get { return rows.Keys; } }

        internal XElement Row(int id)
        {
            List<XElement> list;
            if (!rows.TryGetValue(id, out list)) return null;
            if (list.Count != 1) throw new InvalidDataException(Name + " 有多条曲号 " + id + " 的记录。");
            return list[0];
        }

        internal bool Apply(int id, string text)
        {
            var original = Row(id);
            var replacement = CustomProjectXml.ParseText(text);
            CheckShape(original, replacement);
            if ((int)replacement.Element("music_id") != id) throw new InvalidDataException("请保留正在编辑的 music_id。");
            BinaryXml.Encode(replacement);
            if (Kind == CustomProjectXml.NotesFile && replacement.Descendants().Where(e => e.Name == "notes_nr" || e.Name == "pad" || e.Name == "fret")
                .SelectMany(e => e.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).Any(n => Int32.Parse(n, CultureInfo.InvariantCulture) < 0))
                throw new InvalidDataException("音符统计不能为负数。");
            if (Kind == CustomProjectXml.PhraseFile)
            {
                int count = (int)replacement.Element("num");
                if (count < 0 || count > 16) throw new InvalidDataException("Phrase 段落数需要为 0–16。");
                if (count > 0) CustomProject.ValidatePhrases(Enumerable.Range(1, count).Select(i => new ProjectPhrase {
                    Milliseconds = (int)replacement.Element("address" + i), Type = (int)replacement.Element("type" + i)
                }).ToArray());
            }
            if (XNode.DeepEquals(original, replacement)) return false;
            if (IsTable) original.ReplaceWith(replacement);
            else root.ReplaceAll(replacement.Attributes(), replacement.Nodes());
            if (IsTable) rows[id][0] = replacement;
            return true;
        }

        static void CheckShape(XElement original, XElement replacement)
        {
            if (original == null || original.Name != replacement.Name ||
                !original.Attributes().OrderBy(a => a.Name.ToString()).Select(a => a.ToString()).SequenceEqual(
                    replacement.Attributes().OrderBy(a => a.Name.ToString()).Select(a => a.ToString())))
                throw new InvalidDataException("请保留记录节点和类型属性。");
            var before = original.Elements().ToArray();
            var after = replacement.Elements().ToArray();
            if (before.Length != after.Length) throw new InvalidDataException("请保留字段结构：" + original.Name);
            for (int i = 0; i < before.Length; i++) CheckShape(before[i], after[i]);
        }

        internal byte[] Bytes() { return Binary ? BinaryXml.Encode(root) : CustomProjectXml.Bytes(root); }
    }

    sealed class GameXmlProject
    {
        internal const string Extension = ".gdx-xml";
        const string Index = "game-xml-project-v1";
        const int Limit = 16 * 1024 * 1024;
        internal readonly GameXmlFile[] Files;
        internal int Selection;

        GameXmlProject(GameXmlFile[] files, int? selected)
        {
            if (files.Length == 0 || files.GroupBy(f => f.Kind).Any(g => g.Count() > 1) ||
                files.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new InvalidDataException("请选择一至三份类型不同且文件名不重复的游戏 XML。");
            Files = files.OrderBy(f => Array.IndexOf(CustomProjectXml.Files, f.Kind)).ToArray();
            Selection = selected.HasValue && Files.Any(f => f.Ids.Contains(selected.Value)) ? selected.Value :
                Files.SelectMany(f => f.Ids).GroupBy(i => i).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        }

        internal static GameXmlProject OpenFiles(IEnumerable<string> paths, int? selected = null)
        {
            return new GameXmlProject(paths.Select(path =>
            {
                using (var stream = File.OpenRead(path)) return new GameXmlFile(Path.GetFileName(path), path, stream);
            }).ToArray(), selected);
        }

        internal static GameXmlProject OpenFolder(string folder)
        {
            var paths = CustomProjectXml.Files.Select(name => Path.Combine(folder, name)).ToArray();
            if (!File.Exists(paths[0])) paths[0] = Path.Combine(folder, "mdb_gw_delta.xml");
            int id;
            return OpenFiles(paths.Where(File.Exists), Int32.TryParse(new DirectoryInfo(folder).Name, out id) ? (int?)id : null);
        }

        internal static GameXmlProject OpenProject(string path)
        {
            using (var zip = ZipFile.OpenRead(path))
            {
                var index = zip.GetEntry(Index);
                if (index == null || index.Length > 16 || zip.Entries.Count > 4) throw new InvalidDataException("无法识别 XML 项目。");
                int id;
                using (var text = new StreamReader(index.Open())) id = Int32.Parse(text.ReadToEnd(), CultureInfo.InvariantCulture);
                var files = zip.Entries.Where(e => e != index).Select(e =>
                {
                    if (e.FullName != e.Name || !e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || e.Length > Limit)
                        throw new InvalidDataException("XML 项目包含无效成员。");
                    using (var entry = e.Open())
                    using (var buffer = new MemoryStream())
                    {
                        var data = new byte[81920];
                        int read;
                        while ((read = entry.Read(data, 0, data.Length)) != 0)
                        {
                            if (buffer.Length + read > Limit) throw new InvalidDataException("项目 XML 文件超出大小限制。");
                            buffer.Write(data, 0, read);
                        }
                        buffer.Position = 0;
                        return new GameXmlFile(e.Name, null, buffer);
                    }
                }).ToArray();
                return new GameXmlProject(files, id);
            }
        }

        internal void Save(string path)
        {
            using (var buffer = new MemoryStream())
            {
                using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
                {
                    using (var writer = new StreamWriter(zip.CreateEntry(Index).Open())) writer.Write(Selection.ToString(CultureInfo.InvariantCulture));
                    foreach (var file in Files)
                    {
                        byte[] data = file.Bytes();
                        using (var entry = zip.CreateEntry(file.Name).Open()) entry.Write(data, 0, data.Length);
                    }
                }
                Editor.WriteFileAtomically(path, buffer.ToArray());
            }
        }
    }
}
