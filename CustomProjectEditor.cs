using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        CustomProject project;
        DispatcherTimer projectAutosave;

        internal static string AvailableProjectDirectory(string parent, string name)
        {
            parent = Path.GetFullPath(parent);
            name = String.Concat((name ?? "").Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.').TrimEnd();
            if (name.Length == 0) name = "临时项目";
            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (new[] { "CON", "PRN", "AUX", "NUL" }.Contains(stem) || (stem.Length == 4 &&
                (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] >= '1' && stem[3] <= '9'))
                name = "_" + name;
            string path = Path.Combine(parent, name);
            if (!Directory.Exists(path) && !File.Exists(path)) return path;
            for (int suffix = 2; suffix < 10000; suffix++)
            {
                path = Path.Combine(parent, name + "-" + suffix.ToString(CultureInfo.InvariantCulture));
                if (!Directory.Exists(path) && !File.Exists(path)) return path;
            }
            return Path.Combine(parent, name + "-" + Guid.NewGuid().ToString("N"));
        }

        static bool IsProjectPath(string path)
        {
            return String.Equals(Path.GetFileName(path), CustomProject.FileName, StringComparison.OrdinalIgnoreCase);
        }

        void OpenProjectMenu()
        {
            var dialog = CustomDialog("本地项目", 360);
            var panel = (StackPanel)dialog.Content;
            Action<string, Action> item = (caption, action) =>
            {
                var button = SoundButton(caption);
                panel.Children.Add(button);
                button.Click += (s, e) => { dialog.Close(); Try(action); };
            };
            item("新建空白项目   Ctrl+N", NewBlankProject);
            item("从 DTX 文件／ZIP 导入…", () => ImportDtxProject(false));
            item("从 DTX 文件夹导入…", () => ImportDtxProject(true));
            item("打开项目目录…", () =>
            {
                var path = ChooseFolder("选择工作台建立的项目目录（包含 project.json）");
                if (path != null) OpenProject(path);
            });
            item("打开 Hook 曲包目录…", () =>
            {
                var path = ChooseFolder("选择已导出的 Hook 单曲包目录");
                if (path == null || !ConfirmClose()) return;
                if (!TryOpenHookPackage(path)) throw new InvalidDataException("该目录不是 Hook 单曲包。");
            });
            if (project != null)
            {
                item(project.HookPackage == null ? "保存项目   Ctrl+S" : "保存 Hook 曲包   Ctrl+S", SaveProject);
                item("项目设置与等级…", ProjectProperties);
                foreach (string file in CustomProjectXml.Files) item("编辑 " + file + "…", () => EditProjectXml(file));
                item("编辑 Phrase…", EditProjectPhrases);
                if (!project.Settings.EditMode)
                {
                    item("补充缺音…", RepairProjectSound);
                    item("验证并关联 WMV…", AttachVerifiedProjectVideo);
                }
                if (project.HookPackage == null)
                {
                    item("导出 Hook 曲包…", ExportProject);
                    item("导出独立 SQ3…", SaveChartFile);
                }
            }
            CustomLocalization.ShowWindow(dialog);
        }

        string ChooseFolder(string title, Window owner = null, string initial = null)
        {
            return CustomFolderPicker.Choose(owner ?? window, title, initial ?? Environment.CurrentDirectory);
        }

        void NewBlankProject()
        {
            var dialog = CustomDialog("新建谱面项目", 470);
            var panel = (StackPanel)dialog.Content;
            var title = new TextBox { Text = "临时项目" };
            var artist = new TextBox();
            var part = new ComboBox { ItemsSource = new[] { "鼓谱", "吉他／贝斯谱" }, SelectedIndex = 1 };
            var target = new TextBox();
            var tempo = new TextBox { Text = "120" };
            var count = new TextBox { Text = "64" };
            string parent = Path.GetFullPath(Environment.CurrentDirectory);
            Func<string> suggestPath = () => AvailableProjectDirectory(parent, title.Text);
            string suggested = suggestPath();
            var location = new TextBox { Text = suggested };
            title.TextChanged += (s, e) =>
            {
                if (location.Text == suggested) location.Text = suggested = suggestPath();
            };
            AddField(panel, "曲名", title);
            AddField(panel, "作者（可留空）", artist);
            AddField(panel, "目标曲号（可稍后填写）", target);
            AddField(panel, "谱面类型", part);
            AddField(panel, "BPM（4/4）", tempo);
            AddField(panel, "小节数", count);
            var locationRow = new DockPanel();
            var browse = SoundButton("选择父目录…");
            DockPanel.SetDock(browse, Dock.Right);
            locationRow.Children.Add(browse);
            locationRow.Children.Add(location);
            panel.Children.Add(new TextBlock { Text = "新项目目录", Margin = new Thickness(0, 6, 0, 3) });
            panel.Children.Add(locationRow);
            browse.Click += (s, e) =>
            {
                string selected = ChooseFolder("选择存放新项目的父目录", dialog, parent);
                if (selected == null) return;
                parent = selected;
                location.Text = suggested = suggestPath();
            };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(error);
            var create = SoundButton("创建项目");
            create.IsDefault = true;
            panel.Children.Add(create);
            uint id = 0;
            double bpm = 0;
            int measures = 0;
            string destination = null;
            create.Click += (s, e) =>
            {
                id = 0;
                if (String.IsNullOrWhiteSpace(title.Text) ||
                    (!String.IsNullOrWhiteSpace(target.Text) && (!UInt32.TryParse(target.Text, out id) || id > Int32.MaxValue)) ||
                    !Double.TryParse(tempo.Text, out bpm) || Double.IsNaN(bpm) || bpm < 20 || bpm > 1000 ||
                    !Int32.TryParse(count.Text, out measures) || measures < 1 || measures > 1000 || String.IsNullOrWhiteSpace(location.Text))
                {
                    error.Text = "请填写曲名和项目目录。曲号可留空或填 0–2147483647，BPM 为 20–1000，小节数为 1–1000。";
                    return;
                }
                try
                {
                    destination = CustomProject.Folder(location.Text.Trim());
                    if (Directory.Exists(destination) || File.Exists(destination))
                    {
                        error.Text = "该路径已存在，请填写新目录。";
                        return;
                    }
                }
                catch (Exception problem)
                {
                    if (!(problem is IOException || problem is ArgumentException || problem is InvalidDataException ||
                        problem is UnauthorizedAccessException || problem is NotSupportedException)) throw;
                    error.Text = problem.Message;
                    return;
                }
                dialog.DialogResult = true;
            };
            dialog.Loaded += (s, e) => { title.Focus(); title.SelectAll(); };
            if (CustomLocalization.ShowWindow(dialog) != true || !ConfirmClose()) return;
            var opened = CustomProject.CreateBlank(destination, title.Text, artist.Text, id, part.SelectedIndex, bpm, measures);
            UseProject(opened);
            Status("已创建项目 · " + opened.Settings.Title + "。可用「新增难度」创建第一张谱面。");
        }

        int SelectDtxSong(DtxImport[][] songs)
        {
            if (songs.Length == 1) return 0;
            var dialog = CustomDialog("选择导入歌曲", 520);
            var list = new ComboBox { ItemsSource = songs.Select(g => g[0].Title + " · " + g[0].Artist + " · " + DtxImportSummary(g)).ToArray(), SelectedIndex = 0 };
            var panel = (StackPanel)dialog.Content;
            panel.Children.Add(list);
            var proceed = SoundButton("导入");
            panel.Children.Add(proceed);
            proceed.Click += (s, e) => dialog.DialogResult = true;
            return CustomLocalization.ShowWindow(dialog) == true ? list.SelectedIndex : -1;
        }

        void ImportDtxProject(bool folder)
        {
            bool? append = ChooseDtxImportMode();
            if (!append.HasValue) return;
            string input;
            if (folder) input = ChooseFolder("选择 DTX 文件夹");
            else
            {
                var file = new OpenFileDialog { Filter = "DTX 谱面和 ZIP 压缩包|*.dtx;*.zip" };
                input = CustomLocalization.ShowFileDialog(file, window) == true ? file.FileName : null;
            }
            if (input != null) ImportDtxProjectPath(input, append.Value);
        }

        void ImportDtxProject(string input)
        {
            bool? append = ChooseDtxImportMode();
            if (append.HasValue) ImportDtxProjectPath(input, append.Value);
        }

        void ImportDtxProjectPath(string input, bool append)
        {
            if (append && project != null && project.HookPackage == null) { AppendDtxProject(input); return; }
            if (!ConfirmClose()) return;
            var dialog = CustomDialog("创建 DTX 项目", 465);
            var panel = (StackPanel)dialog.Content;
            var location = new TextBox { Text = AvailableProjectDirectory(Environment.CurrentDirectory,
                Path.GetFileNameWithoutExtension(input.TrimEnd('\\', '/')) + "-studio") };
            var source = new TextBox();
            var target = new TextBox();
            AddField(panel, "新项目路径", location);
            AddField(panel, "来源曲号（可留空）", source);
            AddField(panel, "目标曲号（可留空）", target);
            var ok = SoundButton("创建");
            ok.IsDefault = true;
            panel.Children.Add(ok);
            ok.Click += (s, e) => dialog.DialogResult = true;
            if (CustomLocalization.ShowWindow(dialog) != true) return;
            string destination = location.Text;
            uint? sourceId = OptionalNumber(source.Text), targetId = OptionalNumber(target.Text);
            using (var archive = new DtxZip(input))
            {
                var songs = archive.Songs();
                int song = SelectDtxSong(songs);
                if (song < 0) return;
                RunCustomWork("正在创建项目…", () =>
                {
                    // The import owns its index and media lifetime on the worker.
                    using (var inputArchive = new DtxZip(input))
                    {
                        var opened = CustomProject.Import(inputArchive, song, destination, sourceId, targetId);
                        window.Dispatcher.Invoke(() => UseProject(opened));
                        return Tuple.Create("已创建项目 · " + opened.Settings.Title, opened.Root);
                    }
                });
            }
        }

        static uint? OptionalNumber(string text)
        {
            return String.IsNullOrWhiteSpace(text) ? (uint?)null : UInt32.Parse(text.Trim(), CultureInfo.InvariantCulture);
        }

        void OpenProject(string path)
        {
            if (!ConfirmClose()) return;
            if (TryOpenHookPackage(path)) return;
            var opened = CustomProject.Open(path, false);
            if (opened.HasRecovery)
            {
                var choice = CustomLocalization.Message(window, "发现更新的自动保存版本。是否恢复？", "项目恢复",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Cancel) return;
                if (choice == MessageBoxResult.Yes) opened = CustomProject.Open(path, true);
            }
            UseProject(opened);
        }

        void UseProject(CustomProject opened)
        {
            SetDocuments(new[] { opened.Document });
            project = opened;
            if (projectAutosave == null)
            {
                projectAutosave = new DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
                projectAutosave.Tick += (s, e) =>
                {
                    if (project != null && window.IsEnabled && !window.OwnedWindows.OfType<Window>().Any(w => w.IsVisible))
                        Try(() => project.Save(true));
                };
            }
            if (opened.HookPackage == null) projectAutosave.Start();
            else projectAutosave.Stop();
            Button("saveFile").Content = opened.HookPackage == null ? "保存项目" : "保存 Hook 曲包";
            RefreshPhrasePanel();
            RenderPlayhead();
            Refresh();
            Status(opened.Notice ?? "项目已打开 · " + opened.Settings.Title);
        }

        void SaveProject()
        {
            project.Save(false);
            Refresh();
            if (project.HookPackage == null) Status("项目已保存 · " + project.Settings.Title);
            else
            {
                Status("Hook 曲包已保存 · " + project.Settings.Title);
                Element<TextBlock>("status").ToolTip = project.HookBackupPath;
            }
        }

        bool ConfirmProjectClose()
        {
            if (!project.HasChanges()) return true;
            bool hook = project.HookPackage != null;
            var choice = CustomLocalization.Message(window, hook ? "保存 Hook 曲包修改？" : "保存项目修改？",
                hook ? "保存 Hook 曲包" : "Studio 项目", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (choice == MessageBoxResult.Yes) { Try(SaveProject); return !project.HasChanges(); }
            return choice == MessageBoxResult.No;
        }

        void ProjectProperties()
        {
            var data = project.Settings;
            var dialog = CustomDialog("项目设置", 530);
            dialog.MaxHeight = 770;
            var panel = (StackPanel)dialog.Content;
            dialog.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var title = new TextBox { Text = data.Title };
            var artist = new TextBox { Text = data.Artist };
            var target = new TextBox { Text = data.TargetId.ToString(), IsReadOnly = data.EditMode };
            var offset = new TextBox { Text = data.OffsetMs.ToString(), IsReadOnly = data.EditMode };
            var start = new TextBox { Text = data.PreviewStart.ToString(CultureInfo.InvariantCulture), IsReadOnly = data.EditMode };
            var ratings = new TextBox { Text = String.Join(" ", data.Ratings.SelectMany(part => part.Value.Select(d => part.Key + ":" + d.Key + "=" + d.Value))) };
            var missing = new CheckBox { Content = "接受未修复的缺音后导出", IsChecked = data.AcceptMissing };
            var tempos = doc.Sequence.Blocks.Where(b => b.Kind == 1).SelectMany(b => b.Events.Where(e => b.Type(e) == 1))
                .Select(e => GfdmAudio.Bin.UInt(e.Bytes, 52)).Where(n => n != 0).Select(n => (60000000.0 / n).ToString("0.##", CultureInfo.InvariantCulture));
            var mdb = CustomProjectXml.Get(project, CustomProjectXml.MdbFile);
            bool hook = project.HookPackage != null;
            string video = data.EditMode ? "使用游戏原曲资源" : data.CompatibleVideo != null ? "已验证 WMV" :
                data.ThemeMovieId.HasValue ? "游戏主题 " + CustomProjectVideo.ThemeFile(data) + (data.Video == null ? "" : "（DTX 源视频已保存）") :
                data.Video == null ? "无源视频" : "源视频已保存，未导出";
            if (hook)
            {
                int movieId = (int)mdb.Element("xg_movie_disp_id");
                video = (string)mdb.Element("xg_movie_disp_type") == "4" && movieId >= 0 ?
                    "游戏主题 tm" + movieId.ToString("0000", CultureInfo.InvariantCulture) + ".wmv" : "沿用曲包视频设置";
            }
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "来源曲号 " + data.SourceId + " · BPM " + String.Join(" / ", tempos.Distinct()) +
                Environment.NewLine + "初出版本（GF / DM）：" + mdb.Element("first_ver").Value +
                Environment.NewLine + "视频：" + video });
            AddField(panel, "曲名", title);
            AddField(panel, "作者", artist);
            AddField(panel, "目标曲号（0 表示未设置）", target);
            AddField(panel, "导出延迟（毫秒）", offset);
            AddField(panel, "自动试听起点（秒）", start);
            AddField(panel, "等级（例如 drum:EXT=720）", ratings);
            if (project.HookPackage == null) panel.Children.Add(missing);
            var diagnostics = new TextBox { IsReadOnly = true, MaxHeight = 76, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = String.Join(Environment.NewLine, data.Diagnostics.Select(d => d.Source + " · " + SequenceBlock.DifficultyNames[d.Level] +
                    " · " + d.Measure.ToString("000") + " 小节 · WAV" + d.Reference + " · " + (d.Replacement == null ? d.File ?? "未定义" : "已补音"))
                    .Concat(data.MediaWarnings)) };
            if (data.Diagnostics.Length > 0 || data.MediaWarnings.Length > 0) AddField(panel, "素材诊断", diagnostics);
            if (data.EditMode) panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = project.HookPackage == null ? "EDIT 沿用原曲号和游戏资源。保存与导出包含谱面和三份 XML；追加导入引入新音色或伴奏时，才补充对应资源包。" :
                    "保存会同步更新当前 Hook 曲包中的谱面、XML 和 SEQ IFS，并备份原包。" });
            var cover = data.EditMode ? new TextBox() : FileField(panel, "更换封面（PNG，可选）", "PNG|*.png", "");
            var backing = data.EditMode ? new TextBox() : FileField(panel, "更换底轨（可选）", "音频|*.wav;*.ogg;*.mp3;*.bin", "");
            var preview = data.EditMode ? new TextBox() : FileField(panel, "更换试听（可选）", "音频|*.wav;*.ogg;*.mp3;*.bin", "");
            var bonus = data.EditMode ? new TextBox() : FileField(panel, "关联 EV2（可选）", "EV2 / XML|*.ev2;*.xml", "");
            var apply = SoundButton("应用并保存");
            panel.Children.Add(apply);
            apply.Click += (s, e) => dialog.DialogResult = true;
            if (CustomLocalization.ShowWindow(dialog) != true) return;
            uint id; int delay; double previewStart;
            if (!UInt32.TryParse(target.Text, out id) || id > Int32.MaxValue || !Int32.TryParse(offset.Text, out delay) ||
                delay < 0 || delay > 30000 || !Double.TryParse(start.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out previewStart) ||
                Double.IsNaN(previewStart) || Double.IsInfinity(previewStart) || previewStart < 0 || String.IsNullOrWhiteSpace(title.Text))
                throw new InvalidDataException("请检查曲名、目标曲号、偏移和试听起点。");
            var parsed = new PackageOptions();
            foreach (string rating in ratings.Text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)) CustomCli.SetRating(parsed, rating);
            var pcm = OptionalPath(backing) == null ? null : CustomAudio.Read(backing.Text.Trim());
            string newCover = CustomProject.CopyAsset(project.Root, OptionalPath(cover), "cover");
            string newBacking = CustomProject.CopyAsset(project.Root, OptionalPath(backing), "backing");
            string newPreview = CustomProject.CopyAsset(project.Root, OptionalPath(preview), "preview");
            string newBonus = CustomProject.CopyAsset(project.Root, OptionalPath(bonus), "bonus");
            data.Title = title.Text.Trim(); data.Artist = artist.Text.Trim(); data.TargetId = id; data.OffsetMs = delay; data.PreviewStart = previewStart;
            data.Ratings = parsed.Difficulty; data.AcceptMissing = missing.IsChecked == true;
            data.Cover = newCover ?? data.Cover; data.Backing = newBacking ?? data.Backing;
            data.Preview = newPreview ?? data.Preview; data.Bonus = newBonus ?? data.Bonus;
            doc.Sequence = doc.Sequence.WithMusicId(id);
            if (pcm != null)
            {
                doc.ImportedBacking = pcm;
                Array.Clear(doc.ImportedPartBackings, 0, doc.ImportedPartBackings.Length);
                data.PartBackings = new string[3];
                SwitchDocument(doc);
            }
            RefreshPhrasePanel();
            Refresh();
            SaveProject();
        }

        void RepairProjectSound()
        {
            var dialog = CustomDialog("补充缺音", 420);
            var panel = (StackPanel)dialog.Content;
            var missing = new ComboBox { ItemsSource = project.Settings.Diagnostics.Where(d => d.Replacement == null && d.Part >= 0)
                .Select(d => d.Reference).Distinct().ToArray(), SelectedIndex = 0 };
            AddField(panel, "DTX WAV 编号", missing);
            var audio = FileField(panel, "补充音源", "音频|*.wav;*.ogg;*.mp3;*.xa", "");
            var apply = SoundButton("补音并保存");
            panel.Children.Add(apply);
            apply.Click += (s, e) => dialog.DialogResult = true;
            if (CustomLocalization.ShowWindow(dialog) != true || missing.SelectedItem == null || OptionalPath(audio) == null) return;
            CustomProjectAudio.Repair(project, (string)missing.SelectedItem, audio.Text.Trim());
            SoundBankChanged();
            timeline.InvalidateVisual();
            SaveProject();
        }

        void AttachVerifiedProjectVideo()
        {
            var dialog = CustomDialog("验证兼容视频", 465);
            var panel = (StackPanel)dialog.Content;
            var video = FileField(panel, "ASF/WMV WVC1 文件", "WMV|*.wmv", "");
            var probe = FileField(panel, "ffprobe.exe", "ffprobe|ffprobe.exe", "");
            var apply = SoundButton("验证并保存");
            panel.Children.Add(apply);
            apply.Click += (s, e) => dialog.DialogResult = true;
            if (CustomLocalization.ShowWindow(dialog) != true || OptionalPath(video) == null || OptionalPath(probe) == null) return;
            CustomHookExport.SetVideo(project, video.Text.Trim(), probe.Text.Trim());
            SaveProject();
        }

        bool ConfirmProjectExport(out bool acceptMissing)
        {
            acceptMissing = false;
            int count = project.Settings.Diagnostics.Count(d => d.Replacement == null);
            if (count == 0 || project.Settings.AcceptMissing) return true;
            var dialog = CustomDialog("缺音导出确认", 420);
            var panel = (StackPanel)dialog.Content;
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "项目有 " + count + " 个缺音引用。是否接受缺音并继续导出？" +
                Environment.NewLine + Environment.NewLine + "是：接受本次缺音，继续导出。" + Environment.NewLine +
                "否：打开修复缺音窗口。" + Environment.NewLine + "取消：结束本次导出。" });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            panel.Children.Add(buttons);
            var choice = MessageBoxResult.Cancel;
            foreach (var result in new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel })
            {
                var value = result;
                var button = SoundButton(result == MessageBoxResult.Yes ? "是" : result == MessageBoxResult.No ? "否" : "取消");
                button.IsCancel = result == MessageBoxResult.Cancel;
                button.IsDefault = result == MessageBoxResult.Cancel;
                button.Click += (s, e) => { choice = value; dialog.DialogResult = value == MessageBoxResult.Yes; };
                buttons.Children.Add(button);
            }
            CustomLocalization.ShowWindow(dialog);
            if (choice == MessageBoxResult.No) RepairProjectSound();
            acceptMissing = choice == MessageBoxResult.Yes;
            return acceptMissing;
        }

        string HookExportDirectory()
        {
            return CustomFolderPicker.Choose(window, "选择 Hook 输出根目录 · 将生成 customs/" +
                project.Settings.TargetId.ToString(CultureInfo.InvariantCulture) + " · Ctrl+L 输入地址", HookExportStartDirectory(), "选择输出根目录");
        }

        internal string HookExportStartDirectory()
        {
            return CustomFolderPicker.InitialDirectory(userSettings == null || String.IsNullOrWhiteSpace(userSettings.HookExportRoot)
                ? Environment.CurrentDirectory : userSettings.HookExportRoot);
        }

        HookExportMode? ChooseHookExportMode()
        {
            bool editProject = project.Settings.EditMode;
            var dialog = CustomDialog("选择 Hook 曲包类型", 475);
            var panel = (StackPanel)dialog.Content;
            var edit = new RadioButton { Name = "hookExportEdit", Content = "EDIT 包", GroupName = "hookExportMode",
                IsChecked = editProject, IsEnabled = editProject };
            var custom = new RadioButton { Name = "hookExportCustom", Content = "自制包", GroupName = "hookExportMode",
                IsChecked = !editProject, IsEnabled = !editProject };
            panel.Children.Add(edit);
            panel.Children.Add(new TextBlock { Text = "适用于基于原曲的 EDIT 项目，输出独立 SQ3 并沿用原游戏资源。",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18, 3, 0, 10) });
            panel.Children.Add(custom);
            panel.Children.Add(new TextBlock { Text = "适用于新建或导入的自制项目，将 SQ3 与音色写入 SEQ IFS。",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18, 3, 0, 0) });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            var next = SoundButton("继续");
            next.Name = "hookExportContinue";
            next.IsDefault = true;
            next.Click += (s, e) => dialog.DialogResult = true;
            var cancel = SoundButton("取消");
            cancel.Name = "hookExportCancel";
            cancel.IsCancel = true;
            cancel.Click += (s, e) => dialog.DialogResult = false;
            buttons.Children.Add(next);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            if (CustomLocalization.ShowWindow(dialog) != true) return null;
            return edit.IsChecked == true ? HookExportMode.Edit : HookExportMode.Custom;
        }

        void ExportProject()
        {
            if (project.HookPackage != null) { SaveProject(); return; }
            var mode = ChooseHookExportMode();
            if (!mode.HasValue) return;
            CustomHookExport.ValidateMode(project, mode.Value);
            bool acceptMissing;
            if (!ConfirmProjectExport(out acceptMissing)) return;
            string root = HookExportDirectory();
            if (root == null) return;
            SaveProject();
            var input = project;
            RunCustomWork("正在生成 Hook 曲包…", () =>
            {
                string path = CustomHookExport.Export(input, root, acceptMissing, mode.Value);
                return Tuple.Create("Hook 曲包已导出 · " + Path.GetFileName(path), path);
            });
        }
    }
}
