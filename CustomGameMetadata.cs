using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomGameMetadata
    {
        internal static XElement ReadSong(string path, uint musicId)
        {
            if (Path.GetExtension(path).Equals(".ifs", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var member in Ifs.Members(path).Where(a => Path.GetFileName(a.Name).Equals("mdb_gw_delta.xml", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(a.Name).Equals("mdb.xml", StringComparison.OrdinalIgnoreCase)))
                    using (var stream = new MemoryStream(member.Read()))
                    {
                        var row = SongRow(stream, musicId);
                        if (row != null) return row;
                    }
                return null;
            }
            using (var stream = File.OpenRead(path)) return SongRow(stream, musicId);
        }

        static XElement SongRow(Stream stream, uint musicId)
        {
            bool binary;
            var root = CustomProjectXml.ReadDocument(stream, out binary);
            var rows = root.Name == "mdb_data" ? new[] { root } : root.Elements("mdb_data");
            var found = rows.Where(row => (uint?)row.Element("music_id") == musicId).ToArray();
            if (found.Length > 1) throw new InvalidDataException("游戏 MDB 中曲号重复：" + musicId);
            return found.Length == 0 ? null : new XElement(found[0]);
        }

        internal static XElement FindSong(string source, uint musicId, out string mdbPath)
        {
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folder = new FileInfo(Path.GetFullPath(source)).Directory;
            for (int depth = 0; folder != null && depth < 9; depth++, folder = folder.Parent)
                foreach (string relative in new[] { "", "product/xml", "data/product/xml" })
                    foreach (string name in new[] { "mdb_gw_delta.xml", "mdb.xml", "xml_data.ifs", "mdb_gw_delta1.xml", "mdb_gw_delta.xml.bak" })
                    {
                        string path = Path.Combine(folder.FullName, relative, name);
                        if (!tried.Add(path) || !File.Exists(path)) continue;
                        var row = ReadSong(path, musicId);
                        if (row != null) { mdbPath = path; return row; }
                    }
            mdbPath = null;
            return null;
        }

        internal static XElement FindNotes(string source, uint musicId)
        {
            var folder = new FileInfo(Path.GetFullPath(source)).Directory;
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int depth = 0; folder != null && depth < 9; depth++, folder = folder.Parent)
                foreach (string relative in new[] { "", "product/xml", "data/product/xml" })
                    foreach (string name in new[] { "notes_info.xml", "xml_data.ifs" })
                    {
                        string path = Path.Combine(folder.FullName, relative, name);
                        if (!tried.Add(path) || !File.Exists(path)) continue;
                        if (name == "xml_data.ifs")
                        {
                            foreach (var member in Ifs.Members(path).Where(a => Path.GetFileName(a.Name).Equals("notes_info.xml", StringComparison.OrdinalIgnoreCase)))
                                using (var stream = new MemoryStream(member.Read()))
                                {
                                    var row = NotesRow(stream, musicId);
                                    if (row != null) return row;
                                }
                        }
                        else using (var stream = File.OpenRead(path))
                        {
                            var row = NotesRow(stream, musicId);
                            if (row != null) return row;
                        }
                    }
            return null;
        }

        static XElement NotesRow(Stream stream, uint musicId)
        {
            bool binary;
            var root = CustomProjectXml.ReadDocument(stream, out binary);
            var rows = root.Name == "seq_info" ? new[] { root } : root.Elements("seq_info");
            var found = rows.Where(row => (uint?)row.Element("music_id") == musicId).ToArray();
            if (found.Length > 1) throw new InvalidDataException("游戏 Notes 中曲号重复：" + musicId);
            return found.Length == 0 ? null : new XElement(found[0]);
        }
    }
}
