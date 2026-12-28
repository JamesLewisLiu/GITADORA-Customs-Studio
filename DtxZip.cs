using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using GitadoraAudio;

namespace GfdmChartEditor
{
    sealed class DtxZip : IDisposable
    {
        const int TextLimit = 16 * 1024 * 1024;
        const int AudioLimit = 128 * 1024 * 1024;
        const long MediaLimit = 256L * 1024 * 1024;
        static readonly Regex SetDirective = new Regex(@"^\s*#L([1-5])(LABEL|FILE)(?:\s*:\s*|\s+)(.+?)\s*$", RegexOptions.IgnoreCase);
        static readonly Regex SetTitle = new Regex(@"^\s*#TITLE(?:\s*:\s*|\s+)(.+?)\s*$", RegexOptions.IgnoreCase);
        sealed class Input { public long Size; public Func<Stream> Open; }
        internal sealed class SetChart { public string Reference; public int Difficulty, Song; }
        sealed class SetSlot { public string Set; public int Song, Difficulty; }
        readonly Dictionary<string, Input> entries = new Dictionary<string, Input>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> localMedia = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, HashSet<string>> chartMedia = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, SetSlot> setSlots = new Dictionary<string, SetSlot>(StringComparer.OrdinalIgnoreCase);
        ZipArchive zip;
        string directory;
        readonly string looseRoot;
        long mediaSize;

        internal sealed class Chart
        {
            public readonly string Member;
            public readonly int? Difficulty;

            public Chart(string member, int? difficulty)
            {
                Member = member;
                Difficulty = difficulty;
            }

        }

        public readonly Chart[] Charts;
        public readonly string PathName;
        internal readonly List<string> ImportWarnings = new List<string>();

        public DtxZip(string path)
        {
            PathName = Path.GetFullPath(path);
            try
            {
                CustomProject.EnsureNoLinks(PathName);
                if (Directory.Exists(PathName)) IndexDirectory(PathName, "");
                else if (HasExtension(PathName, ".dtx"))
                {
                    looseRoot = Path.GetDirectoryName(PathName);
                    Index(Path.GetFileName(PathName), new FileInfo(PathName).Length, () => File.OpenRead(PathName));
                }
                else
                {
                    zip = ZipFile.Open(PathName, ZipArchiveMode.Read, Encoding.GetEncoding(437));
                    foreach (var entry in zip.Entries)
                    {
                        string member = entry.FullName.Replace('\\', '/');
                        while (member.StartsWith("./", StringComparison.Ordinal)) member = member.Substring(2);
                        if (member.Length == 0) continue;
                        if (member.EndsWith("/", StringComparison.Ordinal)) { CustomArchives.MemberName(member.TrimEnd('/')); continue; }
                        member = CustomArchives.MemberName(member);
                        if (member.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) continue;
                        Index(member, entry.Length, entry.Open);
                    }
                }
                var chartEntries = entries.Keys.Where(name => HasExtension(name, ".dtx")).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
                if (chartEntries.Length == 0) throw new InvalidDataException("来源中没有 DTX 谱面。");
                ReadDifficultyOrder();
                Charts = chartEntries.Select(name =>
                {
                    int? difficulty = GuessDifficulty(name);
                    if (difficulty.HasValue) return new Chart(name, difficulty);
                    SetSlot fallback;
                    return new Chart(name, setSlots.TryGetValue(name, out fallback) ? (int?)fallback.Difficulty : null);
                }).OrderBy(c => c.Difficulty ?? Int32.MaxValue).ToArray();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        void Index(string member, long size, Func<Stream> open)
        {
            member = CustomArchives.MemberName(member);
            if (entries.ContainsKey(member)) throw new InvalidDataException("来源包含同名文件 " + member);
            entries.Add(member, new Input { Size = size, Open = open });
        }

        void IndexDirectory(string path, string prefix)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("DTX 目录不能包含链接。");
            foreach (string file in Directory.GetFiles(path))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("DTX 文件不能是链接。");
                Index(prefix + Path.GetFileName(file), new FileInfo(file).Length, () => File.OpenRead(file));
            }
            foreach (string folder in Directory.GetDirectories(path)) IndexDirectory(folder, prefix + Path.GetFileName(folder) + "/");
        }

        static bool HasExtension(string path, string extension)
        {
            return Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);
        }

        static int? GuessDifficulty(string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name);
            foreach (var word in Regex.Split(stem, @"[^A-Za-z]+").Reverse())
            {
                int? difficulty = NamedDifficulty(word);
                if (difficulty.HasValue) return difficulty;
            }
            return null;
        }

        static int? NamedDifficulty(string name)
        {
            switch (name.Trim().ToUpperInvariant())
            {
                case "NOV": case "NOVICE": return 0;
                case "BSC": case "BASIC": return 1;
                case "ADV": case "ADVANCED": return 2;
                case "EXT": case "EXTREME": return 3;
                case "MAS": case "MST": case "MSTR": case "MASTER": return 4;
                default: return null;
            }
        }

        internal static IEnumerable<SetChart> ParseSet(string text)
        {
            var labels = new string[5];
            var files = new string[5];
            int song = 0;
            Func<IEnumerable<SetChart>> read = () => Enumerable.Range(0, files.Length).Where(i => files[i] != null).Select(i =>
                new SetChart { Reference = files[i], Difficulty = GuessDifficulty(files[i]) ?? NamedDifficulty(labels[i] ?? "") ?? i, Song = song });
            foreach (var row in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = row.Split(';')[0];
                if (SetTitle.IsMatch(line) && files.Any(f => f != null))
                {
                    foreach (var chart in read()) yield return chart;
                    Array.Clear(labels, 0, labels.Length);
                    Array.Clear(files, 0, files.Length);
                    song++;
                }
                var field = SetDirective.Match(line);
                if (!field.Success) continue;
                int index = field.Groups[1].Value[0] - '1';
                var destination = field.Groups[2].Value.Equals("LABEL", StringComparison.OrdinalIgnoreCase) ? labels : files;
                destination[index] = field.Groups[3].Value.Trim().Trim('"');
            }
            foreach (var chart in read()) yield return chart;
        }

        void ReadDifficultyOrder()
        {
            foreach (var member in entries.Keys.Where(name => Path.GetFileName(name).Equals("set.def", StringComparison.OrdinalIgnoreCase)))
                foreach (var slot in ParseSet(ReadText(member)))
                {
                    string chart = Find(member, slot.Reference);
                    if (chart == null || !HasExtension(chart, ".dtx")) continue;
                    SetSlot existing;
                    if (setSlots.TryGetValue(chart, out existing) && existing.Difficulty != slot.Difficulty)
                        throw new InvalidDataException("SET 为同一谱面指定了不同难度：" + chart);
                    setSlots[chart] = new SetSlot { Set = member, Song = slot.Song, Difficulty = slot.Difficulty };
                }
        }

        internal DtxImport Read(Chart chart)
        {
            return DtxImport.ReadArchive(this, chart, ReadText(chart.Member));
        }

        internal DtxImport[][] Songs()
        {
            var parsed = Charts.Select(Read).ToArray();
            Func<SetSlot, string> setKey = slot => "SET\n" + slot.Set + "\n" + slot.Song;
            var declared = parsed.Where(c => setSlots.ContainsKey(c.Member)).ToLookup(c => Path.GetDirectoryName(c.Member) ?? "", StringComparer.OrdinalIgnoreCase);
            var songs = parsed.GroupBy(c =>
                {
                    SetSlot slot;
                    if (setSlots.TryGetValue(c.Member, out slot)) return setKey(slot);
                    string directory = Path.GetDirectoryName(c.Member) ?? "";
                    var nearby = declared[directory].Where(s => c.HasTitle ? String.Equals(s.Title, c.Title, StringComparison.OrdinalIgnoreCase) &&
                        String.Equals(s.Artist, c.Artist, StringComparison.OrdinalIgnoreCase) : !s.HasTitle)
                        .Select(s => setKey(setSlots[s.Member])).Distinct().Take(2).ToArray();
                    if (nearby.Length == 1) return nearby[0];
                    string title = c.HasTitle ? c.Title : Regex.Replace(c.Title, @"(?:^|[\s_.-])(?:NOV(?:ICE)?|BSC|BASIC|ADV(?:ANCED)?|EXT(?:REME)?|MAS(?:TER)?|MST|MSTR)$", "", RegexOptions.IgnoreCase);
                    return "DTX\n" + directory + "\n" + title + "\n" + c.Artist;
                }, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.ToArray()).ToArray();
            var result = new List<DtxImport[]>();
            var consumed = new HashSet<int>();
            for (int i = 0; i < songs.Length; i++)
            {
                if (consumed.Contains(i)) continue;
                string identity = SongIdentity(songs[i]);
                var candidates = identity == null ? new[] { i } : Enumerable.Range(0, songs.Length)
                    .Where(index => String.Equals(SongIdentity(songs[index]), identity,
                        StringComparison.OrdinalIgnoreCase)).ToArray();
                var parts = candidates.SelectMany(index => songs[index].SelectMany(input => input.Parts).Distinct()).ToArray();
                if (parts.Length != parts.Distinct().Count()) candidates = new[] { i };
                result.Add(candidates.SelectMany(index => songs[index]).ToArray());
                foreach (int index in candidates) consumed.Add(index);
            }
            return result.ToArray();
        }

        static string SongIdentity(DtxImport[] inputs)
        {
            var first = inputs[0];
            string directory = Path.GetDirectoryName(first.Member) ?? "";
            if (inputs.Any(input => !input.HasTitle || !String.Equals(input.Title, first.Title, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(input.Artist, first.Artist, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetDirectoryName(input.Member) ?? "", directory, StringComparison.OrdinalIgnoreCase))) return null;
            return directory + "\n" + first.Title + "\n" + first.Artist;
        }

        internal Document Convert(DtxImport[] selection = null)
        {
            ImportWarnings.Clear();
            var known = selection == null ? Charts : Charts.Where(c => selection.Any(s => s.Member == c.Member)).ToArray();
            var unidentified = known.Where(c => !c.Difficulty.HasValue).ToArray();
            if (known.Length > 1 && unidentified.Length != 0)
                throw new InvalidDataException("无法识别谱面难度。请使用 SET.def 或在文件名加上 NOV、BSC、ADV、EXT 或 MAS：" +
                    String.Join("、", unidentified.Select(c => c.Member)));
            var inputs = selection ?? Charts.Select(Read).ToArray();
            var duplicate = inputs.SelectMany(input => input.Parts.Select(part => new { Part = part, Level = input.SuggestedDifficulty, input.Member }))
                .GroupBy(slot => new { slot.Part, slot.Level }).FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null)
                throw new InvalidDataException("来源包含重复谱面 " + CustomPackage.Parts[duplicate.Key.Part] + " " +
                    SequenceBlock.DifficultyNames[duplicate.Key.Level] + "：" + String.Join("、", duplicate.Select(slot => slot.Member)));
            var prefix = Regex.Match(Path.GetFileNameWithoutExtension(PathName), @"^([0-9]{4,10})(?:[. _-]|$)");
            uint id = 0;
            if (prefix.Success) UInt32.TryParse(prefix.Groups[1].Value, out id);
            var documents = new List<Document>();
            var partBackings = new GfdmAudio.Pcm[3];
            foreach (var input in inputs)
            {
                var converted = input.Convert(id, input.SuggestedDifficulty);
                var candidate = converted[0].ImportedBacking;
                if (candidate != null)
                {
                    foreach (int part in input.Parts)
                    {
                        if (partBackings[part] == null) partBackings[part] = candidate;
                        else if (!CustomDtxBacking.Equal(partBackings[part], candidate))
                            throw new InvalidDataException(CustomPackage.Parts[part] + " 各难度的伴奏不同，无法合并为同一乐器的谱面。");
                    }
                }
                foreach (var document in converted)
                    document.ImportedBacking = document.Sequence.Blocks.Where(block => block.Editable)
                        .Select(block => partBackings[block.Part]).FirstOrDefault(pcm => pcm != null);
                documents.AddRange(converted);
            }
            var backings = partBackings.Where(pcm => pcm != null).ToArray();
            bool shared = backings.Length == 0 || backings.All(pcm => CustomDtxBacking.Equal(backings[0], pcm));
            var backing = shared ? backings.FirstOrDefault() : null;
            if (CustomDtxTiming.Align(documents.ToArray()))
                ImportWarnings.Add("各乐器的局部 BPM 或拍点不同，已按绝对演奏时间映射到统一节拍，音符与 HOLD 的时间保持不变。");
            var result = CustomPackage.CombineDtx(id, PathName, inputs, documents.ToArray(), backing);
            if (!shared) Array.Copy(partBackings, result.ImportedPartBackings, partBackings.Length);
            return result;
        }

        string ReadText(string member)
        {
            var entry = entries[member];
            if (entry.Size > TextLimit) throw new InvalidDataException("ZIP 内的谱面文本过大 " + member);
            using (var bytes = new MemoryStream((int)entry.Size))
            {
                CopyEntry(entry, bytes, member);
                return DtxImport.DecodeText(bytes.ToArray());
            }
        }

        // Resolve only against archive members. Relative references may traverse folders inside the ZIP.
        string Find(string chart, string reference, string wavDirectory = null)
        {
            if (String.IsNullOrWhiteSpace(reference) || Path.IsPathRooted(reference)) return null;
            string parent = Path.GetDirectoryName(chart) ?? "";
            if (!String.IsNullOrWhiteSpace(wavDirectory))
            {
                if (Path.IsPathRooted(wavDirectory)) return null;
                parent = Path.Combine(parent, wavDirectory);
            }
            var path = new List<string>();
            foreach (string segment in (parent + "/" + reference).Replace('\\', '/').Split('/'))
            {
                if (segment.Length == 0 || segment == ".") continue;
                if (segment == "..")
                {
                    if (path.Count == 0) return null;
                    path.RemoveAt(path.Count - 1);
                }
                else path.Add(segment);
            }
            string member = String.Join("/", path);
            if (member.Length != 0 && looseRoot != null && !entries.ContainsKey(member))
            {
                string file = CustomArchives.SafePath(looseRoot, member);
                if (File.Exists(file)) Index(member, new FileInfo(file).Length, () => File.OpenRead(file));
            }
            return entries.ContainsKey(member) ? member : null;
        }

        internal string Audio(string chart, string name, string wavDirectory)
        {
            string member = Find(chart, name, wavDirectory) ?? Find(chart, name);
            if (member == null && HasExtension(name, ".xa"))
            {
                string wav = Path.ChangeExtension(name, ".wav");
                member = Find(chart, wav, wavDirectory) ?? Find(chart, wav);
            }
            return member == null ? null : Materialize(chart, member);
        }

        internal string Media(string chart, string name)
        {
            string member = Find(chart, name);
            return member == null ? null : Materialize(chart, member);
        }

        internal string[] MediaWarnings(DtxImport[] inputs)
        {
            return inputs.SelectMany(c => new[] { c.CoverReference, c.PreviewReference, c.VideoReference }
                .Where(reference => !String.IsNullOrWhiteSpace(reference) && Find(c.Member, reference) == null)
                .Select(reference => c.Member + " · 找不到素材 " + reference)).Concat(ImportWarnings).Distinct().ToArray();
        }

        internal string CopySources(string project, DtxImport[] inputs, string prefix = "source")
        {
            prefix = CustomArchives.MemberName(prefix.TrimEnd('/', '\\'));
            var video = inputs.Select(c => Find(c.Member, c.VideoReference)).Where(m => m != null).Distinct().ToArray();
            var sets = inputs.Where(c => setSlots.ContainsKey(c.Member)).Select(c => setSlots[c.Member].Set);
            var media = inputs.Where(c => chartMedia.ContainsKey(c.Member)).SelectMany(c => chartMedia[c.Member]);
            var take = media.Concat(inputs.Select(c => c.Member)).Concat(sets).Concat(video)
                .Where(m => m != null).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string member in take)
            {
                if (entries[member].Size > MediaLimit) throw new InvalidDataException("来源素材过大 " + member);
                string output = CustomArchives.SafePath(project, prefix + "/" + member);
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                using (var stream = new FileStream(output, FileMode.CreateNew)) CopyEntry(entries[member], stream, member);
            }
            return video.Length == 0 ? null : prefix + "/" + video[0];
        }

        string Materialize(string chart, string member)
        {
            HashSet<string> used;
            if (!chartMedia.TryGetValue(chart, out used)) chartMedia.Add(chart, used = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            used.Add(member);
            string result;
            if (localMedia.TryGetValue(member, out result)) return result;
            var entry = entries[member];
            if (entry.Size > AudioLimit || mediaSize + entry.Size > MediaLimit)
                throw new InvalidDataException("ZIP 引用的素材过大 " + member);
            if (directory == null)
            {
                directory = Path.Combine(Path.GetTempPath(), "gitadora-dtx-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
            }
            // Keep names independent of archive paths and case aliases.
            result = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(member));
            using (var output = new FileStream(result, FileMode.CreateNew)) CopyEntry(entry, output, member);
            mediaSize += entry.Size;
            localMedia.Add(member, result);
            return result;
        }

        static void CopyEntry(Input entry, Stream output, string member)
        {
            using (var input = entry.Open())
            {
                var buffer = new byte[81920];
                long total = 0;
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    total += count;
                    if (total > entry.Size) throw new InvalidDataException("成员超出申报长度 " + member);
                    output.Write(buffer, 0, count);
                }
                if (total != entry.Size) throw new InvalidDataException("成员不完整 " + member);
            }
        }

        public void CloseArchive()
        {
            if (zip == null) return;
            zip.Dispose();
            zip = null;
        }

        public void Dispose()
        {
            CloseArchive();
            if (directory == null) return;
            try { Directory.Delete(directory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            directory = null;
        }
    }
}
