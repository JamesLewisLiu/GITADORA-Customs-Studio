using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class ProjectTest
    {
        internal static void NativeLayout(string imported, string actualCopy, string blank)
        {
            Func<int, string[]> nativeFiles = id => CustomProjectXml.Files.Concat(new[] { "d" + id + ".sq3", "m" + id + "_seq.ifs",
                "m" + id + "_bgm.ifs", "cover.png" }).ToArray();
            Action<string, int> checkLayout = (path, id) =>
            {
                Check(File.Exists(Path.Combine(path, CustomProject.FileName)), "Studio project manifest was not saved");
                Check(nativeFiles(id).All(name => File.Exists(Path.Combine(path, name))), "Template files were not saved at the project root");
                foreach (string file in CustomProjectXml.Files)
                    Check((int)XElement.Load(Path.Combine(path, file)).Element("music_id") == id, "Root XML ID did not match filenames");
                Check(Sequence.Read(File.ReadAllBytes(Path.Combine(path, "d" + id + ".sq3"))).MusicId == id, "Root SQ3 ID did not match filenames");
                string seq = Path.Combine(path, "m" + id + "_seq.ifs");
                Check(Ifs.Members(seq).Count == 3 && Ifs.Members(Path.Combine(path, "m" + id + "_bgm.ifs")).Count == 6, "Missing native IFS members");
            };
            checkLayout(imported, 20000);
            var created = CustomProject.Open(imported, false);
            Check(created.Document.Sequence.Blocks.Count(b => b.Editable) == 4, "Imported project could not reopen");
            int? theme = created.Settings.ThemeMovieId;
            Check(theme.HasValue && CustomProjectVideo.Themes.Contains(theme.Value) && created.Settings.FirstVersion == "30 29" &&
                (int)XElement.Load(Path.Combine(imported, CustomProjectXml.MdbFile)).Element("xg_movie_disp_id") == theme.Value &&
                (int)XElement.Load(Path.Combine(imported, CustomProjectXml.MdbFile)).Element("data_ver") == 115 &&
                created.Settings.Video != null && File.Exists(created.Asset(created.Settings.Video)) && !Directory.GetFiles(imported, "mv*.wmv").Any(),
                "DTX theme or latest first_ver was not saved to the root MDB");
            var originalOverrides = created.Settings.MdbFields;
            try
            {
                created.Settings.MdbFields = new Dictionary<string, string>(originalOverrides);
                created.Settings.MdbFields["xg_movie_disp_type"] = "4";
                created.Settings.MdbFields["xg_movie_disp_id"] = "22";
                created.Settings.CompatibleVideo = "assets/verified-video.wmv";
                var videoRow = CustomProjectXml.Mdb(created.Settings, created.Document.Sequence.Blocks);
                Check((int)videoRow.Element("xg_movie_disp_type") == 0 && (int)videoRow.Element("xg_movie_disp_id") == -1 &&
                    created.Settings.ThemeMovieId == theme, "Custom video was overridden by a fallback theme or lost the saved theme");
            }
            finally { created.Settings.CompatibleVideo = null; created.Settings.MdbFields = originalOverrides; }
            created.Save(false);
            Check(CustomProject.Open(imported, false).Settings.ThemeMovieId == theme, "Saved DTX theme changed on reopen");

            Check(!File.Exists(Path.Combine(actualCopy, CustomProject.FileName)), "Expected an existing package without any Studio metadata");
            string actualRoot = Path.GetFullPath(actualCopy).TrimEnd('\\', '/');
            Func<Dictionary<string, string>> actualFiles = () => Directory.GetFiles(actualRoot, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path.Substring(actualRoot.Length + 1).Replace('\\', '/'), CustomProject.ShaFile, StringComparer.OrdinalIgnoreCase);
            var before = actualFiles();
            Reject<InvalidDataException>(() => CustomProject.Open(actualCopy, false), "Bare package was accepted as a Studio project");
            var after = actualFiles();
            Check(before.Count == after.Count && before.All(file => after.ContainsKey(file.Key) && after[file.Key] == file.Value) &&
                !File.Exists(Path.Combine(actualCopy, CustomProject.FileName)), "Opening the template package modified or adopted it");

            var seed = CustomProject.CreateBlank(blank, "空白项目", "", 20009, 0, 120, 8);
            checkLayout(blank, 20009);
            Check(!seed.Document.Sequence.Blocks.Any(b => b.Editable), "Native draft created extra difficulties");
            foreach (var asset in Ifs.Members(Path.Combine(blank, "m20009_bgm.ifs")))
                Check(Adpcm.ReadBgm(asset.Read()).Samples.All(n => Math.Abs(n) <= 32), "Draft BGM exceeds the ADPCM quantization floor");

            foreach (string file in nativeFiles(20009)) File.Delete(Path.Combine(blank, file));
            var migrated = CustomProject.Open(blank, false);
            migrated.Save(false);
            checkLayout(blank, 20009);

            var mdbPath = Path.Combine(blank, CustomProjectXml.MdbFile);
            var mdb = XElement.Load(mdbPath);
            mdb.Element("title_name").Value = "独立项目测试";
            mdb.Save(mdbPath);
            var reread = CustomProject.Open(blank, false);
            Check(reread.Settings.Title == "独立项目测试", "Managed project did not reread its edited root XML");
            reread.Save(false);
            reread.Settings.TargetId = 20010;
            reread.Save(false);
            checkLayout(blank, 20010);
            Check(!File.Exists(Path.Combine(blank, "d20009.sq3")) && !File.Exists(Path.Combine(blank, "m20009_bgm.ifs")), "Previous chart ID files were left behind");
            Console.WriteLine("PASS DTX and blank template layouts, bare package rejection without changes, legacy layout repair, root XML reread and target ID rename");
        }

        internal static void EditProject(string root)
        {
            root = Path.GetFullPath(root);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("EDIT test output already exists: " + root);
            string game = Path.Combine(root, "game"), music = Path.Combine(game, "data", "music", "2081");
            string xml = Path.Combine(game, "data", "product", "xml");
            Directory.CreateDirectory(music);
            Directory.CreateDirectory(xml);
            var drums = Sequence.New(true, 0, 2081, 120, 4, false);
            var guitar = Sequence.New(true, 1, 2081, 120, 4, false);
            foreach (var sequence in new[] { drums, guitar })
            {
                var chart = sequence.Blocks.Single(b => b.Editable);
                chart.Events = chart.Replace(null, chart.Edit(null, 150, 1, false, 1, 100, 20, 0, WailDirection.None, new BeatGrid(sequence, chart)));
            }
            var pcm = new Pcm(Enumerable.Range(0, 4800).Select(i => (short)(2000 * Math.Sin(i / 5.0))).ToArray(), 48000, 1);
            var sample = new DtxAudio.Sample { Id = 1, Name = "original", Pan = 64, Pcm = pcm };
            byte[] drumBank = DtxAudio.CreateBank(new[] { sample }, false), stringBank = DtxAudio.CreateBank(new[] { sample }, true);
            string source = Path.Combine(music, "m2081_seq.ifs");
            File.WriteAllBytes(source, CustomArchives.CreateIfs(new Dictionary<string, byte[]> {
                { "d2081.sq3", drums.Encode() }, { "g2081.sq3", guitar.Encode() }, { "spu2081d.va3", drumBank }, { "spu2081g.va3", stringBank }
            }));
            File.WriteAllBytes(Path.Combine(music, "m2081_bgm.ifs"), CustomArchives.CreateIfs(new Dictionary<string, byte[]> {
                { "bgm2081___k.bin", CustomAudio.EncodeBmp(pcm) }
            }));
            var original = CustomProjectXml.Mdb(new ProjectSettings { TargetId = 2081, Title = "原版 EDIT", Artist = "Original" },
                drums.Blocks.Concat(guitar.Blocks));
            original.Element("first_ver").Value = "17 16";
            original.Element("data_ver").Value = "177";
            original.Element("genre").Value = "3";
            original.Element("xg_movie_disp_type").Value = "0";
            original.Element("xg_movie_disp_id").Value = "-1";
            int[] sourceRatings = original.Element("xg_diff_list").Value.Split(' ').Select(Int32.Parse).ToArray();
            sourceRatings[4] = 890;
            sourceRatings[9] = 700;
            sourceRatings[12] = 650;
            original.Element("xg_diff_list").Value = String.Join(" ", sourceRatings);
            original.Element("xg_seq_flag").Value = "11";
            original.Element("contain_stat").Value = "2 2";
            string mdb = Path.Combine(xml, "mdb_gw_delta1.xml");
            new XElement("mdb", original).Save(mdb);
            var originalNotes = new NotesInfo(2081, new[] { drums, guitar }).CreateRow();
            var extraGuitar = originalNotes.Element("gf").Element("seq_type0").Element("diff_level4");
            extraGuitar.Element("notes_nr").Value = "99";
            extraGuitar.Element("fret").Value = "99 0 0 0 0 0";
            var extraBass = originalNotes.Element("gf").Element("seq_type1").Element("diff_level2");
            extraBass.Element("notes_nr").Value = "77";
            extraBass.Element("fret").Value = "77 0 0 0 0 0";
            var extraDrums = originalNotes.Element("dm").Element("diff_level4");
            extraDrums.Element("notes_nr").Value = "45";
            extraDrums.Element("pad").Value = "45 0 0 0 0 0 0 0 0";
            new XElement("seq_xg", originalNotes).Save(Path.Combine(xml, "notes_info.xml"));
            string loose = Path.Combine(music, "d2081.sq3");
            File.WriteAllBytes(loose, drums.Encode());
            var sources = Directory.GetFiles(game, "*", SearchOption.AllDirectories).ToDictionary(path => path, CustomProject.ShaFile);
            string destination = Path.Combine(root, "edit-project");
            var project = CustomEditProject.Create(destination, Editor.ReadPath(source), source, mdb, original);
            Action<string> checkLayout = path =>
            {
                Check(CustomProjectXml.Files.Concat(new[] { "d2081.sq3", "g2081.sq3" }).All(file => File.Exists(Path.Combine(path, file))),
                    "EDIT project or export did not contain all XML and direct SQ3 files");
                Check(!Directory.GetFiles(path).Any(file => Path.GetExtension(file).Equals(".ifs", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(file) == "cover.png" || Path.GetExtension(file).Equals(".wmv", StringComparison.OrdinalIgnoreCase)),
                    "EDIT generated an IFS, cover or copied video");
            };
            checkLayout(destination);
            Check(project.Settings.EditMode && project.Settings.SourceId == 2081 && project.Settings.TargetId == 2081 &&
                project.Settings.ResourceSeqId == 2081 && project.Settings.FirstVersion == "17 16" && !project.Settings.ThemeMovieId.HasValue &&
                project.Document.Sequence.Blocks.Count(b => b.Editable) == 2, "EDIT metadata or joined chart blocks were not restored");
            var drumChart = project.Document.Sequence.Blocks.Single(b => b.Editable && b.Part == 0);
            Check(project.Document.Bank(drumChart)().SequenceEqual(drumBank) && project.Document.ReadBacking(drumChart).Samples.Any(value => value != 0),
                "EDIT did not reopen original bank and backing references");
            var note = drumChart.Events.Single(drumChart.IsNote);
            drumChart.Events = drumChart.Replace(note, drumChart.Edit(note, note.Tick, drumChart.Lane(note), false, drumChart.Sound(note), 91,
                drumChart.Length(note), drumChart.Hold(note), drumChart.Wailing(note), new BeatGrid(project.Document.Sequence, drumChart)));
            var savedBank = new SoundBank(drumBank, true, "edited-bank.va3");
            savedBank.SetMix(savedBank.Decoder.Samples.First(), 110, 60);
            project.Document.SoundBanks[0] = savedBank;
            project.Save(false);
            var reopened = CustomProject.Open(destination, false);
            var reopenedChart = reopened.Document.Sequence.Blocks.Single(b => b.Editable && b.Part == 0);
            Check(reopenedChart.Volume(reopenedChart.Events.Single(reopenedChart.IsNote)) == 91 &&
                reopened.Document.SoundBanks[0].Bytes.SequenceEqual(savedBank.Bytes), "EDIT snapshot lost chart or saved bank changes");
            var editMdb = XElement.Load(Path.Combine(destination, CustomProjectXml.MdbFile));
            Check((string)editMdb.Element("first_ver") == "17 16" && (int)editMdb.Element("data_ver") == 177 &&
                (int)editMdb.Element("genre") == 3 && (int)editMdb.Element("xg_movie_disp_type") == 0 &&
                (int)editMdb.Element("xg_movie_disp_id") == -1, "EDIT overwrote original MDB version or video fields");
            Reject<InvalidDataException>(() => CustomHookExport.Export(reopened, Path.Combine(root, "unsupported-custom"), mode: HookExportMode.Custom),
                "Custom export accepted an EDIT project dependent on original game resources");
            string exported = CustomHookExport.Export(reopened, Path.Combine(root, "delivery"), mode: HookExportMode.Edit);
            checkLayout(exported);
            var receipt = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(Path.Combine(exported, "export-report.json"))));
            Check((string)receipt["project_mode"] == "edit" && (string)receipt["chart_storage"] == "standalone_sq3" &&
                (string)receipt["media_status"] == "original_game_resources",
                "EDIT export did not report reuse of original game resources");
            Check((string)receipt["source_chart"] == Path.GetFileName(source) && (string)receipt["source_mdb"] == Path.GetFileName(mdb) &&
                reopened.Settings.EditSource == source && reopened.Settings.GameMdbPath == mdb,
                "The EDIT report exposed local directories or changed the project's resource paths");
            var partial = CustomEditProject.Create(Path.Combine(root, "drum-only-project"), Editor.ReadPath(loose), loose, mdb, original);
            var partialDrum = partial.Document.Sequence.Blocks.Single(b => b.Editable);
            partialDrum.Events = partialDrum.Replace(null, partialDrum.Edit(null, 300, 2, false, 1, 100, 20, 0, WailDirection.None,
                new BeatGrid(partial.Document.Sequence, partialDrum)));
            partial.Save(false);
            var partialMdb = CustomProjectXml.Get(partial, CustomProjectXml.MdbFile);
            partialMdb.Element("title_name").Value = "只编辑鼓谱";
            CustomProjectXml.Apply(partial, CustomProjectXml.MdbFile, partialMdb.ToString());
            partial.Save(false);
            var partialReopened = CustomProject.Open(partial.Root, false);
            var partialOutput = CustomHookExport.Export(partialReopened, Path.Combine(root, "drum-only-delivery"));
            var partialSavedMdb = XElement.Load(Path.Combine(partialOutput, CustomProjectXml.MdbFile));
            Check((int)partialSavedMdb.Element("xg_seq_flag") == 11 && (string)partialSavedMdb.Element("contain_stat") == "2 2" &&
                partialSavedMdb.Element("xg_diff_list").Value.Split(' ').Select(Int32.Parse).SequenceEqual(sourceRatings) &&
                !File.Exists(Path.Combine(partialOutput, "g2081.sq3")), "Drum-only EDIT hid the original unedited guitar, bass or drum slots");
            var partialSavedNotes = XElement.Load(Path.Combine(partialOutput, CustomProjectXml.NotesFile));
            Check((int)partialSavedNotes.Element("dm").Element("diff_level1").Element("notes_nr") == 2 &&
                (int)partialSavedNotes.Element("dm").Element("diff_level4").Element("notes_nr") == 45 &&
                (int)partialSavedNotes.Element("gf").Element("seq_type0").Element("diff_level1").Element("notes_nr") == 1 &&
                (int)partialSavedNotes.Element("gf").Element("seq_type0").Element("diff_level4").Element("notes_nr") == 99 &&
                (int)partialSavedNotes.Element("gf").Element("seq_type1").Element("diff_level2").Element("notes_nr") == 77,
                "Drum-only EDIT did not merge new counts with the original unedited Notes entries");
            var wrongNotes = new XElement(partialSavedNotes);
            wrongNotes.Element("gf").Element("seq_type0").Element("diff_level4").Element("notes_nr").Value = "100";
            partialReopened.Settings.NotesXml = wrongNotes.ToString();
            Reject<InvalidDataException>(() => CustomProjectXml.NotesForHook(partialReopened, new[] { partialReopened.Document.Sequence }),
                "EDIT allowed an incorrect manual count for an unedited original slot");
            reopened.Document.Sequence = Sequence.Combine(2081, reopened.Document.Sequence.Blocks.First(b => b.Kind == 1),
                reopened.Document.Sequence.Blocks.Where(b => b.Editable && b.Part == 0).ToArray());
            reopened.Save(false);
            var reduced = CustomProject.Open(reopened.Root, false);
            Check(!File.Exists(Path.Combine(reopened.Root, "g2081.sq3")) && reduced.Document.Sequence.Blocks.Count(b => b.Editable) == 1 &&
                (int)CustomProjectXml.Get(reduced, CustomProjectXml.MdbFile).Element("xg_seq_flag") == 11,
                "Removed EDIT guitar chart was restored from an obsolete project SQ3 or hid the original availability");
            reopened.Settings.TargetId = 2082;
            Reject<InvalidDataException>(() => CustomHookExport.Export(reopened, Path.Combine(root, "renamed")), "EDIT accepted a changed target ID");
            reopened.Settings.TargetId = 2081;
            Check(sources.All(pair => CustomProject.ShaFile(pair.Key) == pair.Value), "EDIT changed an original game resource");
            Console.WriteLine("PASS EDIT original metadata, stable versions, joined charts, linked audio, saved edits, unedited slots/Notes, direct XML/SQ3 export and original game hashes");
        }

        internal static void GameXml(string custom, string stock, string output)
        {
            var project = GameXmlProject.OpenFolder(custom);
            Check(project.Selection == 20000 && project.Files.Length == 3 && project.Files.All(f => !f.IsTable), "Custom files not detected by real roots");
            var mdb = project.Files[0];
            var notes = project.Files[1];
            var phrase = project.Files[2];
            Check((int)mdb.Row(20000).Element("xg_seq_flag") == 11 && (int)phrase.Row(20000).Element("num") == 15,
                "Custom values were regenerated instead of being loaded");
            var edited = new XElement(mdb.Row(20000));
            edited.Element("genre").Value = "4";
            Check(mdb.Apply(20000, edited.ToString()), "MDB edit not applied");
            edited = new XElement(phrase.Row(20000));
            edited.Element("address2").Value = "8500";
            Check(phrase.Apply(20000, edited.ToString()), "Phrase edit not applied");
            edited = new XElement(notes.Row(20000));
            var basic = edited.Element("dm").Element("diff_level1").Element("notes_nr");
            basic.Value = ((int)basic + 1).ToString();
            Check(notes.Apply(20000, edited.ToString()), "Notes edit not applied");
            string savedPath = Path.Combine(output, "custom.gdx-xml");
            project.Save(savedPath);
            var loaded = GameXmlProject.OpenProject(savedPath);
            Check(loaded.Selection == 20000 && loaded.Files.All(f => f.Source == null && !f.IsTable) &&
                project.Files.Zip(loaded.Files, (a, b) => XNode.DeepEquals(a.Row(20000), b.Row(20000))).All(x => x), "Custom XML project round trip failed");
            Check((int)loaded.Files[0].Row(20000).Element("xg_seq_flag") == 11 && (int)loaded.Files[2].Row(20000).Element("address2") == 8500,
                "Custom identifiers or metadata changed");
            foreach (var f in loaded.Files) File.WriteAllBytes(Path.Combine(output, f.Name), f.Bytes());
            string bin = Path.Combine(output, "encoded.xml");
            File.WriteAllBytes(bin, BinaryXml.Encode(mdb.Row(20000)));
            var binary = GameXmlProject.OpenFiles(new[] { bin }).Files.Single();
            var binaryFields = binary.Row(20000).Elements().ToArray();
            var textFields = mdb.Row(20000).Elements().ToArray();
            Check(binary.Binary && !binary.IsTable && binaryFields.Length == textFields.Length && binaryFields.Zip(textFields, (a, b) =>
                a.Name == b.Name && a.Value == b.Value && a.Attributes().OrderBy(x => x.Name.ToString()).Select(x => x.ToString()).SequenceEqual(
                    b.Attributes().OrderBy(x => x.Name.ToString()).Select(x => x.ToString()))).All(x => x), "Binary XML auto detection lost content");
            Console.WriteLine("PASS installed 20000 copies: detected three custom rows, edited all files, saved and reopened, preserved xg_seq_flag=11 and 15 phrases");

            var original = GameXmlProject.OpenFolder(stock);
            Check(original.Files.Length == 3 && original.Files.All(f => f.IsTable), "Original tables not detected by real roots");
            var table = original.Files[0];
            int first = table.Ids.Min();
            var other = new XElement(table.Row(table.Ids.Max()));
            var originalRoot = XElement.Load(table.Source);
            edited = new XElement(table.Row(first));
            edited.Element("title_name").Value = "验证修改";
            table.Apply(first, edited.ToString());
            original.Save(Path.Combine(output, "stock.gdx-xml"));
            var reopened = GameXmlProject.OpenProject(Path.Combine(output, "stock.gdx-xml"));
            var reopenedMdb = reopened.Files[0];
            Check(reopened.Files.All(f => f.IsTable) && XNode.DeepEquals(reopenedMdb.Row(first), edited) &&
                XNode.DeepEquals(reopenedMdb.Row(table.Ids.Max()), other), "Original table project lost a row");
            using (var stream = new MemoryStream(reopenedMdb.Bytes()))
            {
                var exported = XElement.Load(stream);
                Check(XNode.DeepEquals(exported.Element("header"), originalRoot.Element("header")) &&
                    exported.Elements("mdb_data").Count() == originalRoot.Elements("mdb_data").Count(), "Original wrapper or header lost");
            }
            Console.WriteLine("PASS original tables: detected all roots, edited one song, kept wrapper, header and other songs after saving and reopening");
        }
        static void Check(bool value, string detail)
        {
            if (!value) throw new InvalidDataException(detail);
        }

        static void Reject<T>(Action run, string detail) where T : Exception
        {
            try { run(); }
            catch (T) { return; }
            throw new InvalidDataException(detail);
        }

        static ProjectHistory History(string project)
        {
            return CustomPackage.Json().Deserialize<ProjectHistory>(File.ReadAllText(Path.Combine(project, CustomProject.FileName)));
        }

        static SequenceBlock Basic(CustomProject project) { return project.Document.Sequence.Blocks.Single(b => b.Editable && b.Level == 1); }

        internal static void Run(string zipProject, string folderProject, string changes, string output)
        {
            var zip = CustomProject.Open(zipProject, false);
            var folder = CustomProject.Open(folderProject, false);
            var z = zip.Settings;
            var f = folder.Settings;
            Check(z.SourceId == 1318 && z.TargetId == 20000 && f.TargetId == 20000 &&
                z.Title == "Yggdrasill (feat.千本松 仁)" && f.Title == z.Title && z.Artist == "TAG" && f.Artist == z.Artist, "Song metadata differs");
            Check(zip.Document.Sequence.Encode().SequenceEqual(folder.Document.Sequence.Encode()), "ZIP and directory SQ3 differ");
            Check(zip.Document.SoundBanks[0].Bytes.SequenceEqual(folder.Document.SoundBanks[0].Bytes) && zip.Document.SoundBanks[1] == null,
                "ZIP and directory banks differ");
            foreach (var pair in new[] { Tuple.Create(z.Backing, f.Backing), Tuple.Create(z.Preview, f.Preview),
                Tuple.Create(z.Cover, f.Cover), Tuple.Create(z.Video, f.Video) })
                Check(CustomProject.ShaFile(zip.Asset(pair.Item1)) == CustomProject.ShaFile(folder.Asset(pair.Item2)), "Portable media differ");
            Check(z.Ratings.Keys.SequenceEqual(new[] { "drum" }) && z.Ratings["drum"].Values.SequenceEqual(new[] { 380, 560, 720, 910 }) &&
                z.Ratings["drum"].OrderBy(p => p.Key).SequenceEqual(f.Ratings["drum"].OrderBy(p => p.Key)), "Incorrect ratings");
            Check(z.Diagnostics.Length == 4 && z.Diagnostics.Zip(f.Diagnostics, (a, b) => a.Level == b.Level && a.Measure == 94 &&
                b.Measure == 94 && a.Channel == 0x65 && b.Channel == 0x65 && a.Id == 48 && b.Id == 48 &&
                a.Reference == "1C" && b.Reference == "1C" && a.Replacement == null && Path.GetFileName(a.Source) == Path.GetFileName(b.Source)).All(x => x),
                "Loss of original missing WAV reference");
            Console.WriteLine("PASS ZIP/directory: source/target, title, four ratings, matching charts and banks, four matching assets and WAV1C diagnostics");

            var edit = CustomProject.Open(changes, false);
            Reject<InvalidDataException>(() => CustomHookExport.Export(edit, edit.Root), "Allowed writing in project");
            Reject<InvalidDataException>(() => CustomHookExport.Export(edit, Path.Combine(edit.Root, "..", "reject-missing")), "Exported unaccepted missing audio");
            var chart = Basic(edit);
            var note = chart.Events.First(n => chart.IsNote(n) && !chart.Auto(n));
            var modified = chart.Edit(note, note.Tick, chart.Lane(note), false, chart.Sound(note), (byte)(chart.Volume(note) ^ 1),
                chart.Length(note), chart.Hold(note), chart.Wailing(note), new BeatGrid(edit.Document.Sequence, chart));
            chart.Events = chart.Replace(note, modified);
            var bank = edit.Document.SoundBanks[0];
            var tone = bank.Decoder.Samples.First(s => s.Valid);
            bank.SetMix(tone, bank.RawVolume(tone) ^ 1, 63);
            edit.Settings.Ratings["drum"]["master"] = 911;
            edit.Settings.Phrases = new[] { new ProjectPhrase(), new ProjectPhrase { Milliseconds = 8800, Type = 2 } };
            edit.Settings.PhraseConfirmed = true;
            edit.Settings.OffsetMs = 100;
            edit.Save(false);
            var reopened = CustomProject.Open(changes, false);
            Check(!reopened.HasChanges() && Basic(reopened).Events.Any(e => e.Bytes.SequenceEqual(modified.Bytes)) &&
                reopened.Document.SoundBanks[0].Bytes.SequenceEqual(bank.Bytes) && reopened.Settings.Ratings["drum"]["master"] == 911 &&
                reopened.Document.Phrases[1].Milliseconds == 8800 && reopened.Settings.PhraseConfirmed && reopened.Settings.OffsetMs == 100,
                "Saved project lost edits");
            var stale = CustomProject.Open(changes, false);
            reopened.Settings.Ratings["drum"]["master"] = 912;
            reopened.Save(true);
            Check(CustomProject.Open(changes, false).HasRecovery && CustomProject.Open(changes, false).Settings.Ratings["drum"]["master"] == 911 &&
                CustomProject.Open(changes, true).Settings.Ratings["drum"]["master"] == 912, "Autosave recovery not independent of manual save");
            stale.Settings.Ratings["drum"]["master"] = 913;
            Reject<IOException>(() => stale.Save(false), "Allowed a stale window to replace recovery");
            string pointer = Path.Combine(changes, CustomProject.FileName);
            byte[] history = File.ReadAllBytes(pointer);
            Reject<IOException>(() => reopened.Save(false, () => { throw new IOException("injected before pointer replacement"); }), "Did not inject interruption");
            Check(history.SequenceEqual(File.ReadAllBytes(pointer)) && CustomProject.Open(changes, true).Settings.Ratings["drum"]["master"] == 912,
                "Interrupted save changed history");
            var versions = History(changes);
            File.AppendAllText(Path.Combine(changes, "revisions", versions.Recovery, "chart.sq3"), "corrupt");
            Check(!CustomProject.Open(changes, false).HasRecovery && CustomProject.Open(changes, true).Settings.Ratings["drum"]["master"] == 911,
                "Corrupt autosave was loaded");
            File.AppendAllText(Path.Combine(changes, "revisions", versions.Current, "chart.sq3"), "corrupt");
            var fallback = CustomProject.Open(changes, false);
            Check(fallback.Notice != null && fallback.Settings.Ratings["drum"]["master"] == 910, "Previous valid snapshot not loaded");
            Console.WriteLine("PASS manual save, note/rating/bank/Phrase edits, autosave choice, concurrent save rejection, interrupted and damaged snapshot fallback");

            string replacement = Path.Combine(changes, "repair.wav");
            new Pcm(Enumerable.Range(0, 2400).Select(i => (short)(1500 * Math.Sin(i / 3.0))).ToArray(), 48000, 1).WriteWave(replacement);
            CustomProjectAudio.Repair(fallback, "1C", replacement);
            fallback.Save(false);
            var repaired = CustomProject.Open(changes, false);
            Check(repaired.Settings.Diagnostics.All(d => File.Exists(repaired.Asset(d.Replacement))), "Missing repaired source association");
            foreach (var b in repaired.Document.Sequence.Blocks.Where(b => b.Editable))
            {
                var d = repaired.Settings.Diagnostics.Single(x => x.Level == b.Level);
                Check(b.Events.Any(e => e.Tick == d.Tick && b.IsNote(e) && b.Auto(e) && b.Sound(e) != 0 &&
                    repaired.Document.SoundBanks[0].Find(b.Sound(e)) != null), "Replacement tone missing from a chart");
            }
            Console.WriteLine("PASS repair of all four WAV1C references and reopening with replacement VA3");

            string parent = Path.GetDirectoryName(Path.GetDirectoryName(output));
            Reject<IOException>(() => CustomHookExport.Export(zip, parent), "Allowed overwrite of a published Hook package");
            VerifyHook(output, zip);
        }

        static void VerifyHook(string output, CustomProject zip)
        {
            var seq = Ifs.Members(Path.Combine(output, "m20000_seq.ifs")).ToDictionary(a => a.Name, a => a.Read());
            Check(seq.Keys.OrderBy(s => s).SequenceEqual(new[] { "d20000.sq3", "event20000.ev2", "spu20000d.va3" }), "SEQ IFS member mismatch");
            var sequence = Sequence.Read(seq["d20000.sq3"]);
            var charts = sequence.Blocks.Where(b => b.Editable).ToArray();
            Check(sequence.MusicId == 20000 && charts.All(b => b.Part == 0) && charts.Select(b => b.Level).SequenceEqual(new[] { 1, 2, 3, 4 }) &&
                !Directory.GetFiles(output, "*.sq3").Any() && !Directory.GetFiles(output, "*.sq2").Any(), "Packed SQ3 ID, instrument, slots or custom layout mismatch");
            var ev = BinaryXml.Decode(seq["event20000.ev2"]);
            Check((int?)ev.Element("music").Element("musicid") == 20000, "EV2 ID mismatch");
            var bank = new SoundBank(seq["spu20000d.va3"], true, "verified");
            Check(bank.Decoder.Samples.Any(s => s.Valid), "Empty VA3");
            foreach (var b in charts)
                Check(b.Events.Where(b.IsNote).All(e => b.Sound(e) == 0 || bank.Find(b.Sound(e)) != null), "Unresolved final SQ3 tone ID");

            var audio = Ifs.Members(Path.Combine(output, "m20000_bgm.ifs")).ToDictionary(a => a.Name, a => a.Read());
            string[] names = { "bgm20000___k.bin", "bgm20000__bk.bin", "bgm20000_gbk.bin", "bgm20000d__k.bin", "bgm20000d_bk.bin", "i20000dm.bin" };
            Check(audio.Keys.OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(names), "BGM IFS members mismatch");
            foreach (var file in audio)
            {
                var pcm = Adpcm.ReadBgm(file.Value);
                Check(pcm.Frames > pcm.Rate && pcm.Samples.Any(x => x != 0), "Silent or invalid BGM BIN " + file.Key);
            }

            var mdb = XElement.Load(Path.Combine(output, "mdb.xml"));
            var diffs = mdb.Element("xg_diff_list");
            Check(mdb.Name == "mdb_data" && (uint)mdb.Element("music_id") == 20000 && (uint)mdb.Element("seq_id") == 20000 &&
                (string)mdb.Element("music_id").Attribute("__type") == "s32" && (string)diffs.Attribute("__count") == "15" &&
                diffs.Value == "0 0 0 0 0 0 380 560 720 910 0 0 0 0 0" && (string)mdb.Element("contain_stat") == "0 2" &&
                (int)mdb.Element("seq_flag") == 0 && (int)mdb.Element("xg_seq_flag") == 8 &&
                (int)mdb.Element("xg_movie_disp_type") == 4 && (int?)mdb.Element("xg_movie_disp_id") == zip.Settings.ThemeMovieId &&
                zip.Settings.ThemeMovieId.HasValue && CustomProjectVideo.Themes.Contains(zip.Settings.ThemeMovieId.Value) &&
                (string)mdb.Element("first_ver") == "30 29" &&
                (string)mdb.Element("title_name") == zip.Settings.Title && (string)mdb.Element("artist_name") == "TAG", "MDB does not match charts");
            var notes = XElement.Load(Path.Combine(output, "notes_info.xml"));
            var expected = new[] { 396, 639, 909, 1213 };
            Check(notes.Name == "seq_info" && (uint)notes.Element("music_id") == 20000 &&
                notes.Element("gf").Descendants("notes_nr").All(e => (int)e == 0), "NotesInfo row or absent instruments mismatch");
            foreach (var b in charts)
            {
                int count = b.Events.Count(e => b.IsNote(e) && !b.Auto(e));
                Check(count == expected[b.Level - 1] && (int)notes.Element("dm").Element("diff_level" + b.Level).Element("notes_nr") == count,
                    "Final DM note count mismatch " + b.Level);
            }
            var phrase = XElement.Load(Path.Combine(output, "phrase_address_list.xml"));
            Check(phrase.Name == "scene_m_data" && (uint)phrase.Element("music_id") == 20000 && (int)phrase.Element("num") == 1 &&
                (int)phrase.Element("address1") == 0, "Placeholder Phrase mismatch");
            Check(CustomProject.ShaFile(Path.Combine(output, "cover.png")) == CustomProject.ShaFile(zip.Asset(zip.Settings.Cover)) &&
                !File.Exists(Path.Combine(output, "mv20000.wmv")), "Cover or video state mismatch");
            var receipt = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(Path.Combine(output, "export-report.json"))));
            Check((string)receipt["video_status"] == "game_theme" && (string)receipt["theme_movie"] == CustomProjectVideo.ThemeFile(zip.Settings) &&
                (string)receipt["phrase_status"] == "needs_confirmation" &&
                (bool)receipt["accepted_missing"], "Receipt states mismatch");
            foreach (var entry in (object[])receipt["files"])
            {
                var row = CustomPackage.Object(entry);
                Check(CustomProject.ShaFile(Path.Combine(output, (string)row["file"])) == (string)row["sha256"], "Receipt SHA mismatch");
            }
            Console.WriteLine("PASS exported 20000: SQ3/VA3/EV2, 5 BGM + DM preview, typed MDB, Phrase, cover, notes (396/639/909/1213), SHA-256 and no accidental overwrite");
        }
    }
}
