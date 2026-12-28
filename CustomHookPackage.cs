using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GitadoraAudio;

namespace GfdmChartEditor
{
    sealed class CustomHookPackage
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly Regex ChartName = new Regex(@"^[dg]([0-9]+)\.sq3$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ArchiveName = new Regex(@"^m([0-9]+)_(?:seq|bgm)(?:-p[0-9]+)?\.ifs$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex MediaName = new Regex(@"^(?:spu[0-9]+[dg]\.va3|bgm[0-9]+[d_][g_][b_]k(?:_xg)?\.bin)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly HashSet<string> GeneratedMdbFields = new HashSet<string>(new[] {
            "music_id", "seq_id", "title_name", "artist_name", "xg_diff_list", "first_ver", "xg_seq_flag", "contain_stat",
            "seq_flag", "is_classic_seq", "is_enjoy_seq", "ej_diff_list"
        }, StringComparer.Ordinal);

        internal readonly string Root;
        internal readonly CustomProject Project;
        internal readonly bool OriginalGameResources;
        internal readonly bool PackedChartsOnly;
        internal readonly string[] Warnings;
        internal Sequence[] SourceSequences;
        internal Dictionary<string, string> Fingerprint;
        internal Document Document { get { return Project.Document; } }
        internal ProjectSettings Settings { get { return Project.Settings; } }

        CustomHookPackage(string root, Document document, ProjectSettings settings, bool originalGameResources, bool packedChartsOnly,
            Sequence[] sources, List<string> warnings, Dictionary<string, string> fingerprint)
        {
            Root = root;
            OriginalGameResources = originalGameResources;
            PackedChartsOnly = packedChartsOnly;
            SourceSequences = sources;
            Warnings = warnings.ToArray();
            Fingerprint = fingerprint;
            Project = new CustomProject(root, settings, document, null, null, false) { HookPackage = this };
            Project.MarkHookPackageSaved();
        }

        internal static bool IsPackagePath(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) return false;
            string path = Path.GetFullPath(input);
            bool directory = Directory.Exists(path);
            string root = directory ? path : Path.GetDirectoryName(path);
            if (root == null || !Directory.Exists(root) || File.Exists(Path.Combine(root, CustomProject.FileName)) ||
                !File.Exists(Path.Combine(root, CustomProjectXml.MdbFile))) return false;
            string leaf = Path.GetFileName(path);
            if (!directory && !ChartName.IsMatch(leaf) && !ArchiveName.IsMatch(leaf) &&
                !CustomProjectXml.Files.Contains(leaf, StringComparer.OrdinalIgnoreCase) &&
                !leaf.Equals("export-report.json", StringComparison.OrdinalIgnoreCase)) return false;
            return File.Exists(Path.Combine(root, "export-report.json")) ||
                File.Exists(Path.Combine(root, CustomProjectXml.NotesFile)) &&
                File.Exists(Path.Combine(root, CustomProjectXml.PhraseFile)) &&
                Directory.EnumerateFiles(root).Select(Path.GetFileName).Any(name => ChartName.IsMatch(name) || ArchiveName.IsMatch(name));
        }

        internal static CustomHookPackage TryOpen(string input)
        {
            if (!IsPackagePath(input)) return null;
            string selected = Path.GetFullPath(input);
            string root = CustomProject.Folder(Directory.Exists(selected) ? selected : Path.GetDirectoryName(selected));
            var fingerprint = CustomHookPackageSave.Capture(root);
            var warnings = new List<string>();
            string mdbPath = CustomArchives.SafePath(root, CustomProjectXml.MdbFile);
            var mdb = ReadRow(mdbPath, "mdb_data");
            uint id = ReadId(mdb, "music_id");
            uint resourceId = mdb.Element("seq_id") == null ? id : ReadId(mdb, "seq_id");
            string tag = id.ToString(Invariant);
            var match = ChartName.Match(Path.GetFileName(selected));
            if (!match.Success) match = ArchiveName.Match(Path.GetFileName(selected));
            if (match.Success && match.Groups[1].Value != tag)
                throw new InvalidDataException("Hook package filename does not match mdb.xml music_id: " + Path.GetFileName(selected));
            uint folderId;
            if (UInt32.TryParse(Path.GetFileName(root), NumberStyles.None, Invariant, out folderId) && folderId != id)
                throw new InvalidDataException("Hook package folder does not match mdb.xml music_id: " + root);

            var report = ReadReport(root);
            object mode, phraseStatus;
            bool originalGameResources = resourceId != id ||
                report.TryGetValue("project_mode", out mode) && String.Equals(mode as string, "edit", StringComparison.Ordinal);
            bool packedChartsOnly = !originalGameResources && String.Equals(CustomPackage.StringValue(report, "chart_storage"),
                CustomHookExport.PackedChartStorage, StringComparison.Ordinal);
            string seqPath = CustomArchives.SafePath(root, "m" + tag + "_seq.ifs");
            string bgmPath = CustomArchives.SafePath(root, "m" + tag + "_bgm.ifs");
            var seq = ArchiveMembers(seqPath);
            var bgm = ArchiveMembers(bgmPath);
            var sources = new[] { false, true }.Select(strings => ReadSequence(root, tag, id, strings, seq, packedChartsOnly, warnings))
                .Where(sequence => sequence != null).ToArray();
            var charts = sources.SelectMany(sequence => sequence.Blocks).Where(block => block.Editable).ToArray();
            if (charts.Length == 0) throw new InvalidDataException("Hook package has no editable SQ3 charts for song " + tag + ".");
            var timing = sources.SelectMany(sequence => sequence.Blocks).Where(block => block.Kind == 1)
                .OrderByDescending(block => block.End).First();
            // Keep the source blocks available for preserving the on-disk layout and validating edits on save.
            var combined = Sequence.Combine(id, timing, charts);
            var document = new Document { Name = "Hook " + tag + ".sq3", Source = mdbPath, OriginalMusicId = id, Sequence = combined,
                ArchivePath = File.Exists(seqPath) ? seqPath : null };

            string notesPath = CustomArchives.SafePath(root, CustomProjectXml.NotesFile);
            var notes = File.Exists(notesPath) ? ReadRow(notesPath, "seq_info", id) : null;
            var settings = SettingsFromMdb(mdb, notes, id, resourceId, charts, originalGameResources);
            string phrasePath = CustomArchives.SafePath(root, CustomProjectXml.PhraseFile);
            if (File.Exists(phrasePath))
            {
                var phrases = new PhraseTable(phrasePath).ForSong(id);
                if (phrases.Length == 0) throw new InvalidDataException("phrase_address_list.xml has no sections for song " + tag + ".");
                settings.Phrases = phrases.Select(section => new ProjectPhrase { Milliseconds = section.Milliseconds, Type = section.Type }).ToArray();
                CustomProject.ValidatePhrases(settings.Phrases);
                settings.PhraseConfirmed = !report.TryGetValue("phrase_status", out phraseStatus) ||
                    !String.Equals(phraseStatus as string, "needs_confirmation", StringComparison.Ordinal);
                document.PhrasePath = phrasePath;
            }
            document.Phrases = CustomProject.ToPhrases(settings);

            var stock = originalGameResources ? OriginalGameMembers(root, resourceId) : new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
            AttachMedia(document, charts, tag, resourceId.ToString("0000", Invariant), seq, bgm, stock, warnings);
            return new CustomHookPackage(root, document, settings, originalGameResources, packedChartsOnly, sources, warnings, fingerprint);
        }

        static XElement ReadRow(string path, string name, uint? song = null)
        {
            XElement root;
            bool binary;
            using (var stream = File.OpenRead(path)) root = CustomProjectXml.ReadDocument(stream, out binary);
            var rows = (root.Name == name ? new[] { root } : root.Elements(name))
                .Where(row => !song.HasValue || (uint?)row.Element("music_id") == song.Value).ToArray();
            if (rows.Length != 1)
                throw new InvalidDataException(Path.GetFileName(path) + " must contain exactly one matching " + name + " row.");
            return rows[0];
        }

        static uint ReadId(XElement row, string field)
        {
            uint id;
            if (!UInt32.TryParse((string)row.Element(field), NumberStyles.Integer, Invariant, out id) || id == 0 || id > Int32.MaxValue)
                throw new InvalidDataException("Invalid Hook package MDB field: " + field);
            return id;
        }

        static Dictionary<string, object> ReadReport(string root)
        {
            string path = CustomArchives.SafePath(root, "export-report.json");
            if (File.Exists(path) && new FileInfo(path).Length <= 1024 * 1024)
            {
                try
                {
                    var report = CustomPackage.Json().DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
                    if (report != null) return report;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return new Dictionary<string, object>(StringComparer.Ordinal);
        }

        static Dictionary<string, Asset> ArchiveMembers(string path)
        {
            var result = new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path) || Ifs.Placeholder(path)) return result;
            foreach (var member in Ifs.Members(path))
            {
                string name = Path.GetFileName(member.Name);
                if (!ChartName.IsMatch(name) && !MediaName.IsMatch(name)) continue;
                if (result.ContainsKey(name)) throw new InvalidDataException("Duplicate Hook archive member: " + name);
                result.Add(name, member);
            }
            return result;
        }

        static Asset Find(IDictionary<string, Asset> assets, string name)
        {
            Asset asset;
            return assets.TryGetValue(name, out asset) ? asset : null;
        }

        static Sequence ReadSequence(string root, string tag, uint id, bool strings, IDictionary<string, Asset> packed,
            bool packedChartsOnly, List<string> warnings)
        {
            string name = (strings ? "g" : "d") + tag + ".sq3";
            string path = CustomArchives.SafePath(root, name);
            var member = Find(packed, name);
            if (packedChartsOnly || !File.Exists(path)) return member == null ? null : ValidateSequence(member.Read(), name, id, strings);
            try
            {
                byte[] bytes = Asset.Loose(path).Read();
                var standalone = ValidateSequence(bytes, name, id, strings);
                if (member != null && !bytes.SequenceEqual(member.Read()))
                    warnings.Add(name + " differs from its SEQ IFS member. The standalone chart was loaded.");
                return standalone;
            }
            catch (InvalidDataException)
            {
                if (member == null) throw;
                warnings.Add(name + " is invalid or has a different song ID. The SEQ IFS chart was loaded.");
                return ValidateSequence(member.Read(), name, id, strings);
            }
        }

        static Sequence ValidateSequence(byte[] bytes, string name, uint id, bool strings)
        {
            var sequence = Sequence.Read(bytes);
            var charts = sequence.Blocks.Where(block => block.Editable).ToArray();
            if (!sequence.Modern || sequence.MusicId != id || charts.Length == 0 ||
                charts.Any(block => block.Strings != strings || block.Level >= SequenceBlock.DifficultyNames.Length) ||
                charts.GroupBy(block => new { block.Part, block.Level }).Any(group => group.Count() > 1) ||
                !sequence.Blocks.Any(block => block.Kind == 1 && block.Rate > 0 && block.BeatDivision > 0))
                throw new InvalidDataException("Invalid Hook SQ3 song ID, instrument, timing or difficulty: " + name);
            return sequence;
        }

        static ProjectSettings SettingsFromMdb(XElement mdb, XElement notes, uint id, uint resourceId, SequenceBlock[] charts, bool originalGameResources)
        {
            var levels = ((string)mdb.Element("xg_diff_list") ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                .Select(value => Int32.Parse(value, Invariant)).ToArray();
            var settings = new ProjectSettings {
                SourceId = id, TargetId = id, ResourceSeqId = resourceId, EditMode = true,
                Title = (string)mdb.Element("title_name") ?? id.ToString(Invariant),
                Artist = (string)mdb.Element("artist_name") ?? "", FirstVersion = (string)mdb.Element("first_ver") ?? "30 29",
                EditMdbXml = originalGameResources ? mdb.ToString(SaveOptions.DisableFormatting) : null,
                EditNotesXml = originalGameResources && notes != null ? notes.ToString(SaveOptions.DisableFormatting) : null,
                DtxVolumeEncoding = CustomNativeVolume.CurrentEncoding
            };
            var fields = new HashSet<string>(CustomHookExport.CatalogTemplate().Element("mdb_data").Elements()
                .Select(field => field.Name.LocalName), StringComparer.Ordinal);
            settings.MdbFields = mdb.Elements().Where(field => fields.Contains(field.Name.LocalName) && !GeneratedMdbFields.Contains(field.Name.LocalName))
                .ToDictionary(field => field.Name.LocalName, field => field.Value, StringComparer.Ordinal);
            foreach (var part in charts.GroupBy(block => block.Part))
                settings.Ratings[CustomPackage.Parts[part.Key]] = part.ToDictionary(block => CustomPackage.Levels[block.Level], block =>
                {
                    int index = (block.Part == 0 ? 5 : block.Part == 1 ? 0 : 10) + block.Level;
                    return index < levels.Length && levels[index] > 0 ? levels[index] : 100;
                });
            return settings;
        }

        static Dictionary<string, Asset> OriginalGameMembers(string root, uint resourceId)
        {
            var result = new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
            var customs = Directory.GetParent(root);
            if (customs == null || customs.Parent == null || !customs.Name.Equals("customs", StringComparison.OrdinalIgnoreCase))
                return result;
            string tag = resourceId.ToString("0000", Invariant);
            foreach (string suffix in new[] { "_seq.ifs", "_seq-p0.ifs", "_bgm.ifs", "_bgm-p0.ifs" })
            {
                string path = CustomArchives.SafePath(customs.Parent.FullName,
                    "data/ifs_pack/d" + tag.Substring(0, 3) + "/m" + tag + suffix);
                foreach (var asset in ArchiveMembers(path))
                    if (!result.ContainsKey(asset.Key)) result.Add(asset.Key, asset.Value);
            }
            return result;
        }

        static void AttachMedia(Document document, SequenceBlock[] charts, string tag, string resourceTag,
            IDictionary<string, Asset> seq, IDictionary<string, Asset> bgm, IDictionary<string, Asset> stock, List<string> warnings)
        {
            foreach (bool strings in charts.Select(chart => chart.Strings).Distinct())
            {
                int side = strings ? 1 : 0;
                string suffix = strings ? "g.va3" : "d.va3";
                var bank = Find(seq, "spu" + tag + suffix) ?? Find(stock, "spu" + resourceTag + suffix);
                if (bank != null) document.SoundBanks[side] = new SoundBank(bank.Read(), true, bank.Name);
                else warnings.Add("No VA3 sound bank was found for " + (strings ? "GF/Bass." : "DM."));
            }
            document.Bank = chart =>
            {
                var bank = document.SoundBanks[chart.Strings ? 1 : 0];
                return bank == null ? null : (Func<byte[]>)(() => bank.Bytes);
            };
            Func<string, Asset> backing = suffix =>
                Find(bgm, "bgm" + tag + suffix + "_xg.bin") ?? Find(bgm, "bgm" + tag + suffix + ".bin") ??
                Find(stock, "bgm" + resourceTag + suffix + "_xg.bin") ?? Find(stock, "bgm" + resourceTag + suffix + ".bin");
            var fullMix = backing("___k");
            document.BaseBacking = fullMix == null ? null : (Func<byte[]>)fullMix.Read;
            document.IfsBacking = chart => backing(chart.Part == 0 ? "_gbk" : chart.Part == 2 ? "d__k" : "d_bk") ?? fullMix;
            if (!charts.Any(chart => document.IfsBacking(chart) != null))
                warnings.Add("No BGM accompaniment was found.");
        }
    }
}
