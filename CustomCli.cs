using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using GfdmAudio;
using GitadoraAudio;

namespace GfdmChartEditor
{
    static class CustomCli
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try { Execute(args, Console.Out); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }

        internal static void Execute(string[] args, TextWriter output)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "help")
            {
                output.WriteLine("Gitadora Customs Studio / M32-007\n" +
                    "project-songs INPUT.zip|DIRECTORY\n" +
                    "project-import INPUT PROJECT [--song INDEX] [--source-id ID] [--target-id ID]\n" +
                    "project-append PROJECT INPUT [--song INDEX] [--replace] [--recover]\n" +
                    "project-export PROJECT OUTPUT_ROOT [--mode edit|custom] [--recover] [--accept-missing]\n" +
                    "project-repair PROJECT WAV_ID AUDIO\n" +
                    "project-video PROJECT VIDEO.wmv FFPROBE.exe\n" +
                    "package OUT.zip ID [--title TITLE] [--artist NAME] [--cover IMAGE] [--preview WAV] [--preview-start SECONDS]\n" +
                    "        [--backing AUDIO] [--bonus EV2] [--audio-dir DIR] [--rating PART:LEVEL=RATING] [--unique-id ID] INPUT[::PART:LEVEL] ...\n" +
                    "stage add|update|remove PACKAGE.zip GAME_ROOT NEW_OUTPUT_DIR\n" +
                    "stage rollback STAGING_DIR NEW_OUTPUT_DIR\n" +
                    "convert INPUT OUTPUT [--part drum|guitar|bass] [--level NOV|BSC|ADV|EXT|MAS] [--lossy]\n" +
                    "        [--input-format dsq0|dsq05|dsq1|dsq15|dsq2|gsq1|gsq15|gsq2|gsq3] [--legacy-bpm BPM]\n" +
                    "render INPUT OUTPUT.wav [--part PART] [--level LEVEL]\n" +
                    "clean-dtx INPUT.dtx OUTPUT.dtx\n" +
                    "pack-ifs INPUT_DIR OUTPUT.ifs   |   unpack INPUT.ifs|INPUT.fcn OUTPUT_DIR\n" +
                    "tex-encode IMAGE OUTPUT.tex   |   tex-decode INPUT.tex OUTPUT.png\n" +
                    "pack-texbin INPUT_DIR OUTPUT.bin [--no-rect]   |   unpack-texbin INPUT.bin OUT_DIR\n" +
                    "pack-va3 drum|guitar OUT.va3 ID=SAMPLE.wav ...   |   unpack-va3 INPUT.va3 OUTPUT_DIR\n" +
                    "unpack-vas INPUT.vas|INPUT.va2 OUTPUT_DIR [--guitar] [--fre DEFAULTS.fre]\n" +
                    "bmp-encode INPUT.wav OUTPUT.bin [loop-start loop-end]   |   bmp-decode INPUT.bin OUTPUT.wav\n" +
                    "mix drum|guitar|bass|gst|gst-phase BGM_DIRECTORY_OR_IFS OUTPUT.wav\n" +
                    "xml-encode INPUT.xml OUTPUT.bin   |   xml-decode INPUT.bin OUTPUT.xml\n" +
                    "ev2 MUSIC_ID OUTPUT.ev2 [INPUT.ev2|INPUT.xml]   |   mdb INPUT.xml [MUSIC_ID]\n" +
                    "at3-decode DECODER_EXE INPUT.at3 OUTPUT.wav");
                return;
            }
            switch (args[0])
            {
                case "project-songs":
                case "project-import":
                case "project-append":
                case "project-export":
                case "project-repair":
                case "project-video":
                    CustomProjectCli.Run(args, output);
                    break;
                case "package":
                    if (args.Length < 4) throw new ArgumentException("package 需要 ZIP 路径、曲号和源谱面。");
                    var options = new PackageOptions { MusicId = UInt32.Parse(args[2], Invariant) };
                    string audio = null;
                    int padStart = 0, padEnd = 0;
                    var sources = new List<string>();
                    for (int i = 3; i < args.Length; i++)
                    {
                        string key = args[i];
                        if (!key.StartsWith("--", StringComparison.Ordinal)) { sources.Add(key); continue; }
                        if (++i == args.Length) throw new ArgumentException(key + " 缺少值。");
                        string value = args[i];
                        switch (key)
                        {
                            case "--title": options.Title = value; break;
                            case "--artist": options.Artist = value; break;
                            case "--cover": options.Cover = value; break;
                            case "--preview": options.Preview = value; break;
                            case "--preview-start": options.PreviewStart = Double.Parse(value, Invariant); break;
                            case "--backing": options.Backing = value; break;
                            case "--bonus": options.Bonus = value; break;
                            case "--unique-id": options.UniqueId = value; break;
                            case "--rating": SetRating(options, value); break;
                            case "--audio-dir": audio = value; break;
                            case "--pad-start": padStart = Int32.Parse(value, Invariant); break;
                            case "--pad-end": padEnd = Int32.Parse(value, Invariant); break;
                            default: throw new ArgumentException("未知参数 " + key);
                        }
                    }
                    var docs = sources.SelectMany(s => PackageSource(s, options, audio, padStart, padEnd)).ToArray();
                    if (options.Title == null && docs.Length > 0)
                        options.Title = docs[0].DtxSource == null ? Path.GetFileNameWithoutExtension(docs[0].Name) : docs[0].DtxSource.Title;
                    Prefill(options, docs);
                    CustomPackage.Build(docs, options, args[1]);
                    output.WriteLine(Path.GetFullPath(args[1]));
                    foreach (var warning in options.Warnings.Distinct()) output.WriteLine(warning);
                    break;
                case "stage":
                    if (args.Length == 4 && args[1] == "rollback") output.WriteLine(CustomStage.Rollback(args[2], args[3]));
                    else
                    {
                        Require(args, 5);
                        output.WriteLine(CustomStage.Preview(args[2], args[3], args[4], args[1]));
                    }
                    break;
                case "convert":
                case "render":
                    if (args.Length < 3) throw new ArgumentException("请输入源文件及输出文件。");
                    ChartCommand(args);
                    break;
                case "clean-dtx":
                    Require(args, 3);
                    DtxImport.Read(Path.GetFullPath(args[1])).Clean(args[2]);
                    break;
                case "pack-ifs":
                    Require(args, 3);
                    string folder = Path.GetFullPath(args[1]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    string ifsOutput = Path.GetFullPath(args[2]);
                    if (ifsOutput.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) throw new IOException("IFS 输出必须位于源目录外。");
                    Editor.WriteFileAtomically(ifsOutput, CustomArchives.CreateIfs(Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                        .ToDictionary(f => f.Substring(folder.Length), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase)));
                    break;
                case "unpack":
                    Require(args, 3);
                    CustomArchives.Extract(args[1], args[2]);
                    break;
                case "tex-encode":
                    Require(args, 3);
                    Editor.WriteFileAtomically(args[2], CustomTextures.Encode(CustomTextures.Image(File.ReadAllBytes(args[1])), false, true));
                    break;
                case "tex-decode":
                    Require(args, 3);
                    Editor.WriteFileAtomically(args[2], CustomTextures.Png(CustomTextures.Decode(File.ReadAllBytes(args[1]))));
                    break;
                case "pack-texbin":
                    if (args.Length != 3 && (args.Length != 4 || args[3] != "--no-rect")) throw new ArgumentException("TEXBIN 打包需要输入目录和输出文件。");
                    CustomTextures.TexBin.Pack(args[1], args[2], args.Length == 3);
                    break;
                case "unpack-texbin":
                    Require(args, 3);
                    CustomTextures.TexBin.Read(File.ReadAllBytes(args[1])).Unpack(args[2]);
                    break;
                case "pack-va3":
                    if (args.Length < 4 || (args[1] != "drum" && args[1] != "guitar"))
                        throw new ArgumentException("pack-va3 需要 drum 或 guitar、目标文件及 ID=文件。");
                    var samples = args.Skip(3).Select(a =>
                    {
                        int split = a.IndexOf('=');
                        uint id;
                        if (split <= 0 || !SoundBank.TryId(a.Substring(0, split), out id) || id > 65535)
                            throw new ArgumentException("无效的音色 ID " + a);
                        string path = a.Substring(split + 1);
                        return new DtxAudio.Sample { Id = (int)id, Name = Path.GetFileNameWithoutExtension(path), Pan = 64, Pcm = CustomAudio.Read(path) };
                    }).ToArray();
                    if (samples.Select(s => s.Id).Distinct().Count() != samples.Length) throw new ArgumentException("音色 ID 重复。");
                    Editor.WriteFileAtomically(args[2], DtxAudio.CreateBank(samples, args[1] == "guitar"));
                    break;
                case "unpack-va3":
                    Require(args, 3);
                    var bank = new SoundBank(File.ReadAllBytes(args[1]), true, args[1]);
                    Directory.CreateDirectory(args[2]);
                    var rows = new List<object>();
                    foreach (var sample in bank.Decoder.Samples.Where(s => s.Valid))
                    {
                        string name = sample.Id.ToString("X4", Invariant) + "-" + rows.Count + ".wav";
                        bank.Decoder.Decode(sample).WriteWave(Path.Combine(args[2], name));
                        rows.Add(new { id = sample.Id, name = sample.Name, file = name, pan = bank.RawPan(sample), volume = bank.RawVolume(sample) });
                    }
                    Editor.WriteFileAtomically(Path.Combine(args[2], "samples.json"), CustomPackage.JsonBytes(rows));
                    break;
                case "unpack-vas":
                    if (args.Length < 3) throw new ArgumentException("unpack-vas 需要文件和输出目录。");
                    string fre = null;
                    bool strings = false;
                    for (int i = 3; i < args.Length; i++)
                    {
                        if (args[i] == "--guitar") strings = true;
                        else if (args[i] == "--fre" && i + 1 < args.Length) fre = args[++i];
                        else throw new ArgumentException("无效的 VAS 参数 " + args[i]);
                    }
                    CustomVas.Extract(args[1], args[2], fre, strings, args[1].EndsWith(".va2", StringComparison.OrdinalIgnoreCase));
                    break;
                case "bmp-encode":
                    if (args.Length != 3 && args.Length != 5) throw new ArgumentException("bmp-encode 需要输入、输出和可选的一对循环帧。");
                    Editor.WriteFileAtomically(args[2], CustomAudio.EncodeBmp(CustomAudio.Read(args[1]),
                        args.Length == 5 ? UInt32.Parse(args[3], Invariant) : 0, args.Length == 5 ? UInt32.Parse(args[4], Invariant) : 0));
                    break;
                case "bmp-decode":
                    Require(args, 3);
                    CustomAudio.Read(args[1]).WriteWave(args[2]);
                    break;
                case "mix":
                    Require(args, 4);
                    CustomAudio.VariantMix(args[2], args[1]).WriteWave(args[3]);
                    break;
                case "xml-encode":
                    Require(args, 3);
                    Editor.WriteFileAtomically(args[2], BinaryXml.Encode(CustomPackage.ReadXml(args[1])));
                    break;
                case "xml-decode":
                    Require(args, 3);
                    BinaryXml.Decode(File.ReadAllBytes(args[1])).Save(args[2]);
                    break;
                case "ev2":
                    if (args.Length < 3 || args.Length > 4) throw new ArgumentException("ev2 需要曲号、输出和可选的事件 XML。");
                    Editor.WriteFileAtomically(args[2], BinaryXml.Encode(CustomPackage.BuildBonus(UInt32.Parse(args[1], Invariant), args.Length == 4 ? args[3] : null)));
                    break;
                case "mdb":
                    if (args.Length < 2 || args.Length > 3) throw new ArgumentException("mdb 需要 XML 及可选曲号。");
                    var mdb = CustomPackage.ReadXml(args[1]);
                    foreach (var entry in mdb.Descendants("mdb_data").Where(e => args.Length == 2 ||
                        (uint?)e.Element("music_id") == UInt32.Parse(args[2], Invariant)))
                        output.WriteLine("{0}\t{1}\t{2}", (string)entry.Element("music_id"), (string)entry.Element("title_name"), (string)entry.Element("artist_name"));
                    break;
                case "at3-decode":
                    Require(args, 4);
                    if (!File.Exists(args[1])) throw new FileNotFoundException("请选择本机 vgmstream-cli 可执行文件。", args[1]);
                    var info = new ProcessStartInfo(Path.GetFullPath(args[1]), "-o " + Quote(args[3]) + " " + Quote(args[2])) { UseShellExecute = false };
                    using (var process = Process.Start(info))
                    {
                        process.WaitForExit();
                        if (process.ExitCode != 0 || !File.Exists(args[3])) throw new IOException("AT3 解码失败。");
                    }
                    break;
                default: throw new ArgumentException("未知命令 " + args[0] + "。可运行 help。");
            }
        }

        internal static void Prefill(PackageOptions options, Document[] documents)
        {
            var source = documents.Select(d => d.DtxSource).FirstOrDefault(d => d != null);
            if (source != null)
            {
                options.Artist = options.Artist ?? source.Artist;
                options.Cover = options.Cover ?? (File.Exists(source.Cover) ? source.Cover : null);
                options.Preview = options.Preview ?? (File.Exists(source.Preview) ? source.Preview : null);
            }
            foreach (var d in documents.Where(d => d.DtxSource != null))
            {
                var inputs = d.DtxInputs ?? new[] { d.DtxSource };
                options.Warnings.AddRange(inputs.SelectMany(input => input.AudioFailures.Select(f => input.Title + " · " + f)).Distinct());
                foreach (var chart in d.Sequence.Blocks.Where(c => c.Editable && c.Level < 5))
                {
                    var input = d.DtxInputs == null ? d.DtxSource : inputs.FirstOrDefault(s => s.SuggestedDifficulty == chart.Level && s.Parts.Contains(chart.Part));
                    if (input == null) continue;
                    int rating = input.Rating[chart.Part];
                    if (rating == 0) continue;
                    string part = CustomPackage.Parts[chart.Part];
                    Dictionary<string, int> ratings;
                    if (!options.Difficulty.TryGetValue(part, out ratings)) options.Difficulty.Add(part, ratings = new Dictionary<string, int>());
                    string level = CustomPackage.Levels[chart.Level];
                    if (!ratings.ContainsKey(level)) ratings.Add(level, rating);
                }
            }
        }

        internal static void SetRating(PackageOptions options, string input)
        {
            string[] fields = input.Trim().Split(':', '=');
            int score;
            if (fields.Length != 3 || !Int32.TryParse(fields[2], out score) || score < 1 || score > 999)
                throw new ArgumentException("等级格式为 drum:EXT=520，数值范围 1–999。");
            string part = CustomPackage.Parts[Part(fields[0])];
            string level = CustomPackage.Levels[Level(fields[1])];
            Dictionary<string, int> ratings;
            if (!options.Difficulty.TryGetValue(part, out ratings)) options.Difficulty.Add(part, ratings = new Dictionary<string, int>());
            ratings[level] = score;
        }

        static IEnumerable<Document> PackageSource(string specification, PackageOptions options, string audio, int padStart, int padEnd)
        {
            var mapping = specification.Split(new[] { "::" }, StringSplitOptions.None);
            string file = Path.GetFullPath(mapping[0]);
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".def")
            {
                if (mapping.Length != 1) throw new ArgumentException("SET.DEF 直接按 L1–L5 导入。");
                var charts = DtxZip.ParseSet(DtxImport.DecodeText(File.ReadAllBytes(file))).ToArray();
                if (charts.Select(chart => chart.Song).Distinct().Count() > 1)
                    throw new InvalidDataException("SET 包含多首歌曲。请使用 project-songs 和 project-import 选择歌曲。");
                foreach (var chart in charts)
                {
                    string referenced = CustomArchives.SafePath(Path.GetDirectoryName(file), chart.Reference);
                    foreach (var d in PackageSource(referenced + "::" + CustomPackage.Levels[chart.Difficulty], options, audio, padStart, padEnd)) yield return d;
                }
                yield break;
            }
            if (mapping.Length > 2) throw new ArgumentException("映射格式为文件::乐器:难度。");
            string[] slots = mapping.Length == 1 ? new string[0] : mapping[1].Split(':');
            if (slots.Length > 2) throw new ArgumentException("映射格式为文件::乐器:难度。");
            int part = slots.Length == 2 ? Part(slots[0]) : -1;
            int? level = slots.Length == 0 ? (int?)null : Level(slots[slots.Length - 1]);
            var dtx = ext == ".dtx" ? DtxImport.Read(file, padStart, padEnd) : null;
            var docs = dtx == null ? Editor.ReadPath(file) : dtx.Convert(options.MusicId, level ?? dtx.SuggestedDifficulty, audio);
            foreach (var d in docs)
            {
                if (part < 0 && (dtx != null || !level.HasValue)) { yield return d; continue; }
                var charts = d.Sequence.Blocks.Where(b => b.Editable && (part < 0 || b.Part == part) && (dtx != null || !level.HasValue || b.Level == level)).ToArray();
                if (charts.Length == 0) continue;
                d.Sequence = Sequence.Combine(d.Sequence.MusicId, d.Sequence.Blocks.Single(b => b.Kind == 1), charts);
                yield return d;
            }
        }

        static void ChartCommand(string[] args)
        {
            string path = Path.GetFullPath(args[1]), output = args[2];
            string ext = Path.GetExtension(output).ToLowerInvariant();
            int part = -1, level = -1;
            bool lossy = false;
            string legacy = null;
            double fallback = 120;
            uint? musicId = null;
            int padStart = 0, padEnd = 0;
            for (int i = 3; i < args.Length; i++)
            {
                if (args[i] == "--lossy") { lossy = true; continue; }
                if (args[i] == "--part" && i + 1 < args.Length) part = Part(args[++i]);
                else if (args[i] == "--level" && i + 1 < args.Length) level = Level(args[++i]);
                else if (args[i] == "--input-format" && i + 1 < args.Length) legacy = args[++i];
                else if (args[i] == "--legacy-bpm" && i + 1 < args.Length) fallback = Double.Parse(args[++i], Invariant);
                else if (args[i] == "--music-id" && i + 1 < args.Length) musicId = UInt32.Parse(args[++i], Invariant);
                else if (args[i] == "--pad-start" && i + 1 < args.Length) padStart = Int32.Parse(args[++i], Invariant);
                else if (args[i] == "--pad-end" && i + 1 < args.Length) padEnd = Int32.Parse(args[++i], Invariant);
                else throw new ArgumentException("无效转换选项 " + args[i]);
            }
            bool dtx = Path.GetExtension(path).Equals(".dtx", StringComparison.OrdinalIgnoreCase);
            if (!dtx && legacy == null) legacy = CustomLegacy.Detect(path);
            var docs = legacy != null ? new[] { CustomLegacy.Read(path, legacy, part, level < 0 ? 3 : level, musicId ?? 0, fallback) } :
                dtx ? DtxImport.Read(path, padStart, padEnd).Convert(musicId ?? 0, level < 0 ? 3 : level) : Editor.ReadPath(path);
            var matches = docs.SelectMany(d => d.Sequence.Blocks.Where(b => b.Editable && (part < 0 || b.Part == part) && (level < 0 || b.Level == level))
                .Select(b => new { Document = d, Chart = b })).ToArray();
            if (matches.Length == 0) throw new InvalidDataException("找不到符合筛选的谱面。");
            if (args[0] == "render" || ext == ".dtx")
            {
                if (matches.Length != 1) throw new InvalidDataException("请用 --part 或 --level 选中单个谱面。");
                var item = matches[0];
                if (ext == ".dtx") CustomCharts.WriteDtx(item.Document, item.Chart, output);
                else Render(item.Document, item.Chart).WriteWave(output);
                return;
            }
            var selected = matches.Select(x => x.Document).Distinct().ToArray();
            if (selected.Length != 1) throw new InvalidDataException("源文件含多个谱面文件，请用 --part 选择。");
            var source = selected[0].Sequence;
            if (musicId.HasValue) source = source.WithMusicId(musicId.Value);
            if (part >= 0 || level >= 0) source = Sequence.Combine(source.MusicId, source.Blocks.Single(b => b.Kind == 1), matches.Select(m => m.Chart).ToArray());
            byte[] bytes;
            if (ext == ".json") bytes = CustomCharts.Json(source);
            else if (ext == ".sq2" || ext == ".sq3")
            {
                bytes = CustomCharts.ConvertSequence(source, ext == ".sq3", lossy).Encode();
                WriteCompanions(Path.GetDirectoryName(Path.GetFullPath(output)), source, selected[0]);
            }
            else throw new ArgumentException("目标格式必须为 JSON、SQ2、SQ3 或 DTX。");
            Editor.WriteFileAtomically(output, bytes);
        }

        internal static void WriteCompanions(string folder, Sequence sequence, Document document)
        {
            if (!document.ImportedDtx) return;
            string id = sequence.MusicId.ToString("0000", Invariant);
            for (int family = 0; family < 2; family++)
            {
                var bank = document.SoundBanks[family];
                if (bank != null) WriteSidecar(Path.Combine(folder, "spu" + id + (family == 0 ? "d" : "g") + ".va3"), bank.Bytes);
            }
            if (document.ImportedBacking != null) WriteSidecar(Path.Combine(folder, "bgm" + id + "___k.bin"), CustomAudio.EncodeBmp(document.ImportedBacking));
        }

        static void WriteSidecar(string path, byte[] bytes)
        {
            if (!File.Exists(path)) Editor.WriteFileAtomically(path, bytes);
            else if (!File.ReadAllBytes(path).SequenceEqual(bytes)) throw new IOException("已有不同内容的音频文件 " + path);
        }

        internal static Pcm Render(Document document, SequenceBlock chart)
        {
            var backing = document.ReadBacking(chart);
            var bank = document.SoundBanks[chart.Strings ? 1 : 0];
            var getBank = document.Bank == null ? null : document.Bank(chart);
            return ChartPreview.RenderWithBacking(chart, chart.Events, backing, bank != null ? bank.Bytes : getBank == null ? null : getBank(),
                document.DrumDefaults == null ? null : document.DrumDefaults(), CancellationToken.None);
        }

        static int Part(string part)
        {
            int result = Array.IndexOf(CustomPackage.Parts, part.ToLowerInvariant());
            if (result < 0) throw new ArgumentException("乐器必须为 drum、guitar 或 bass。");
            return result;
        }

        static int Level(string level)
        {
            int value;
            if (Int32.TryParse(level, out value) && value >= 1 && value <= 5) return value - 1;
            int result = Array.IndexOf(SequenceBlock.DifficultyNames, level.ToUpperInvariant());
            if (result < 0) result = Array.IndexOf(CustomPackage.Levels, level.ToLowerInvariant());
            if (result < 0) throw new ArgumentException("无效难度 " + level);
            return result;
        }

        static string Quote(string path)
        {
            path = Path.GetFullPath(path);
            if (path.Contains("\"")) throw new ArgumentException("无效路径 " + path);
            return "\"" + path + "\"";
        }

        static void Require(string[] args, int count)
        {
            if (args.Length != count) throw new ArgumentException("参数数量不符，可运行 help 查看 " + args[0] + "。");
        }
    }
}
