using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomStage
    {
        const string Product = "data/product/xml/";
        const string Mdb = Product + "mdb_gw_delta.xml";
        const string Notes = Product + "notes_info.xml";
        const string Phrases = Product + "phrase_address_list.xml";

        internal static string Rollback(string staging, string output)
        {
            staging = Path.GetFullPath(staging);
            string original = Path.Combine(staging, "plan.json");
            var plan = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(original)));
            string gameHash = CustomPackage.StringValue(plan, "game_root_sha256");
            if (gameHash == null) gameHash = DirectoryDigest(CustomPackage.StringValue(plan, "game_root", true));
            if (gameHash.Length != 64 || !gameHash.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid game directory digest.");
            string destination = Destination(gameHash, output);
            var changes = ((System.Collections.IEnumerable)plan["changes"]).Cast<object>().Select(CustomPackage.Object).ToArray();
            var restores = new Dictionary<string, byte[]>();
            var deletes = new List<string>();
            foreach (var change in changes)
            {
                string path = CustomPackage.StringValue(change, "path", true);
                string hash = CustomPackage.StringValue(change, "input_sha256");
                CustomArchives.SafePath(destination, path);
                if (hash == null) { deletes.Add(path); continue; }
                byte[] bytes = File.ReadAllBytes(CustomArchives.SafePath(staging, "rollback/" + path));
                if (Digest(bytes) != hash) throw new IOException("回滚源校验失败 " + path);
                restores.Add(path, bytes);
            }
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Directory.CreateDirectory(temp);
            foreach (var restore in restores) Write(temp, "apply/" + restore.Key, restore.Value);
            File.WriteAllLines(Path.Combine(temp, "delete-on-apply.txt"), deletes);
            File.WriteAllBytes(Path.Combine(temp, "plan.json"), CustomPackage.JsonBytes(new { target = CustomPackage.Target, operation = "rollback", source_plan = Path.GetFileName(original),
                source_plan_sha256 = CustomProject.ShaFile(original),
                restores = restores.Keys.ToArray(), deletes = deletes.ToArray() }));
            Directory.Move(temp, destination);
            return Path.Combine(destination, "plan.json");
        }

        // Rollback needs to exclude the original game tree, even when a plan has been moved.
        static string DirectoryDigest(string path)
        {
            string normalized = Path.GetFullPath(path).TrimEnd('\\', '/').ToUpperInvariant();
            return Digest(Encoding.UTF8.GetBytes(normalized));
        }

        static string Destination(string gameHash, string output)
        {
            string destination = Path.GetFullPath(output);
            if (String.Equals(DirectoryDigest(destination), gameHash, StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(destination) || File.Exists(destination)) throw new IOException("预演输出必须是游戏目录以外的新目录。");
            var directory = new DirectoryInfo(Path.GetDirectoryName(destination));
            if (!directory.Exists) throw new DirectoryNotFoundException(directory.FullName);
            while (directory != null)
            {
                if (String.Equals(DirectoryDigest(directory.FullName), gameHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("预演输出必须是游戏目录以外的新目录。");
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("预演路径不能经过重解析点。");
                directory = directory.Parent;
            }
            return destination;
        }

        internal static string Preview(string packagePath, string game, string output, string action)
        {
            if (action != "add" && action != "update" && action != "remove")
                throw new InvalidDataException("预演操作必须为 add、update 或 remove。");
            game = Path.GetFullPath(game);
            if (File.Exists(Path.Combine(game, "contents", "prop", "ea3-config.xml"))) game = Path.Combine(game, "contents");
            var config = CustomPackage.ReadXml(Path.Combine(game, "prop", "ea3-config.xml"));
            if (config.Element("soft") == null || (string)config.Element("soft").Element("model") != "M32" ||
                !File.Exists(Path.Combine(game, Mdb))) throw new InvalidDataException("所选目录缺少 M32-007 的 Delta 曲库。");
            string gameHash = DirectoryDigest(game);
            string destination = Destination(gameHash, output);
            var package = CustomPackage.ReadZip(packagePath);
            var manifest = CustomPackage.Object(CustomPackage.Json().DeserializeObject(Encoding.UTF8.GetString(package["package.json"])));
            string target = CustomPackage.StringValue(manifest, "target");
            if (target != null && target != CustomPackage.Target) throw new InvalidDataException("曲包版本不匹配。");
            int id = Convert.ToInt32(manifest["music_id"], CultureInfo.InvariantCulture);
            if (id < 1 || id > 9999) throw new InvalidDataException("曲号必须为 1–9999。");
            string number = id.ToString("0000", CultureInfo.InvariantCulture);
            string dir = "data/ifs_pack/d" + number.Substring(0, 3) + "/m" + number;
            string marker = Product + "studio-custom-" + number + ".json";
            string owner = CustomPackage.StringValue(manifest, "unique_id", true);
            var present = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var mdb = Load(game, Mdb, "mdb", present);
            var schema = mdb.Descendants("record_sz").SingleOrDefault();
            var format = mdb.Descendants("format").SingleOrDefault();
            if ((int?)schema != 300 || (int?)format != 205) throw new InvalidDataException("Delta 曲库格式与 M32-007 样本不匹配。");
            var notes = Load(game, Notes, "seq_xg", present);
            var phrases = Load(game, Phrases, "phrase_data", present);
            var outputFiles = new Dictionary<string, byte[]>();
            var deletes = new List<string>();
            var chartPaths = new[] { dir + "_seq.ifs", dir + "_bgm.ifs", dir + "_seq-p0.ifs", dir + "_bgm-p0.ifs" };
            foreach (string path in chartPaths.Concat(new[] { marker }))
            {
                string file = CustomArchives.SafePath(game, path);
                if (File.Exists(file)) present.Add(path, File.ReadAllBytes(file));
            }
            XElement row = Find(mdb, "mdb_data", id);
            if (action == "add" && (row != null || present.ContainsKey(marker) || present.Keys.Any(k => k.StartsWith(dir, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("曲号 " + id + " 已存在。请为新曲包选择空闲曲号。");
            var receipt = present.ContainsKey(marker) ? CustomPackage.Object(CustomPackage.Json().DeserializeObject(Encoding.UTF8.GetString(present[marker]))) : null;
            if (action != "add" && (row == null || receipt == null || CustomPackage.StringValue(receipt, "unique_id") != owner))
                throw new InvalidDataException("此曲号缺少匹配的 Studio 曲包记录。");
            object artwork;
            var ownedArt = new HashSet<string>(receipt != null && receipt.TryGetValue("artwork", out artwork)
                ? ((System.Collections.IEnumerable)artwork).Cast<string>() : Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var scene = phrases.Element("scene_data");
            if (scene == null) throw new InvalidDataException("M32-007 Phrase 表结构不完整。");
            if (action == "remove")
            {
                row.Remove();
                var note = Find(notes, "seq_info", id);
                if (note != null) note.Remove();
                var phrase = Find(scene, "scene_m_data", id);
                if (phrase != null) phrase.Remove();
                deletes.AddRange(chartPaths.Concat(new[] { marker }).Where(present.ContainsKey));
            }
            else
            {
                var seq = new Dictionary<string, byte[]>();
                var bgm = new Dictionary<string, byte[]>();
                var blocks = new List<SequenceBlock>();
                var files = CustomPackage.Object(manifest["files"]);
                for (int part = 0; part < 2; part++)
                {
                    string name = CustomPackage.Parts[part], suffix = part == 0 ? "d" : "g";
                    object raw;
                    if (!files.TryGetValue(name, out raw)) continue;
                    var entry = CustomPackage.Object(raw);
                    Sequence chart = Sequence.Read(Reference(package, CustomPackage.StringValue(entry, "seq", true)));
                    if (!chart.Modern) throw new InvalidDataException("曲包含非 SQ3 谱面。");
                    var tone = Reference(package, CustomPackage.StringValue(entry, "sound", true));
                    new SoundBank(tone, true, name);
                    blocks.AddRange(chart.Blocks.Where(b => b.Editable));
                    seq.Add(suffix + number + ".sq3", chart.WithMusicId((uint)id).Encode());
                    seq.Add("spu" + number + suffix + ".va3", tone);
                    string preview = CustomPackage.StringValue(entry, "preview");
                    if (preview != null) bgm.Add("i" + number + (part == 0 ? "dm" : "gf") + ".bin", Reference(package, preview));
                }
                if (blocks.Count == 0) throw new InvalidDataException("曲包缺少谱面。");
                var variants = CustomPackage.Object(files["bgm"]);
                foreach (string name in CustomPackage.Variants)
                {
                    byte[] bmp = Reference(package, CustomPackage.StringValue(variants, name, true));
                    if (bmp.Length < 32 || !GfdmAudio.Bin.Is(bmp, 0, "BMP\0")) throw new InvalidDataException("BGM 不是 BMP 音频。");
                    bgm.Add("bgm" + number + name + ".bin", bmp);
                }
                string ev = CustomPackage.StringValue(files, "event");
                if (ev != null)
                {
                    byte[] bytes = Reference(package, ev);
                    var root = bytes[0] == 0xa0 ? BinaryXml.Decode(bytes) : XElement.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'));
                    var music = root.Element("music");
                    if (root.Name != "xg_eventdata" || music == null || music.Element("musicid") == null)
                        throw new InvalidDataException("EV2 格式无效。");
                    music.Element("musicid").Value = number.TrimStart('0');
                    seq.Add("event" + number + ".ev2", BinaryXml.Encode(root));
                }
                outputFiles.Add(chartPaths[0], CustomArchives.CreateIfs(seq));
                outputFiles.Add(chartPaths[1], CustomArchives.CreateIfs(bgm));
                if (action == "update") deletes.AddRange(chartPaths.Skip(2).Where(present.ContainsKey));
                Replace(mdb, row, CatalogRow(mdb, manifest, blocks, id));
                Replace(notes, Find(notes, "seq_info", id), new NotesInfo((uint)id, blocks).CreateRow());
                var oldPhrase = Find(scene, "scene_m_data", id);
                object phraseInfo;
                if (manifest.TryGetValue("phrase_list", out phraseInfo))
                    Replace(scene, oldPhrase, PhraseRow(CustomPackage.Object(phraseInfo), id));
                else if (oldPhrase != null) oldPhrase.Remove();
            }
            var headerCount = mdb.Descendants("record_nr").Single();
            headerCount.Value = mdb.Elements("mdb_data").Count().ToString(CultureInfo.InvariantCulture);
            var phraseCount = phrases.Element("total_musicnum");
            if (phraseCount != null) phraseCount.Value = scene.Elements("scene_m_data").Count().ToString(CultureInfo.InvariantCulture);
            Artifacts(game, number, manifest, package, action == "remove", ownedArt, present, outputFiles);
            if (action != "remove") outputFiles.Add(marker, CustomPackage.JsonBytes(new { unique_id = owner, target = CustomPackage.Target, artwork = ownedArt.ToArray() }));
            outputFiles.Add(Mdb, EncodeXml(mdb, present[Mdb]));
            outputFiles.Add(Notes, EncodeXml(notes, present[Notes]));
            outputFiles.Add(Phrases, EncodeXml(phrases, present[Phrases]));
            string[] changes = outputFiles.Keys.Concat(deletes).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            string report = CustomPackage.Json().Serialize(new { target = CustomPackage.Target, music_id = id, operation = action,
                game_root_sha256 = gameHash, changes = changes.Select(path => new {
                    path = path, operation = deletes.Contains(path) ? "delete" : present.ContainsKey(path) ? "replace" : "create",
                    input_sha256 = present.ContainsKey(path) ? Digest(present[path]) : null,
                    output_sha256 = outputFiles.ContainsKey(path) ? Digest(outputFiles[path]) : null
                }).ToArray() });
            string parent = Path.GetDirectoryName(destination);
            if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Directory.CreateDirectory(temp);
            File.WriteAllText(Path.Combine(temp, "plan.json"), report, new UTF8Encoding(false));
            foreach (var file in outputFiles) Write(temp, "apply/" + file.Key, file.Value);
            foreach (string path in changes.Where(present.ContainsKey)) Write(temp, "rollback/" + path, present[path]);
            File.WriteAllText(Path.Combine(temp, "delete-on-apply.txt"), String.Join(Environment.NewLine, deletes));
            File.WriteAllText(Path.Combine(temp, "delete-on-rollback.txt"), String.Join(Environment.NewLine, outputFiles.Keys.Where(p => !present.ContainsKey(p))));
            Directory.Move(temp, destination);
            return Path.Combine(destination, "plan.json");
        }

        static string Digest(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        static void Artifacts(string game, string number, Dictionary<string, object> manifest, Dictionary<string, byte[]> package,
            bool remove, HashSet<string> owned, Dictionary<string, byte[]> present, Dictionary<string, byte[]> output)
        {
            object raw;
            var graphics = manifest.TryGetValue("graphics", out raw) ? CustomPackage.Object(raw) : new Dictionary<string, object>();
            string group = number.Substring(0, 2);
            foreach (var set in new[] { new[] { "jacket", "jk" }, new[] { "title", "id" } })
            {
                string full = CustomPackage.StringValue(graphics, set[0]), small = CustomPackage.StringValue(graphics, set[0] + "_small");
                if ((full == null && small == null) && !remove) continue;
                string largeEntry = "img_" + set[1] + number + ".tex", smallEntry = "img_" + set[1] + "b" + number;
                string ifs = "data/product/jacket/img_" + set[1] + group + ".ifs";
                string tex = "data/product/d3/model/tex_img_" + set[1] + "b" + group + ".bin";
                if (remove ? owned.Contains(largeEntry) : full != null)
                {
                    string path = CustomArchives.SafePath(game, ifs);
                    bool exists = File.Exists(path);
                    var assets = exists ? Ifs.Members(path).ToDictionary(a => a.Name, a => a.Read(), StringComparer.OrdinalIgnoreCase) :
                        new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                    if (!remove || assets.Remove(largeEntry))
                    {
                        if (!remove)
                        {
                            if (assets.ContainsKey(largeEntry) && !owned.Contains(largeEntry)) throw new InvalidDataException("游戏已有同曲号的素材 " + largeEntry);
                            assets[largeEntry] = CustomTextures.Encode(CustomTextures.Image(Reference(package, full)), false, set[0] == "title");
                            owned.Add(largeEntry);
                        }
                        if (exists) present.Add(ifs, File.ReadAllBytes(path));
                        output.Add(ifs, CustomArchives.CreateIfs(assets));
                    }
                }
                if (remove ? owned.Contains(smallEntry) : small != null)
                {
                    string path = CustomArchives.SafePath(game, tex);
                    byte[] before = File.Exists(path) ? File.ReadAllBytes(path) : null;
                    var entries = before == null ? new CustomTextures.TexBin() : CustomTextures.TexBin.Read(before);
                    if (remove)
                    {
                        bool changed = entries.Textures.Remove(smallEntry);
                        changed |= entries.Regions.RemoveAll(r => r.Image.Equals(smallEntry, StringComparison.OrdinalIgnoreCase)) > 0;
                        if (!changed) continue;
                    }
                    else
                    {
                        if (entries.Textures.ContainsKey(smallEntry) && !owned.Contains(smallEntry)) throw new InvalidDataException("游戏已有同曲号的素材 " + smallEntry);
                        entries.Set(smallEntry, CustomTextures.Encode(CustomTextures.Image(Reference(package, small)), true, true), true);
                        owned.Add(smallEntry);
                    }
                    if (before != null) present.Add(tex, before);
                    output.Add(tex, entries.Encode());
                }
            }
        }

        static void Write(string folder, string path, byte[] bytes)
        {
            string output = CustomArchives.SafePath(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            File.WriteAllBytes(output, bytes);
        }

        static byte[] Reference(Dictionary<string, byte[]> package, string name)
        {
            byte[] bytes;
            if (!package.TryGetValue(name.Replace('\\', '/'), out bytes) || bytes.Length == 0)
                throw new InvalidDataException("ZIP 缺少成员 " + name);
            return bytes;
        }

        static XElement Load(string game, string path, string root, Dictionary<string, byte[]> inputs)
        {
            string source = CustomArchives.SafePath(game, path);
            byte[] bytes = File.ReadAllBytes(source);
            if (bytes.Length == 0) throw new InvalidDataException("游戏数据为空 " + path);
            inputs.Add(path, bytes);
            XElement xml;
            if (bytes[0] == 0xa0) xml = BinaryXml.Decode(bytes);
            else using (var stream = new MemoryStream(bytes)) xml = XElement.Load(stream);
            if (xml.Name != root) throw new InvalidDataException("游戏数据结构不匹配 " + path);
            return xml;
        }

        static byte[] EncodeXml(XElement xml, byte[] original)
        {
            if (original[0] == 0xa0) return BinaryXml.Encode(xml);
            using (var stream = new MemoryStream()) { xml.Save(stream); return stream.ToArray(); }
        }

        static void Replace(XElement parent, XElement before, XElement after)
        {
            if (before == null) parent.Add(after);
            else before.ReplaceWith(after);
        }

        static XElement Find(XElement root, string name, int id) { return root.Elements(name).SingleOrDefault(e => (int?)e.Element("music_id") == id); }

        internal static XElement CatalogRow(XElement root, Dictionary<string, object> manifest, List<SequenceBlock> charts, int id)
        {
            var entry = new XElement(root.Elements("mdb_data").First());
            foreach (var e in entry.Elements())
            {
                int count = (int?)e.Attribute("__count") ?? 1;
                e.Value = (string)e.Attribute("__type") == "str" ? "" : String.Join(" ", Enumerable.Repeat(0, count));
            }
            Action<string, object> set = (key, value) =>
            {
                var field = entry.Element(key);
                if (field != null) field.Value = Convert.ToString(value, CultureInfo.InvariantCulture);
            };
            set("music_id", id);
            set("seq_id", id);
            set("title_name", CustomPackage.StringValue(manifest, "title", true));
            set("title_ascii", CustomPackage.StringValue(manifest, "title_ascii"));
            set("artist_name", CustomPackage.StringValue(manifest, "artist"));
            set("artist_title_ascii", CustomPackage.StringValue(manifest, "artist_ascii"));
            object val;
            if (manifest.TryGetValue("bpm", out val)) set("bpm", val);
            if (manifest.TryGetValue("bpm2", out val)) set("bpm2", val);
            set("default_music", "1 1");
            set("contain_stat", (charts.Any(b => b.Strings) ? "2" : "0") + " " + (charts.Any(b => !b.Strings) ? "2" : "0"));
            set("xg_seq_flag", 11);
            set("speed", 80);
            set("life", 80);
            set("xg_movie_disp_id", 8);
            var rating = new int[15];
            var ratings = CustomPackage.Object(manifest["difficulty"]);
            foreach (var b in charts)
            {
                object group, item;
                if (b.Level < 5 && ratings.TryGetValue(CustomPackage.Parts[b.Part], out group) &&
                    CustomPackage.Object(group).TryGetValue(CustomPackage.Levels[b.Level], out item))
                {
                    int value = Convert.ToInt32(item, CultureInfo.InvariantCulture);
                    if (value < 0 || value > 999) throw new InvalidDataException("曲包等级必须为 0–999。");
                    rating[(b.Part == 0 ? 1 : b.Part == 1 ? 0 : 2) * 5 + b.Level] = value;
                }
            }
            set("xg_diff_list", String.Join(" ", rating));
            return entry;
        }

        internal static XElement PhraseRow(Dictionary<string, object> info, int id)
        {
            var data = ((System.Collections.IEnumerable)info["phrases"]).Cast<object>().Select(CustomPackage.Object).ToArray();
            if (data.Length > 16) throw new InvalidDataException("Phrase 最多 16 段。");
            var row = new XElement("scene_m_data", BinaryXml.Typed("music_id", "s32", id), BinaryXml.Typed("version", "s32", info["version"]),
                BinaryXml.Typed("num", "s32", data.Length));
            for (int i = 0; i < 16; i++)
            {
                object type;
                row.Add(BinaryXml.Typed("address" + (i + 1), "s32", i < data.Length ? data[i]["address"] : 0),
                    BinaryXml.Typed("type" + (i + 1), "s32", i < data.Length && data[i].TryGetValue("type", out type) ? type : 0));
            }
            return row;
        }
    }
}
