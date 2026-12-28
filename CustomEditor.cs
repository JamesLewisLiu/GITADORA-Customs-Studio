using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        void OpenCustomTools()
        {
            var dialog = CustomDialog("曲包与工具", 370);
            var panel = (StackPanel)dialog.Content;
            Action<string, Action> item = (caption, action) =>
            {
                var button = new Button { Content = caption, Margin = new Thickness(0, 0, 0, 7), Padding = new Thickness(9) };
                button.Click += (s, e) => { dialog.Close(); Try(action); };
                panel.Children.Add(button);
            };
            item("生成当前歌曲的 M32-007 曲包", BuildCurrentPackage);
            item("从多份 DTX / SET.DEF 生成曲包", BuildBatchPackage);
            item("M32-007 安装、更新与移除预演", StagePackage);
            item("当前谱面另存为 JSON、SQ2、SQ3 或 DTX", ConvertCurrentChart);
            item("渲染当前难度为 WAV", RenderCurrentChart);
            item("文件转换与归档", FileTools);
            CustomLocalization.ShowWindow(dialog);
        }

        Window CustomDialog(string title, double width)
        {
            return new Window { Owner = window, Title = title, ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel { Width = width, Margin = new Thickness(18) } };
        }

        TextBox FileField(Panel panel, string label, string filter, string initial)
        {
            var textbox = new TextBox { Text = initial ?? "" };
            var row = new DockPanel();
            var button = new Button { Content = "浏览…", Margin = new Thickness(6, 0, 0, 0) };
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            row.Children.Add(textbox);
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 3) });
            panel.Children.Add(row);
            button.Click += (s, e) =>
            {
                var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
                if (CustomLocalization.ShowFileDialog(dialog, Window.GetWindow(textbox)) == true) textbox.Text = dialog.FileName;
            };
            return textbox;
        }

        void BuildCurrentPackage()
        {
            if (doc == null) throw new InvalidDataException("请先打开或新建歌曲。");
            var files = ((Document[])Box("documents").ItemsSource).Where(d => d.Sequence.MusicId == doc.Sequence.MusicId).ToArray();
            var settings = new PackageOptions { MusicId = doc.Sequence.MusicId, Title = doc.DtxSource != null ? doc.DtxSource.Title : Path.GetFileNameWithoutExtension(doc.Name),
                Backing = externalBacking };
            CustomCli.Prefill(settings, files);
            string output = PackageDialog(settings);
            if (output == null) return;
            RunCustomWork("正在生成曲包…", () =>
            {
                CustomPackage.Build(files, settings, output);
                return PackageStatus(output, settings.Warnings);
            });
        }

        void BuildBatchPackage()
        {
            var input = new OpenFileDialog { Filter = "DTX / SET.DEF|*.dtx;*.def", Multiselect = true, CheckFileExists = true };
            if (CustomLocalization.ShowFileDialog(input, window) != true) return;
            var dialog = CustomDialog("批量 DTX 难度分配", 460);
            var panel = (StackPanel)dialog.Content;
            var files = new Dictionary<string, ComboBox>();
            foreach (string path in input.FileNames.Where(p => p.EndsWith(".dtx", StringComparison.OrdinalIgnoreCase)))
            {
                var source = DtxImport.Read(path);
                var list = new ComboBox { ItemsSource = SequenceBlock.DifficultyNames, SelectedIndex = source.SuggestedDifficulty };
                AddField(panel, Path.GetFileName(path) + " · " + String.Join(" / ", source.Parts.Select(p => InstrumentNames[p])), list);
                files.Add(path, list);
            }
            if (files.Count != 0)
            {
                var apply = new Button { Content = "继续", IsDefault = true, Margin = new Thickness(0, 12, 0, 0) };
                apply.Click += (s, e) => dialog.DialogResult = true;
                panel.Children.Add(apply);
                if (CustomLocalization.ShowWindow(dialog) != true) return;
            }
            var first = input.FileNames.FirstOrDefault(p => p.EndsWith(".dtx", StringComparison.OrdinalIgnoreCase));
            var hint = first == null ? null : DtxImport.Read(first);
            uint id = doc == null ? 0 : doc.Sequence.MusicId;
            var options = new PackageOptions { MusicId = id, Title = hint == null ? "" : hint.Title, Artist = hint == null ? "" : hint.Artist };
            string output = PackageDialog(options);
            if (output == null) return;
            var args = new List<string> { "package", output, options.MusicId.ToString(CultureInfo.InvariantCulture), "--title", options.Title,
                "--artist", options.Artist, "--preview-start", options.PreviewStart.ToString(CultureInfo.InvariantCulture) };
            foreach (var pair in new[] { Tuple.Create("--cover", options.Cover), Tuple.Create("--preview", options.Preview),
                Tuple.Create("--backing", options.Backing), Tuple.Create("--bonus", options.Bonus), Tuple.Create("--unique-id", options.UniqueId) }.Where(p => p.Item2 != null))
                args.AddRange(new[] { pair.Item1, pair.Item2 });
            foreach (var part in options.Difficulty)
                foreach (var rating in part.Value)
                    args.AddRange(new[] { "--rating", part.Key + ":" + rating.Key + "=" + rating.Value });
            foreach (string path in input.FileNames) args.Add(files.ContainsKey(path) ? path + "::" + SequenceBlock.DifficultyNames[files[path].SelectedIndex] : path);
            RunCustomWork("正在导入 DTX 并生成曲包…", () =>
            {
                using (var writer = new StringWriter())
                {
                    CustomCli.Execute(args.ToArray(), writer);
                    return PackageStatus(output, writer.ToString().Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries).Skip(1));
                }
            });
        }

        string PackageDialog(PackageOptions settings)
        {
            var dialog = CustomDialog("生成 M32-007 曲包", 440);
            var panel = (StackPanel)dialog.Content;
            var music = new TextBox { Text = settings.MusicId == 0 ? "" : settings.MusicId.ToString("0000") };
            var title = new TextBox { Text = settings.Title ?? "" };
            var artist = new TextBox { Text = settings.Artist ?? "" };
            AddField(panel, "曲号（1–9999）", music);
            AddField(panel, "曲名", title);
            AddField(panel, "作者", artist);
            var cover = FileField(panel, "封面", "图片|*.png;*.jpg;*.jpeg;*.bmp", settings.Cover);
            var backing = FileField(panel, "底轨", "音频|*.wav;*.ogg;*.mp3;*.bin;*.xa", settings.Backing);
            var preview = FileField(panel, "试听音源", "音频|*.wav;*.ogg;*.mp3;*.bin", settings.Preview);
            var start = new TextBox { Text = "0" };
            AddField(panel, "自动生成试听的起点（秒）", start);
            var bonus = FileField(panel, "奖励音符", "事件 / XML|*.ev2;*.xml", settings.Bonus);
            var unique = new TextBox { Text = settings.UniqueId ?? "" };
            AddField(panel, "曲包 ID（更新曲名时可填原曲包 ID）", unique);
            var ratings = new TextBox { Text = String.Join(" ", settings.Difficulty.SelectMany(p => p.Value.Select(r => p.Key + ":" + r.Key + "=" + r.Value))),
                ToolTip = "用空格分隔，例如 drum:EXT=520 guitar:ADV=460" };
            AddField(panel, "等级（例如 drum:EXT=520）", ratings);
            var error = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(error);
            var button = new Button { Content = "继续", IsDefault = true, Margin = new Thickness(0, 10, 0, 0) };
            panel.Children.Add(button);
            button.Click += (s, e) =>
            {
                double seconds;
                uint id;
                if (!UInt32.TryParse(music.Text, out id) || id == 0 || id > 9999 || String.IsNullOrWhiteSpace(title.Text) ||
                    !Double.TryParse(start.Text, out seconds) || Double.IsNaN(seconds) || Double.IsInfinity(seconds) || seconds < 0)
                { error.Text = "请输入曲号、曲名和有效的试听起点。"; return; }
                if (new[] { cover, preview, backing, bonus }.Any(field => !String.IsNullOrWhiteSpace(field.Text) && !File.Exists(field.Text.Trim())))
                { error.Text = "有素材路径无法读取。"; return; }
                var parsed = new PackageOptions();
                try { foreach (var rating in ratings.Text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)) CustomCli.SetRating(parsed, rating); }
                catch (ArgumentException problem) { error.Text = problem.Message; return; }
                settings.MusicId = id;
                settings.Title = title.Text.Trim();
                settings.Artist = artist.Text.Trim();
                settings.Cover = OptionalPath(cover);
                settings.Backing = OptionalPath(backing);
                settings.Preview = OptionalPath(preview);
                settings.Bonus = OptionalPath(bonus);
                settings.UniqueId = OptionalPath(unique);
                settings.Difficulty = parsed.Difficulty;
                settings.PreviewStart = seconds;
                dialog.DialogResult = true;
            };
            if (CustomLocalization.ShowWindow(dialog) != true) return null;
            var file = new SaveFileDialog { Filter = "曲包 ZIP|*.zip", FileName = "m" + settings.MusicId.ToString("0000") + ".zip" };
            return CustomLocalization.ShowFileDialog(file, window) == true ? file.FileName : null;
        }

        static string OptionalPath(TextBox input) { return String.IsNullOrWhiteSpace(input.Text) ? null : input.Text.Trim(); }

        Tuple<string, string> PackageStatus(string output, IEnumerable<string> warnings)
        {
            string[] list = warnings.Distinct().Take(24).ToArray();
            return Tuple.Create("已生成 " + Path.GetFileName(output) + (list.Length == 0 ? "" : " · 有素材或难度提示"), output + Environment.NewLine + String.Join(Environment.NewLine, list));
        }

        async void RunCustomWork(string message, Func<Tuple<string, string>> work)
        {
            if (playing) TogglePlay();
            Status(message);
            window.IsEnabled = false;
            try
            {
                var result = await Task.Run(work);
                Status(result.Item1);
                Element<TextBlock>("status").ToolTip = result.Item2;
            }
            catch (Exception e)
            {
                Status(e.Message);
                CustomLocalization.Message(window, e.Message, "曲包与工具", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { window.IsEnabled = true; }
        }

        void StagePackage()
        {
            var dialog = CustomDialog("M32-007 安装预演", 420);
            var panel = (StackPanel)dialog.Content;
            var mode = new ComboBox { ItemsSource = new[] { "新增", "更新", "移除", "回滚" }, SelectedIndex = 0 };
            AddField(panel, "操作", mode);
            var source = FileField(panel, "曲包 ZIP 或回滚计划 JSON", "ZIP / JSON|*.zip;*.json", null);
            var game = new TextBox();
            var output = new TextBox();
            AddField(panel, "M32-007 contents 目录", game);
            AddField(panel, "预演输出目录（新目录）", output);
            var button = new Button { Content = "生成预演", IsDefault = true, Margin = new Thickness(0, 12, 0, 0) };
            panel.Children.Add(button);
            button.Click += (s, e) => { if (OptionalPath(source) != null && OptionalPath(output) != null && (mode.SelectedIndex == 3 || OptionalPath(game) != null)) dialog.DialogResult = true; };
            if (CustomLocalization.ShowWindow(dialog) != true) return;
            string inPath = OptionalPath(source), gamePath = OptionalPath(game), outPath = OptionalPath(output);
            int action = mode.SelectedIndex;
            RunCustomWork("正在生成预演…", () =>
            {
                string plan = action == 3 ? CustomStage.Rollback(Path.GetDirectoryName(inPath), outPath) :
                    CustomStage.Preview(inPath, gamePath, outPath, new[] { "add", "update", "remove" }[action]);
                return Tuple.Create("已生成预演计划", plan);
            });
        }

        void ConvertCurrentChart()
        {
            if (chart == null) throw new InvalidDataException("请先选择难度。");
            var save = new SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(doc.DisplayName), Filter = "JSON|*.json|SQ3|*.sq3|SQ2|*.sq2|DTX|*.dtx" };
            if (CustomLocalization.ShowFileDialog(save, window) != true) return;
            string ext = Path.GetExtension(save.FileName).ToLowerInvariant();
            if (ext == ".dtx") CustomCharts.WriteDtx(doc, chart, save.FileName);
            else if (ext == ".json") WriteFileAtomically(save.FileName, CustomCharts.Json(doc.Sequence));
            else
            {
                byte[] data = CustomCharts.ConvertSequence(doc.Sequence, ext == ".sq3", false).Encode();
                CustomCli.WriteCompanions(Path.GetDirectoryName(save.FileName), doc.Sequence, doc);
                WriteFileAtomically(save.FileName, data);
            }
            Status("已导出 " + Path.GetFileName(save.FileName));
        }

        void RenderCurrentChart()
        {
            if (chart == null) throw new InvalidDataException("请先选择难度。");
            var file = new SaveFileDialog { Filter = "WAV|*.wav", FileName = Path.GetFileNameWithoutExtension(doc.DisplayName) + "-" + chart.Label + ".wav" };
            if (CustomLocalization.ShowFileDialog(file, window) != true) return;
            var selected = chart;
            var document = doc;
            RunCustomWork("正在渲染音频…", () =>
            {
                CustomCli.Render(document, selected).WriteWave(file.FileName);
                return Tuple.Create("已导出 " + Path.GetFileName(file.FileName), file.FileName);
            });
        }

        void FileTools()
        {
            var dialog = CustomDialog("文件转换与归档", 410);
            var panel = (StackPanel)dialog.Content;
            var labels = new[] { "提取 IFS / FCN", "打包 IFS", "提取 VA3", "转为 BMP BIN", "BMP BIN 转 WAV",
                "XML 转二进制 XML", "二进制 XML 转 XML", "清理 DTX 与音频", "生成 TEX", "TEX 转 PNG", "打包 TEXBIN", "提取 TEXBIN",
                "BGM 分离鼓", "BGM 分离吉他", "BGM 分离贝斯", "GST 相位混音" };
            var commands = new[] { "unpack", "pack-ifs", "unpack-va3", "bmp-encode", "bmp-decode", "xml-encode", "xml-decode", "clean-dtx",
                "tex-encode", "tex-decode", "pack-texbin", "unpack-texbin", "drum", "guitar", "bass", "gst-phase" };
            var type = new ComboBox { ItemsSource = labels, SelectedIndex = 0 };
            AddField(panel, "工具", type);
            var input = FileField(panel, "输入文件或目录", "所有文件|*.*", null);
            var output = new TextBox();
            AddField(panel, "输出路径", output);
            var run = new Button { Content = "运行", IsDefault = true, Margin = new Thickness(0, 12, 0, 0) };
            run.Click += (s, e) => { if (OptionalPath(input) != null && OptionalPath(output) != null) dialog.DialogResult = true; };
            panel.Children.Add(run);
            if (CustomLocalization.ShowWindow(dialog) != true) return;
            string task = commands[type.SelectedIndex], src = OptionalPath(input), dest = OptionalPath(output);
            string[] args = type.SelectedIndex >= 12 ? new[] { "mix", task, src, dest } : new[] { task, src, dest };
            RunCustomWork("正在转换…", () =>
            {
                CustomCli.Execute(args, TextWriter.Null);
                return Tuple.Create("已生成 " + Path.GetFileName(dest), Path.GetFullPath(dest));
            });
        }
    }
}
