using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using Microsoft.Win32;
using Classic = GfdmAudio;
using Modern = GitadoraAudio;

namespace GfdmChartEditor
{
    sealed class Document
    {
        public Sequence Sequence;
        public string Name, Source, ArchivePath;
        public uint OriginalMusicId;
        public bool ImportedDtx;
        public DtxImport DtxSource;
        public DtxImport[] DtxInputs;
        public Func<SequenceBlock, Func<byte[]>> Backing, Bank;
        public Func<byte[]> BaseBacking;
        public Func<SequenceBlock, Modern.Asset> IfsBacking;
        public Classic.Pcm ImportedBacking;
        public readonly Classic.Pcm[] ImportedPartBackings = new Classic.Pcm[3];
        internal Classic.Pcm ImportedBackingFor(SequenceBlock block)
        {
            return block != null && block.Part >= 0 && block.Part < ImportedPartBackings.Length && ImportedPartBackings[block.Part] != null
                ? ImportedPartBackings[block.Part] : ImportedBacking;
        }
        internal Classic.Pcm ReadBaseBacking()
        {
            if (ImportedPartBackings.Any(pcm => pcm != null)) return null;
            if (ImportedBacking != null && (IfsBacking == null || BaseBacking == null)) return ImportedBacking;
            return BaseBacking == null ? null : Classic.Adpcm.ReadBgm(BaseBacking());
        }

        internal Classic.Pcm ReadBacking(SequenceBlock block)
        {
            if (block != null && block.Part < ImportedPartBackings.Length && ImportedPartBackings[block.Part] != null) return ImportedPartBackings[block.Part];
            var asset = IfsBacking == null ? null : IfsBacking(block);
            if (asset != null) return Classic.Adpcm.ReadBgm(asset.Read());
            if (ImportedBacking != null) return ImportedBacking;
            var read = Backing == null ? null : Backing(block);
            return read == null ? null : Classic.Adpcm.ReadBgm(read());
        }
        public Func<SequenceBlock, string> LooseBankPath;
        public readonly SoundBank[] SoundBanks = new SoundBank[2];
        public SoundBank DefaultDrums;
        public Func<byte[]> DrumDefaults;
        public string PhrasePath, PhraseError;
        public PhraseSection[] Phrases = PhraseTable.Empty;
        Sequence savedSequence;
        Event[][] savedEvents;
        public bool Dirty { get { return Sequence != savedSequence || Sequence.Blocks.Where((block, i) => block.Events != savedEvents[i]).Any(); } }
        public void MarkSaved()
        {
            savedSequence = Sequence;
            savedEvents = Sequence.Blocks.Select(block => block.Events).ToArray();
        }
        public string DisplayName
        {
            get
            {
                string stem = Path.GetFileNameWithoutExtension(Name);
                return Sequence.MusicId != OriginalMusicId && stem.Length == 5 &&
                    (stem[0] == 'd' || stem[0] == 'g' || stem[0] == 'm') && stem.Skip(1).All(Char.IsDigit)
                    ? stem[0] + Sequence.MusicId.ToString("0000") + Sequence.Extension : Name;
            }
        }
        public override string ToString() { return DisplayName + (Dirty ? " *" : ""); }
    }

    sealed class Edit
    {
        public Document Owner;
        public SequenceBlock Chart;
        public Event[] Before, After;
        public Event OldNote, NewNote;
        public Sequence PreviousSequence, NextSequence;
        public SequenceBlock PreviousChart;
        public Document[] MusicFiles;
        public Sequence[] OldMusic, NewMusic;
        public SequenceBlock[] VolumeCharts;
        public Event[][] BeforeVolumes, AfterVolumes;
    }

    sealed class LaneChoice
    {
        public int Number;
        public string Label;
        public override string ToString() { return Label; }
    }

    sealed partial class Editor
    {
        static readonly string[] InstrumentNames = { "鼓", "吉他", "贝斯", "吉他 OPEN" };
        readonly Window window;
        readonly Timeline timeline = new Timeline();
        readonly List<Edit> undo = new List<Edit>(), redo = new List<Edit>();
        readonly MediaPlayer player = new MediaPlayer();
        readonly Classic.WaveOutput automaticAudio = new Classic.WaveOutput();
        readonly Classic.WaveOutput backingAudio = new Classic.WaveOutput();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly PreviewClock previewClock = new PreviewClock();
        Document doc;
        DtxZip importedDtxZip;
        SequenceBlock chart;
        Event selection;
        BeatGrid beats;
        bool binding, scrollUpdating, playing, audioReady, mediaRunning, autoMode;
        string tempAudio, lastExport, catalogPath;
        string externalBacking;
        GameSkin manualModernSkin, manualClassicSkin;
        CancellationTokenSource previewRender;
        bool? phrasePanelOpen;
        bool changingSpeed;
        bool xgWailingRules;
        double modernSpeed = 1, classicSpeed = 1;
        double speedFrom = 1, speedTo = 1, speedStarted;
        int currentPhrase = -1;
        uint[] comboTicks = new uint[0];
        double playhead, nextAudioPoll, nextHudUpdate, fpsStarted;
        int fpsFrames;
        TimeSpan lastComposition;
        double Duration
        {
            get
            {
                double end = chart == null ? 0 : (double)chart.End / chart.Rate;
                var audio = autoMode ? automaticAudio.Audio : backingAudio.Audio;
                return audio == null ? end : Math.Max(end, (double)audio.Frames / audio.Rate);
            }
        }

        public Editor()
        {
            CustomLocalization.SetLanguage(userSettings.Language);
            using (var stream = typeof(Editor).Assembly.GetManifestResourceStream("editor.xaml"))
                window = (Window)XamlReader.Load(stream);
            ((Border)window.FindName("timelineHost")).Child = timeline;
            timeline.SizeChanged += (s, e) => UpdateScroll();
            timeline.Select = Select;
            timeline.Seek = Seek;
            timeline.Place = placement => Try(() => Place(placement));
            timeline.Move = (note, at, lane, auto) => Try(() => Move(note, at, lane, auto));
            timeline.ResizeHold = (note, hold) => Try(() => ResizeHold(note, hold));
            timeline.MakeOpen = note => Try(() => MakeOpen(note));
            timeline.CycleWailing = note => Try(() => CycleWailing(note));
            Scroll.ValueChanged += (s, e) => { if (!scrollUpdating) Try(() => Seek(Scroll.Value)); };
            Box("snap").ItemsSource = new[] { "关闭", "1/4", "1/8", "1/12", "1/16", "1/24", "1/32" };
            Box("snap").SelectedIndex = 4;
            timeline.Snap = 4;
            Box("snap").SelectionChanged += (s, e) =>
            {
                timeline.Snap = new[] { 0, 1, 2, 3, 4, 6, 8 }[Box("snap").SelectedIndex];
                timeline.InvalidateVisual();
            };
            Box("zoom").ItemsSource = new[] { "25%", "50%", "100%", "150%", "200%", "400%" };
            Box("zoom").SelectedIndex = 2;
            Box("zoom").SelectionChanged += (s, e) =>
            {
                timeline.PixelsPerSecond = new[] { 75, 150, 300, 450, 600, 1200 }[Box("zoom").SelectedIndex];
                if (!playing) timeline.UseGameSpeed = false;
                UpdateScroll();
                timeline.InvalidateVisual();
            };
            Box("documents").SelectionChanged += (s, e) =>
            {
                if (!binding && Box("documents").SelectedItem is Document) SwitchDocument((Document)Box("documents").SelectedItem);
            };
            Box("speed").SelectionChanged += (s, e) => ChangeSpeed();
            Box("wailRules").ItemsSource = new[] { "M32", "XG2" };
            Box("wailRules").SelectedIndex = 0;
            Box("wailRules").SelectionChanged += (s, e) =>
            {
                xgWailingRules = Box("wailRules").SelectedIndex == 1;
                foreach (var document in (Document[])Box("documents").ItemsSource)
                    foreach (var block in document.Sequence.Blocks)
                        if (block.Modern && block.Strings) block.XgWailing = xgWailingRules;
                Select(selection);
            };
            Box("charts").SelectionChanged += (s, e) =>
            {
                if (!binding && Box("charts").SelectedItem is SequenceBlock) SwitchChart((SequenceBlock)Box("charts").SelectedItem, true);
            };
            On("newFile", NewBlankProject); On("openFile", OpenFile); On("library", OpenLibrary); On("saveFile", Save);
            On("importDtx", OpenDtx);
            On("customs", OpenCustomTools);
            On("project", OpenProjectMenu);
            On("settings", ShowSettings);
            On("editMusicId", EditMusicId);
            On("exportNotesInfo", ExportNotesInfo);
            On("newDifficulty", () => ChooseDifficulty(false)); On("copyDifficulty", () => ChooseDifficulty(true));
            On("selectTool", () => Tool(false)); On("addTool", () => Tool(true));
            On("addOpen", () => Tool(true, true));
            Check("showAuto").Checked += (s, e) => ShowAutoNotes(true);
            Check("showAuto").Unchecked += (s, e) => ShowAutoNotes(false);
            On("undo", () => History(false)); On("redo", () => History(true));
            On("apply", Apply); On("delete", Delete); On("duplicate", Duplicate);
            On("play", TogglePlay); On("rewind", () => Seek(0));
            On("attach", Attach); On("backing", LoadBacking); On("bank", OpenSoundBank); On("skin", ChooseSkin);
            On("previewSound", PreviewSoundId);
            On("trackVolume", EditTrackVolumes);
            On("volumeStatistics", ShowVolumeStatistics);
            Field("sound").TextChanged += (s, e) =>
            {
                if (!showingNoteSound) soundIdEntered = !String.IsNullOrWhiteSpace(Field("sound").Text);
            };
            On("phrase", TogglePhrasePanel);
            On("phraseLoad", ChoosePhraseTable);
            On("phraseEdit", EditProjectPhrases);
            On("phrasePrevious", () => JumpPhrase(currentPhrase - 1));
            On("phraseNext", () => JumpPhrase(currentPhrase + 1));
            Button("autoplay").Click += (s, e) => ToggleAutoPlay();
            automaticAudio.SetVolume(75);
            backingAudio.SetVolume(75);
            soundAudio.SetVolume(75);
            Check("automatic").Checked += (s, e) => Box("lane").IsEnabled = chart != null && chart.Strings && chart.Modern;
            Check("automatic").Unchecked += (s, e) => Box("lane").IsEnabled = true;
            Box("wail").SelectionChanged += (s, e) =>
            {
                timeline.PreviewWailingFront = Box("wail").SelectedIndex == (int)WailDirection.Front;
                timeline.InvalidateVisual();
            };
            window.PreviewKeyDown += OnKey;
            window.Closing += (s, e) => { if (!ConfirmClose()) e.Cancel = true; };
            window.Closed += (s, e) =>
            {
                if (projectAutosave != null) projectAutosave.Stop();
                CompositionTarget.Rendering -= OnComposition;
                CancelRender(); soundAudio.Dispose(); automaticAudio.Dispose(); CloseAudio();
                ReleaseDtxZip();
            };
            player.MediaOpened += (s, e) => { audioReady = true; if (playing) SyncAudio(); };
            player.MediaEnded += (s, e) => { mediaRunning = false; };
            player.MediaFailed += (s, e) => { CloseAudio(); Status("无法播放音频：" + e.ErrorException.Message); };
            Tool(false);
            SetDocuments(new[] { MakeDocument(Sequence.New(true, 1, 0, 120, 12, true), "演示谱面.sq3", null) });
            Status("已载入内置示例。可直接编辑，或打开自己的谱面。");
            ApplyUserLanguage();
        }

        T Element<T>(string name) where T : class { return (T)window.FindName(name); }
        ComboBox Box(string name) { return Element<ComboBox>(name); }
        Button Button(string name) { return Element<Button>(name); }
        TextBox Field(string name) { return Element<TextBox>(name); }
        CheckBox Check(string name) { return Element<CheckBox>(name); }
        ScrollBar Scroll { get { return Element<ScrollBar>("scroll"); } }
        void Text(string name, string text) { Element<TextBlock>(name).Text = text; }
        void Status(string text)
        {
            var status = Element<TextBlock>("status");
            status.Text = text;
            status.ToolTip = null;
        }
        void On(string name, Action action) { Button(name).Click += (s, e) => Try(action); }
        void Try(Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                if (!(e is IOException || e is XmlException || e is InvalidDataException || e is FormatException || e is ArgumentException ||
                    e is OverflowException || e is InvalidOperationException || e is UnauthorizedAccessException ||
                    e is System.Security.Cryptography.CryptographicException)) throw;
                Status(e.Message);
            }
        }
        public void Run(string[] args)
        {
            if (args.Length > 0)
            {
                if (IsDtxZip(args[0]) || Path.GetExtension(args[0]).Equals(".dtx", StringComparison.OrdinalIgnoreCase))
                    window.Loaded += (s, e) => Try(() => ImportDtxProject(args[0]));
                else if (Directory.Exists(args[0])) window.Loaded += (s, e) => Try(() => OpenProject(args[0]));
                else if (IsProjectPath(args[0])) window.Loaded += (s, e) => Try(() => OpenProject(args[0]));
                else if (IsGameXmlPath(args[0])) window.Loaded += (s, e) => Try(() => OpenGameXmlPath(args[0]));
                else window.Loaded += (s, e) => Try(() => LoadPath(Path.GetFullPath(args[0])));
            }
            new Application().Run(window);
        }

        static Document MakeDocument(Sequence sequence, string name, string source, Func<SequenceBlock, Func<byte[]>> backing = null)
        {
            var result = new Document { Sequence = sequence, Name = name, Source = source, Backing = backing };
            result.MarkSaved();
            return result;
        }
        void SetDocuments(IEnumerable<Document> items)
        {
            var docs = items.Where(d => d.Sequence.Blocks.Any(b => b.Editable) || d.Sequence.DifficultyParts().Length != 0).ToArray();
            if (docs.Length == 0) throw new InvalidDataException("文件没有可编辑谱面或有效的 SQ3 节拍区。");
            if (project != null && !docs.Contains(project.Document))
            {
                project = null;
                projectAutosave.Stop();
                Button("saveFile").Content = "导出谱面";
            }
            foreach (var document in docs)
            {
                document.OriginalMusicId = document.Sequence.MusicId;
                foreach (var block in document.Sequence.Blocks)
                    if (block.Modern && block.Strings) block.XgWailing = xgWailingRules;
            }
            undo.Clear(); redo.Clear();
            phrasePanelOpen = null;
            lastExport = null;
            var combo = Box("documents");
            binding = true;
            combo.ItemsSource = docs;
            combo.SelectedIndex = 0;
            binding = false;
            SwitchDocument(docs[0]);
            ReleaseDtxZip();
        }

        void ReleaseDtxZip()
        {
            if (importedDtxZip == null) return;
            importedDtxZip.Dispose();
            importedDtxZip = null;
        }
        void SwitchDocument(Document next)
        {
            doc = next;
            CloseAudio();
            externalBacking = null;
            RefreshCharts(null, false);
        }
        void RefreshCharts(SequenceBlock preferred, bool keepTime)
        {
            binding = true;
            var combo = Box("charts");
            var available = doc.Sequence.Blocks.Where(b => b.Editable).OrderBy(b => b.Part).ThenByDescending(b => b.Level).ToArray();
            var selected = preferred != null && available.Contains(preferred) ? preferred : available.FirstOrDefault();
            combo.ItemsSource = available;
            combo.SelectedItem = selected;
            binding = false;
            SwitchChart(selected, keepTime);
        }
        void SwitchChart(SequenceBlock next, bool keepTime)
        {
            Pause();
            timeline.CancelPointer();
            StopSound();
            InvalidatePreview();
            chart = next;
            timeline.Chart = chart;
            timeline.UseGameSpeed = false;
            bool hasChart = chart != null, strings = hasChart && chart.Strings;
            Element<FrameworkElement>("emptyChart").Visibility = hasChart ? Visibility.Collapsed : Visibility.Visible;
            Element<FrameworkElement>("properties").IsEnabled = hasChart;
            Element<StackPanel>("guitarTools").Visibility = strings ? Visibility.Visible : Visibility.Collapsed;
            Element<DockPanel>("wailRulesPanel").Visibility = strings && chart.Modern ? Visibility.Visible : Visibility.Collapsed;
            foreach (string name in new[] { "charts", "selectTool", "addTool", "snap", "zoom", "speed", "autoplay", "play", "rewind", "attach", "bank", "trackVolume", "volumeStatistics" })
                Element<Control>(name).IsEnabled = hasChart;
            Scroll.IsEnabled = hasChart;
            if (!strings && timeline.PlaceOpen) Tool(false);
            if (hasChart)
            {
                chart.XgWailing = chart.Modern && strings && xgWailingRules;
                SetSpeedOptions();
                ApplySkin();
            }
            beats = hasChart ? new BeatGrid(doc.Sequence, chart) : null;
            timeline.Beats = beats;
            if (hasChart && doc.IfsBacking != null && (!keepTime || useIfsBacking))
                Try(RestoreIfsBacking);
            else if (hasChart && doc.ImportedBackingFor(chart) != null && (!keepTime || externalBacking == null))
                Try(() => { CloseAudio(); LoadImportedBacking(); });
            RefreshPhrasePanel();
            UpdateScroll();
            Seek(keepTime ? playhead : 0);
            Scroll.Tag = strings;
            Button("backing").IsEnabled = HasBacking();
            Select(null);
            Refresh();
        }
        void Refresh()
        {
            string format = doc.Sequence.Modern ? "SQ3" : "SQ2";
            string name = project == null ? doc.DisplayName : project.Settings.Title;
            Text("documentLine", name + "   /   " + format + "   /   曲号 " + doc.Sequence.MusicId.ToString("0000") +
                (doc.Dirty ? (project == null ? "   ·   有未导出修改" : "   ·   有未保存修改") : ""));
            window.Title = "GITADORA自制工作台 — " + name + (doc.Dirty ? " *" : "");
            Text("chartHeading", chart == null ? "无难度谱面" : chart.Label + "  /  " + InstrumentNames[chart.Part]);
            Text("stats", chart == null ? "" : chart.Events.Count(chart.IsNote) + " 音符    ·    " + chart.Rate + " tick/s    ·    " + Timeline.TimeText(Duration, false));
            Button("newDifficulty").Visibility = Button("copyDifficulty").Visibility = doc.Sequence.Modern ? Visibility.Visible : Visibility.Collapsed;
            Button("newDifficulty").IsEnabled = doc.Sequence.DifficultyParts().Any(p => doc.Sequence.AvailableLevels(p).Length != 0);
            Button("copyDifficulty").IsEnabled = chart != null && chart.Modern && doc.Sequence.AvailableLevels(chart.Part).Length != 0;
            Button("exportNotesInfo").IsEnabled = chart != null && chart.Modern;
            Button("undo").IsEnabled = undo.Count != 0;
            Button("redo").IsEnabled = redo.Count != 0;
            timeline.InvalidateVisual();
        }

        void ChooseDifficulty(bool copy)
        {
            int[] parts = (copy ? new[] { chart.Part } : doc.Sequence.DifficultyParts())
                .Where(p => doc.Sequence.AvailableLevels(p).Length != 0).ToArray();
            if (parts.Length == 0) return;
            var dialog = new Window { Owner = window, Title = copy ? "复制为新难度" : "新增空白难度",
                SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var panel = new StackPanel { Margin = new Thickness(18), Width = 280 };
            if (copy) panel.Children.Add(new TextBlock { Text = "源谱面  " + chart.Label });
            var part = new ComboBox { ItemsSource = parts.Select(p => InstrumentNames[p]).ToArray(), IsEnabled = parts.Length > 1 };
            var level = new ComboBox();
            int[] levels = null;
            part.SelectionChanged += (s, e) =>
            {
                if (part.SelectedIndex < 0) return;
                levels = doc.Sequence.AvailableLevels(parts[part.SelectedIndex]);
                level.ItemsSource = levels.Select(l => SequenceBlock.DifficultyNames[l]).ToArray();
                level.SelectedIndex = Math.Max(0, Array.IndexOf(levels, 1));
            };
            part.SelectedIndex = chart == null ? 0 : Math.Max(0, Array.IndexOf(parts, chart.Part));
            AddField(panel, "乐器", part); AddField(panel, "目标难度", level);
            var confirm = new Button { Content = copy ? "复制谱面" : "创建难度", IsDefault = true,
                Margin = new Thickness(0, 15, 0, 0), Padding = new Thickness(7) };
            confirm.Click += (s, e) => dialog.DialogResult = true;
            panel.Children.Add(confirm);
            dialog.Content = panel;
            if (CustomLocalization.ShowWindow(dialog) == true) AddDifficulty(parts[part.SelectedIndex], levels[level.SelectedIndex], copy);
        }

        void AddDifficulty(int part, int level, bool copy)
        {
            var previous = doc.Sequence;
            var next = previous.AddDifficulty(part, level, chart, copy);
            var added = next.Blocks.Last();
            Remember(new Edit { Owner = doc, PreviousSequence = previous, NextSequence = next, PreviousChart = chart, Chart = added });
            doc.Sequence = next;
            RefreshCharts(added, true);
            Status((copy ? "已复制为 " : "已添加空白难度 ") + added.Label + "。");
        }

        static void AddField(Panel panel, string caption, Control control)
        {
            panel.Children.Add(new TextBlock { Text = caption, Margin = new Thickness(0, 6, 0, 3) });
            panel.Children.Add(control);
        }
        bool ConfirmClose()
        {
            if (project != null) return ConfirmProjectClose();
            var docs = Box("documents").ItemsSource as Document[];
            return docs == null || !docs.Any(d => d.Dirty || d.SoundBanks.Any(bank => bank != null && bank.Dirty)) ||
                CustomLocalization.Message(window, "当前有未导出的谱面或音色修改。放弃这些修改并继续？", "未导出的修改",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
        }
        void OpenFile()
        {
            var dialog = new OpenFileDialog { Filter = "谱面与资源包|*.sq2;*.sq3;*.ifs;*.json;*.dsq;*.gsq;*.zip|游戏 XML 与 XML 项目|*.xml;*.gdx-xml|所有文件|*.*" };
            if (CustomLocalization.ShowFileDialog(dialog, window) != true) return;
            if (IsDtxZip(dialog.FileName) || Path.GetExtension(dialog.FileName).Equals(".dtx", StringComparison.OrdinalIgnoreCase)) ImportDtxProject(dialog.FileName);
            else if (IsProjectPath(dialog.FileName)) OpenProject(dialog.FileName);
            else if (IsGameXmlPath(dialog.FileName)) OpenGameXmlPath(dialog.FileName);
            else if (ConfirmClose()) LoadPath(dialog.FileName);
        }

        void LoadPath(string path)
        {
            if (TryOpenHookPackage(path)) return;
            if (String.Equals(Path.GetExtension(path), ".dtx", StringComparison.OrdinalIgnoreCase))
            {
                var dtx = DtxImport.Read(path);
                ApplyDtx(dtx, 0, dtx.SuggestedDifficulty);
                return;
            }
            var documents = ReadPath(path);
            if (new[] { ".sq2", ".sq3", ".ifs" }.Contains(Path.GetExtension(path).ToLowerInvariant()))
            {
                OpenEditProject(documents, path);
                return;
            }
            SetDocuments(documents);
            Status("已载入 " + Path.GetFileName(path));
        }

        void OpenDtx()
        {
            ImportDtxProject(false);
        }

        static bool IsDtxZip(string path) { return Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase); }

        void OpenDtxPath(string path)
        {
            if (!IsDtxZip(path)) { ConfigureDtx(DtxImport.Read(path)); return; }
            if (!ConfirmClose()) return;
            RunCustomWork("正在导入 ZIP 内的全部难度…", () =>
            {
                var archive = new DtxZip(path);
                try
                {
                    var songs = archive.Songs();
                    int song = window.Dispatcher.Invoke(() => SelectDtxSong(songs));
                    if (song < 0) return Tuple.Create("已取消导入。", (string)null);
                    var result = archive.Convert(songs[song]);
                    archive.CloseArchive();
                    var warnings = result.DtxInputs.SelectMany(d => d.AudioFailures).Distinct().ToArray();
                    int count = result.Sequence.Blocks.Count(b => b.Editable);
                    window.Dispatcher.Invoke(() =>
                    {
                        SetDocuments(new[] { result });
                        importedDtxZip = archive;
                    });
                    archive = null;
                    return Tuple.Create("已导入「" + result.DtxSource.Title + "」的 " + count + " 张谱面 · " + result.Name +
                        (warnings.Length == 0 ? "" : " · 有音频未载入"), String.Join(Environment.NewLine, warnings));
                }
                finally { if (archive != null) archive.Dispose(); }
            });
        }

        void ConfigureDtx(DtxImport dtx)
        {
            var dialog = new Window { Owner = window, Title = "导入 DTX", SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var panel = new StackPanel { Margin = new Thickness(18), Width = 315 };
            panel.Children.Add(CustomLocalization.PreserveData(new TextBlock { Text = dtx.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }));
            panel.Children.Add(new TextBlock { Text = String.Join(" / ", dtx.Parts.Select(part => InstrumentNames[part])), Margin = new Thickness(0, 4, 0, 7) });
            var id = new TextBox { Text = "0" };
            var level = new ComboBox { ItemsSource = SequenceBlock.DifficultyNames, SelectedIndex = dtx.SuggestedDifficulty };
            AddField(panel, "曲号", id);
            AddField(panel, "导入难度", level);
            var folder = new TextBox { IsReadOnly = true, ToolTip = "留空时按 DTX 内的 PATH_WAV 和文件所在目录查找音频" };
            var browse = new Button { Content = "选择目录…", Margin = new Thickness(5, 0, 0, 0) };
            var folders = new DockPanel();
            DockPanel.SetDock(browse, Dock.Right);
            folders.Children.Add(browse);
            folders.Children.Add(folder);
            panel.Children.Add(new TextBlock { Text = "音频目录（可选）", Margin = new Thickness(0, 6, 0, 3) });
            panel.Children.Add(folders);
            browse.Click += (s, e) =>
            {
                string selected = CustomFolderPicker.Choose(dialog, "选择 DTX 音频所在目录",
                    String.IsNullOrWhiteSpace(folder.Text) ? Path.GetDirectoryName(dtx.Member) : folder.Text);
                if (selected != null) folder.Text = selected;
            };
            var accept = new Button { Content = "导入为 SQ3", IsDefault = true, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(7) };
            panel.Children.Add(accept);
            var status = new TextBlock { Margin = new Thickness(0, 6, 0, 0) };
            panel.Children.Add(status);
            uint musicId = 0;
            accept.Click += (s, e) =>
            {
                if (!UInt32.TryParse(id.Text, out musicId) || musicId > 9999)
                { status.Text = "请输入 0–9999 的曲号。"; return; }
                dialog.DialogResult = true;
            };
            dialog.Content = panel;
            if (CustomLocalization.ShowWindow(dialog) == true && ConfirmClose()) ApplyDtx(dtx, musicId, level.SelectedIndex, folder.Text);
        }

        void ApplyDtx(DtxImport dtx, uint musicId, int level, string audioFolder = null)
        {
            var docs = dtx.Convert(musicId, level, audioFolder);
            SetDocuments(docs);
            Status("已导入「" + dtx.Title + "」为 " + String.Join(" / ", docs.Select(d => d.Name)) +
                (dtx.SkippedSounds == 0 ? "" : "。" + dtx.SkippedSounds + " 个音频 ID 未载入，悬停查看明细") +
                (dtx.ApproximateMeter ? "。部分小节拍号已近似转换，时间位置保留" : "") + "。");
            if (dtx.SkippedSounds != 0)
                Element<TextBlock>("status").ToolTip = String.Join(Environment.NewLine, dtx.AudioFailures.Take(20));
        }

        void EditMusicId()
        {
            if (project != null) { ProjectProperties(); return; }
            var dialog = new Window { Owner = window, Title = "修改曲号", SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var panel = new StackPanel { Margin = new Thickness(18), Width = 270 };
            var field = new TextBox { Text = doc.Sequence.MusicId.ToString("0000") };
            AddField(panel, "曲号（0–9999）", field);
            var apply = new Button { Content = "应用曲号", IsDefault = true, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(7) };
            panel.Children.Add(apply);
            uint id = 0;
            apply.Click += (s, e) =>
            {
                if (!UInt32.TryParse(field.Text, out id) || id > 9999) { field.SelectAll(); field.Focus(); return; }
                dialog.DialogResult = true;
            };
            dialog.Content = panel;
            dialog.Loaded += (s, e) => { field.Focus(); field.SelectAll(); };
            if (CustomLocalization.ShowWindow(dialog) == true) ChangeMusicId(id);
        }

        void ChangeMusicId(uint id)
        {
            uint previous = doc.Sequence.MusicId;
            if (previous == id) return;
            var files = ((Document[])Box("documents").ItemsSource).Where(d => d.Sequence.MusicId == previous).ToArray();
            var old = files.Select(d => d.Sequence).ToArray();
            var edit = new Edit { Owner = doc, MusicFiles = files, OldMusic = old, NewMusic = old.Select(sequence => sequence.WithMusicId(id)).ToArray() };
            Remember(edit);
            ApplyMusicEdit(edit, true);
            Status("曲号已从 " + previous.ToString("0000") + " 改为 " + id.ToString("0000") + "。");
        }

        void ApplyMusicEdit(Edit edit, bool forward)
        {
            var sequences = forward ? edit.NewMusic : edit.OldMusic;
            for (int i = 0; i < sequences.Length; i++) edit.MusicFiles[i].Sequence = sequences[i];
            var combo = Box("documents");
            binding = true;
            combo.Items.Refresh();
            combo.SelectedItem = doc;
            binding = false;
            Refresh();
        }

        internal static Document[] ReadPath(string path)
        {
            if (new[] { ".dsq", ".gsq" }.Contains(Path.GetExtension(path).ToLowerInvariant()))
            {
                string format = CustomLegacy.Detect(path);
                if (format == null) throw new InvalidDataException("请用 CLI 的 --input-format 指定无文件头的旧谱格式。");
                return new[] { CustomLegacy.Read(path, format, -1, 3, 0, 120) };
            }
            if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
                return new[] { MakeDocument(CustomCharts.ReadJson(path), Path.GetFileName(path), path) };
            if (!path.EndsWith(".ifs", StringComparison.OrdinalIgnoreCase))
            {
                var sequence = Sequence.Read(Modern.Asset.Loose(path).Read());
                var document = MakeDocument(sequence, Path.GetFileName(path), path);
                string id = sequence.MusicId.ToString("0000");
                string folder = Path.GetDirectoryName(path);
                document.BaseBacking = ReadNearby(folder, "bgm" + id + "___k_xg.bin", "bgm" + id + "___k.bin");
                document.Backing = chart => ReadNearby(folder, "bgm" + id + BackingSuffix(chart) + "_xg.bin",
                    "bgm" + id + BackingSuffix(chart) + ".bin", "bgm" + id + "___k.bin");
                document.LooseBankPath = chart => Path.Combine(folder, "spu" + id + (chart.Strings ? "g.va3" : "d.va3"));
                document.Bank = chart =>
                {
                    string bankPath = document.LooseBankPath(chart);
                    return File.Exists(bankPath) ? (Func<byte[]>)Modern.Asset.Loose(bankPath).Read : null;
                };
                return WithNearbyPhrases(new[] { document }, path);
            }
            var dir = Path.GetDirectoryName(path);
            var name = Path.GetFileNameWithoutExtension(path);
            string code = name.Split('_')[0];
            string main = Path.Combine(dir, code + "_seq.ifs"), split = Path.Combine(dir, code + "_seq-p0.ifs");
            var paths = new List<string> { path };
            if (String.Equals(path, main, StringComparison.OrdinalIgnoreCase) && File.Exists(split)) paths.Add(split);
            if (String.Equals(path, split, StringComparison.OrdinalIgnoreCase) && File.Exists(main)) paths.Insert(0, main);
            var assets = new Dictionary<string, Modern.Asset>(StringComparer.OrdinalIgnoreCase);
            var banks = new Dictionary<string, Modern.Asset>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in paths)
                foreach (var asset in Modern.Ifs.Members(file))
                {
                    string leaf = Path.GetFileName(asset.Name);
                    if (asset.Name.EndsWith(".sq3", StringComparison.OrdinalIgnoreCase))
                        assets[leaf] = asset;
                    if (asset.Name.EndsWith(".va3", StringComparison.OrdinalIgnoreCase) && !banks.ContainsKey(leaf))
                        banks.Add(leaf, asset);
                }
            string bgm = Path.Combine(dir, code + "_bgm.ifs");
            var sound = File.Exists(bgm) && !Modern.Ifs.Placeholder(bgm) ? Modern.Ifs.Members(bgm) : new List<Modern.Asset>();
            string songId = code.TrimStart('m');
            var defaults = new DirectoryInfo(dir);
            Func<byte[]> readDefaults = null;
            while (defaults != null)
            {
                readDefaults = ReadNearby(Path.Combine(defaults.FullName, "product", "music", "system"), "dmxg_dflt.va3");
                if (readDefaults != null) break;
                defaults = defaults.Parent;
            }
            var documents = assets.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(pair =>
            {
                var document = MakeDocument(Sequence.Read(pair.Value.Read()), pair.Key, pair.Value.Source, chart =>
                {
                    string prefix = "bgm" + songId;
                    var backing = sound.FirstOrDefault(a => Path.GetFileName(a.Name).StartsWith(prefix + BackingSuffix(chart), StringComparison.OrdinalIgnoreCase))
                        ?? sound.FirstOrDefault(a => Path.GetFileName(a.Name).StartsWith(prefix + "___k", StringComparison.OrdinalIgnoreCase));
                    return backing == null ? null : (Func<byte[]>)backing.Read;
                });
                document.Bank = chart =>
                {
                    Modern.Asset bank;
                    return banks.TryGetValue("spu" + songId + (chart.Strings ? "g.va3" : "d.va3"), out bank)
                        ? (Func<byte[]>)bank.Read : null;
                };
                document.DrumDefaults = readDefaults;
                document.ArchivePath = path;
                var baseAudio = sound.FirstOrDefault(a => Path.GetFileName(a.Name).StartsWith("bgm" + songId + "___k", StringComparison.OrdinalIgnoreCase));
                document.BaseBacking = baseAudio == null ? null : (Func<byte[]>)baseAudio.Read;
                return document;
            }).ToArray();
            return WithNearbyPhrases(documents, path);
        }

        static Document[] WithNearbyPhrases(Document[] docs, string source)
        {
            var modern = docs.Where(document => document.Sequence.Modern).ToArray();
            if (modern.Length == 0) return docs;
            string path = PhraseTable.FindNearby(source);
            if (path == null) return docs;
            try
            {
                var table = new PhraseTable(path);
                foreach (var document in modern) SetPhrases(document, table, table.ForSong(document.Sequence.MusicId));
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is XmlException || error is InvalidDataException || error is UnauthorizedAccessException)) throw;
                foreach (var document in modern)
                    if (document.PhrasePath == null) document.PhraseError = error.Message;
            }
            return docs;
        }

        static void SetPhrases(Document document, PhraseTable table, PhraseSection[] phrases)
        {
            document.PhrasePath = table.Path;
            document.Phrases = phrases;
            document.PhraseError = null;
        }

        void TogglePhrasePanel()
        {
            phrasePanelOpen = Element<Border>("phrasePanel").Visibility != Visibility.Visible;
            ApplyPhrasePanelVisibility();
            if (phrasePanelOpen.Value && currentPhrase > 0)
                ((Button)PhraseRows.Children[currentPhrase - 1]).BringIntoView();
        }

        StackPanel PhraseRows { get { return Element<StackPanel>("phraseRows"); } }

        void ApplyPhrasePanelVisibility()
        {
            bool open = chart != null && chart.Modern && (phrasePanelOpen ?? (doc.Phrases.Length != 0 || doc.PhraseError != null));
            Element<Border>("phrasePanel").Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Button("phrase").ToolTip = open ? "收起 Phrase 段落导航" : "展开 Phrase 段落导航";
        }

        void RefreshPhrasePanel()
        {
            bool modernChart = chart != null && chart.Modern;
            timeline.Phrases = modernChart ? doc.Phrases : PhraseTable.Empty;
            Button("phrase").Visibility = modernChart ? Visibility.Visible : Visibility.Collapsed;
            Button("phraseEdit").Visibility = project == null ? Visibility.Collapsed : Visibility.Visible;
            ApplyPhrasePanelVisibility();
            PhraseRows.Children.Clear();
            currentPhrase = -1;
            if (!modernChart) return;
            bool available = doc.Phrases.Length != 0;
            Text("phraseCount", available ? doc.Phrases.Length + " 段" : "");
            Text("phraseHint", available ? "点击段落跳到段首" : doc.PhraseError ?? (doc.PhrasePath == null
                ? "可加载游戏的 phrase_address_list.xml。"
                : "当前曲号在这张表里没有段落。"));
            var source = Element<TextBlock>("phraseSource");
            source.Text = doc.PhrasePath == null ? "" : Path.GetFileName(doc.PhrasePath);
            source.ToolTip = doc.PhrasePath;
            source.Visibility = doc.PhrasePath == null ? Visibility.Collapsed : Visibility.Visible;
            Button("phraseLoad").Content = doc.PhrasePath == null ? "载入 XML" : "更换 XML";
            Element<UniformGrid>("phraseNav").Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            var style = (Style)window.FindResource("PhraseRow");
            foreach (var item in doc.Phrases)
            {
                string code = "P" + item.Number.ToString("00");
                string time = Timeline.TimeText(item.Seconds, true);
                var content = new DockPanel { LastChildFill = true };
                var stamp = new TextBlock { Text = time, FontFamily = CustomLocalization.UiFont, TextAlignment = TextAlignment.Right };
                DockPanel.SetDock(stamp, Dock.Right);
                content.Children.Add(stamp);
                content.Children.Add(new TextBlock { Text = code + " · " + CustomPhraseTypes.Name(item.Type), FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis });
                var row = new Button { Style = style, Content = content, ToolTip = item.ToString() };
                AutomationProperties.SetName(row, code + "，" + CustomPhraseTypes.Display(item.Type) + "，段首 " + time);
                row.Click += (s, e) => Try(() => JumpPhrase(item.Number));
                PhraseRows.Children.Add(row);
            }
        }

        void JumpPhrase(int number)
        {
            if (number >= 1 && number <= doc.Phrases.Length)
                Seek(doc.Phrases[number - 1].Seconds);
        }

        void UpdatePhraseCursor()
        {
            int phrase = PhraseTable.CurrentNumber(timeline.Phrases, playhead);
            if (currentPhrase == phrase) return;
            var rows = PhraseRows.Children;
            if (currentPhrase > 0) ((Button)rows[currentPhrase - 1]).Tag = null;
            currentPhrase = phrase;
            if (phrase > 0)
            {
                var active = (Button)rows[phrase - 1];
                active.Tag = "Current";
                if (!Element<ScrollViewer>("phraseScroll").IsMouseOver && Element<Border>("phrasePanel").IsVisible)
                    active.BringIntoView();
            }
            var total = timeline.Phrases.Length;
            Button("phrasePrevious").IsEnabled = phrase > 1;
            Button("phraseNext").IsEnabled = phrase < total;
            Button("phrase").Content = total == 0 ? "Phrase" : phrase == 0 ? "Phrase · " + total + " 段" :
                "Phrase " + phrase.ToString("00") + " / " + total.ToString("00");
        }

        void ChoosePhraseTable()
        {
            var open = new OpenFileDialog { Filter = "Phrase XML 表|*.xml", FileName = PhraseTable.FileName,
                InitialDirectory = doc.PhrasePath == null ? "" : Path.GetDirectoryName(doc.PhrasePath) };
            if (CustomLocalization.ShowFileDialog(open, window) == true) LoadPhraseTable(open.FileName);
        }

        void LoadPhraseTable(string path)
        {
            var table = new PhraseTable(path);
            var matching = table.ForSong(doc.Sequence.MusicId);
            if (matching.Length == 0)
                throw new InvalidDataException("该 XML 没有曲号 " + doc.Sequence.MusicId.ToString("0000") + " 的 Phrase 段落。");
            if (project != null)
            {
                var segments = matching.Select(p => new ProjectPhrase { Milliseconds = p.Milliseconds, Type = p.Type }).ToArray();
                CustomProject.ValidatePhrases(segments);
                project.Settings.Phrases = segments;
                project.Settings.PhraseConfirmed = false;
            }
            foreach (var other in (Document[])Box("documents").ItemsSource)
                if (other.Sequence.Modern && other.Sequence.MusicId == doc.Sequence.MusicId) SetPhrases(other, table, matching);
            phrasePanelOpen = true;
            RefreshPhrasePanel();
            RenderPlayhead();
            Status("已载入 " + matching.Length + " 个 Phrase 段落。");
        }

        static string BackingSuffix(SequenceBlock chart)
        { return chart.Part == 0 ? "_gbk" : chart.Part == 2 ? "d__k" : "d_bk"; }

        static Func<byte[]> ReadNearby(string folder, params string[] names)
        {
            var path = names.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
            return path == null ? null : (Func<byte[]>)Modern.Asset.Loose(path).Read;
        }

        static Classic.Asset ClassicBacking(Classic.Song song, SequenceBlock chart)
        {
            var match = song.Tracks.FirstOrDefault(t => !t.IsSession && t.Parts != null &&
                t.Parts.Any(p => p.Instrument == Math.Min(2, chart.Part == 3 ? 1 : chart.Part)));
            return match == null ? null : match.Bgm;
        }
        internal static Document[] ReadClassic(Classic.Song song)
        {
            return song.Tracks.Where(t => t.Parts != null).SelectMany(t => t.Parts)
                .Select(p => p.Chart).GroupBy(a => a.Name).OrderBy(g => g.Key).Select(g =>
                {
                    var asset = g.First();
                    var result = MakeDocument(Sequence.Read(asset.Read()), Path.GetFileName(asset.Name), asset.Path,
                        chart => { var bgm = ClassicBacking(song, chart); return bgm == null ? null : (Func<byte[]>)bgm.Read; });
                    var bank = song.Tracks.Where(t => t.Parts != null).SelectMany(t => t.Parts).First(p => p.Chart.Name == asset.Name).Bank;
                    result.Bank = chart => bank == null ? null : (Func<byte[]>)bank.Read;
                    result.LooseBankPath = chart => bank == null ? null : bank.Path;
                    return result;
                }).ToArray();
        }
        void OpenLibrary()
        {
            var dialog = new Window { Owner = window, Title = "Shared 曲库 · GFDM V4–V8", Width = 570, Height = 545,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var panel = new DockPanel { Margin = new Thickness(15) };
            var pathRow = new DockPanel();
            var choose = new Button { Content = "选择 Shared / data", Padding = new Thickness(7), Margin = new Thickness(0, 0, 7, 0) };
            var path = new TextBox { IsReadOnly = true };
            pathRow.Children.Add(choose); pathRow.Children.Add(path);
            var version = new ComboBox { Margin = new Thickness(0, 8, 0, 4) };
            var search = new TextBox { Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(6),
                ToolTip = "按曲名或曲号搜索" };
            var hint = new TextBlock { Text = "搜索曲名或曲号", Margin = new Thickness(0, 5, 0, 0) };
            var list = new ListBox();
            var open = new Button { Content = "打开所选歌曲", Padding = new Thickness(8),
                Margin = new Thickness(0, 7, 0, 0), IsDefault = true };
            var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 2) };
            foreach (var element in new UIElement[] { pathRow, version, hint, search })
            { DockPanel.SetDock(element, Dock.Top); panel.Children.Add(element); }
            DockPanel.SetDock(open, Dock.Bottom); panel.Children.Add(open);
            DockPanel.SetDock(feedback, Dock.Bottom); panel.Children.Add(feedback);
            panel.Children.Add(list);
            Classic.Catalog catalog = null;
            var rows = new Dictionary<string, Classic.Song>();
            Action filter = () =>
            {
                string query = search.Text.Trim();
                rows.Clear();
                if (catalog != null)
                    foreach (var song in catalog.Songs.Where(s => s.Tracks.Any(t => t.Parts != null)))
                    {
                        string label = song.Id + "   " + song.Title;
                        if (label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) rows[label] = song;
                    }
                list.ItemsSource = rows.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
                if (list.Items.Count > 0) list.SelectedIndex = 0;
                open.IsEnabled = list.Items.Count > 0;
                feedback.Text = rows.Count + " 首";
            };
            search.TextChanged += (s, e) => filter();
            version.SelectionChanged += (s, e) =>
            {
                catalog = null;
                filter();
                if (version.SelectedItem == null) return;
                try { catalog = new Classic.Catalog(path.Text, (int)version.SelectedItem); filter(); }
                catch (Exception error) { feedback.Text = error.Message; }
            };
            Action<string> load = dir =>
            {
                string root = Classic.Catalog.DataDirectory(dir);
                if (root == null) { feedback.Text = "没有找到 _loose/objects。"; return; }
                catalogPath = path.Text = root;
                version.ItemsSource = Classic.Catalog.Versions(root).Reverse().ToArray();
                version.SelectedIndex = version.Items.Count > 0 ? 0 : -1;
                if (version.Items.Count == 0) feedback.Text = "没有找到 V4–V8 清单。";
            };
            choose.Click += (s, e) =>
            {
                string selected = CustomFolderPicker.Choose(dialog, "选择 GFDM 的 Shared 或 data 目录", path.Text);
                if (selected != null) load(selected);
            };
            Document[] docs = null;
            Action submit = () =>
            {
                if (list.SelectedItem == null) return;
                try
                {
                    docs = ReadClassic(rows[(string)list.SelectedItem]);
                    dialog.DialogResult = true;
                }
                catch (Exception error) { feedback.Text = error.Message; }
            };
            open.Click += (s, e) => submit();
            list.MouseDoubleClick += (s, e) => submit();
            dialog.Content = panel;
            string nearby = catalogPath ?? Classic.Catalog.DataDirectory(AppDomain.CurrentDomain.BaseDirectory)
                ?? Classic.Catalog.DataDirectory(Environment.CurrentDirectory);
            if (nearby != null) load(nearby);
            else open.IsEnabled = false;
            if (CustomLocalization.ShowWindow(dialog) == true && ConfirmClose()) { SetDocuments(docs); Status("已从 Shared 曲库载入谱面。"); }
        }

        void Save()
        {
            if (project != null) { SaveProject(); return; }
            SaveChartFile();
        }

        void SaveChartFile()
        {
            var dialog = new SaveFileDialog { FileName = doc.Source == null ? doc.DisplayName : Path.GetFileNameWithoutExtension(doc.DisplayName) + "-edited" + doc.Sequence.Extension,
                Filter = (doc.Sequence.Modern ? "SQ3 谱面|*.sq3" : "SQ2 谱面|*.sq2"), AddExtension = true,
                DefaultExt = doc.Sequence.Extension, OverwritePrompt = true };
            if (lastExport != null) dialog.InitialDirectory = lastExport;
            if (CustomLocalization.ShowFileDialog(dialog, window) != true) return;
            Export(doc, dialog.FileName);
            lastExport = Path.GetDirectoryName(dialog.FileName);
            if (project == null) doc.MarkSaved();
            Refresh();
            Status("已导出 " + dialog.FileName);
        }

        internal static void Export(Document document, string path)
        {
            if (!String.Equals(Path.GetExtension(path), document.Sequence.Extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请使用 " + document.Sequence.Extension + " 扩展名。");
            if (document.Source != null && String.Equals(document.Source, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择另一个文件名，保留导入源文件。");
            byte[] bytes = document.Sequence.Encode();
            Sequence.Read(bytes);
            WriteFileAtomically(path, bytes);
        }

        internal static void WriteFileAtomically(string path, byte[] bytes)
        {
            string staging = Path.Combine(Path.GetDirectoryName(path), "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { output.Write(bytes, 0, bytes.Length); output.Flush(true); }
                if (File.Exists(path)) File.Replace(staging, path, null);
                else File.Move(staging, path);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }

        void Select(Event note)
        {
            selection = timeline.Selected = note;
            Element<StackPanel>("fields").IsEnabled = note != null;
            if (chart == null)
            {
                Text("noteHeading", "请先新增难度。");
                foreach (string name in new[] { "tick", "volume", "duration", "hold" }) Field(name).Clear();
                ShowNoteSound(null);
                Box("lane").ItemsSource = Box("wail").ItemsSource = null;
                Check("automatic").IsChecked = false;
                timeline.InvalidateVisual();
                return;
            }
            bool strings = chart.Strings;
            Element<StackPanel>("wailFields").Visibility = strings ? Visibility.Visible : Visibility.Collapsed;
            Element<StackPanel>("holdFields").Visibility = chart.Modern && strings ? Visibility.Visible : Visibility.Collapsed;
            Text("noteHeading", note == null ? "选择轨道上的音符。" :
                (chart.Auto(note) ? "自动音色" : Timeline.LaneName(chart, chart.Lane(note))) + "  ·  " + Timeline.TimeText((double)note.Tick / chart.Rate, true));
            int[] options = LaneOptions();
            if (note != null && !options.Contains(chart.Lane(note))) options = options.Concat(new[] { chart.Lane(note) }).ToArray();
            Box("lane").ItemsSource = options.Select(i => new LaneChoice { Number = i, Label = Timeline.LaneName(chart, i) }).ToArray();
            Box("lane").SelectedIndex = note == null ? -1 : Array.IndexOf(options, chart.Lane(note));
            Field("tick").Text = note == null ? "" : note.Tick.ToString();
            ShowNoteSound(note);
            Field("volume").Text = note == null ? "" : chart.Volume(note).ToString();
            Field("duration").Text = note == null ? "" : chart.Length(note).ToString();
            Field("hold").Text = note == null ? "" : chart.Hold(note).ToString();
            Check("automatic").IsChecked = note != null && chart.Auto(note);
            var existingWail = note == null ? WailDirection.None : chart.Wailing(note);
            int count = chart.Modern ? 4 : 2;
            var choices = new[] { "无", chart.Modern ? "向上" : "开启", "向下",
                chart.XgWailing ? "向前" : "向前（轨头预览）", "保留原始方向" };
            Box("wail").ItemsSource = choices.Take(existingWail == WailDirection.Unknown ? choices.Length : count).ToArray();
            Box("wail").SelectedIndex = (int)existingWail;
            timeline.InvalidateVisual();
        }
        int[] LaneOptions()
        {
            return chart.Strings ? chart.Modern ? Enumerable.Range(0, 32).ToArray() :
                new[] { 16, 1, 2, 4, 3, 5, 6, 7 } : Enumerable.Range(0, chart.Modern ? 9 : 6).ToArray();
        }
        uint Number(string field, string label, uint max = UInt32.MaxValue)
        {
            uint value;
            if (!UInt32.TryParse(Field(field).Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) || value > max)
                throw new InvalidDataException(label + "需要是 0–" + max + " 的整数。");
            return value;
        }
        void Apply()
        {
            if (selection == null) return;
            var lane = (LaneChoice)Box("lane").SelectedItem;
            bool automatic = Check("automatic").IsChecked == true;
            if (!automatic && (lane == null || !LaneOptions().Contains(lane.Number)) &&
                (lane == null || lane.Number != chart.Lane(selection) || chart.Auto(selection)))
                throw new InvalidDataException("请选择有效的演奏轨道。");
            Event note = chart.Edit(selection, Number("tick", "位置"), lane == null ? chart.Lane(selection) : lane.Number, automatic,
                SoundId(), (byte)Number("volume", "音量", chart.Modern ? 127u : 255u), Number("duration", "发声时限"),
                chart.Modern && chart.Strings ? Number("hold", "长按时长") : 0,
                (WailDirection)Math.Max(0, Box("wail").SelectedIndex), beats);
            Commit(selection, note, "已应用音符属性。");
        }
        void Move(Event note, uint at, int lane, bool automatic)
        {
            if (chart.Auto(note) != automatic) at = chart.ClampTick(at, automatic);
            Event edited = chart.Edit(note, at, lane, automatic, chart.Sound(note), chart.Volume(note),
                chart.Length(note), chart.Hold(note), chart.Wailing(note), beats, timeline.Snap);
            Commit(note, edited, "已移动音符。");
        }
        void ResizeHold(Event note, uint hold)
        {
            var edited = chart.Edit(note, note.Tick, chart.Lane(note), false, chart.Sound(note), chart.Volume(note),
                chart.Length(note), hold, chart.Wailing(note), beats);
            Commit(note, edited, hold == 0 ? "已取消 HOLD。" : "已设置 HOLD。");
        }
        void Place(NotePlacement placement)
        {
            uint at = placement.Tick;
            bool automatic = placement.Automatic;
            if (chart.ClampTick(at, automatic) != at)
                throw new InvalidDataException("此位置超出演奏区间。");
            var matching = chart.Strings && !automatic && placement.Merge
                ? chart.Events.FirstOrDefault(e => chart.IsNote(e) && !chart.Auto(e) && e.Tick == at) : null;
            if (matching != null)
            {
                int lane = placement.Lanes[0];
                int merged = chart.IsOpen(lane) || chart.IsOpen(chart.Lane(matching)) ? lane : chart.Lane(matching) | lane;
                uint hold = placement.Hold == 0 ? chart.Hold(matching) : placement.Hold;
                var edited = chart.Edit(matching, at, merged, false, chart.Sound(matching), chart.Volume(matching),
                    chart.Length(matching), hold, chart.Wailing(matching), beats, timeline.Snap);
                Commit(matching, edited, placement.Hold > 0 ? "已设置 HOLD。" : "已合并同时押。");
                return;
            }
            var lanes = placement.Lanes;
            if (!chart.Strings && !automatic)
            {
                var occupied = chart.Events.Where(e => e.Tick == at && chart.IsNote(e) && !chart.Auto(e)).ToArray();
                var free = lanes.Where(lane => !occupied.Any(note => chart.Lane(note) == lane)).ToArray();
                if (free.Length == 0) { Select(occupied.First(note => lanes.Contains(chart.Lane(note)))); return; }
                lanes = free;
            }
            uint? sound = soundIdEntered ? (uint?)SoundId() : null;
            var notes = lanes.Select(lane => NewNote(at, lane, automatic, placement.Hold, sound)).ToArray();
            string message = placement.Hold > 0 ? "已置入 HOLD。" : notes.Length > 1 ? "已置入 " + notes.Length + " 个同时押音符。" : "已置入音符。";
            if (notes.Length == 1) Commit(null, notes[0], message);
            else CommitEvents(chart.InsertNotes(notes), selection, notes[0], message);
        }

        Event NewNote(uint at, int lane, bool automatic, uint hold, uint? sound)
        {
            Event sameLane = chart.Events.Where(e => chart.IsNote(e) && chart.Auto(e) == automatic && chart.Lane(e) == lane)
                .OrderBy(e => Math.Abs((double)e.Tick - at)).FirstOrDefault();
            uint id = sound ?? (sameLane == null ? (selection == null ? 0 : chart.Sound(selection)) : chart.Sound(sameLane));
            uint length = chart.Strings ? sameLane == null ? 64u : chart.Length(sameLane) : 0;
            return chart.Edit(null, at, lane, automatic, id, 127, length, hold, WailDirection.None, beats, timeline.Snap);
        }

        void MakeOpen(Event note)
        {
            var open = chart.Edit(note, note.Tick, chart.OpenLane, false, chart.Sound(note), chart.Volume(note),
                chart.Length(note), chart.Hold(note), chart.Wailing(note), beats);
            Commit(note, open, "已转换为 OPEN（全松键）。");
        }

        void CycleWailing(Event note)
        {
            if (note == null) { Status("请点击与 GF／贝斯音符对齐的 Wailing 轨道位置。"); return; }
            var current = chart.Wailing(note);
            WailDirection next;
            if (current == WailDirection.None || current == WailDirection.Unknown) next = WailDirection.Up;
            else if (current == WailDirection.Up && chart.Modern) next = WailDirection.Down;
            else if (current == WailDirection.Down && chart.XgWailing) next = WailDirection.Front;
            else next = WailDirection.None;
            var edited = chart.Edit(note, note.Tick, chart.Lane(note), false, chart.Sound(note), chart.Volume(note),
                chart.Length(note), chart.Hold(note), next, beats);
            string name = new[] { "无", "上", "下", "前" }[(int)next];
            Commit(note, edited, "Wailing 已切换为「" + name + "」。");
        }
        void Delete() { if (selection != null) Commit(selection, null, "已删除音符。"); }
        void Duplicate()
        {
            if (selection == null) return;
            uint at = beats.Snap(playhead * chart.Rate, timeline.Snap);
            if (chart.ClampTick(at, chart.Auto(selection)) != at) throw new InvalidDataException("播放头超出演奏区间。");
            var copy = chart.Edit(selection, at, chart.Lane(selection), chart.Auto(selection), chart.Sound(selection),
                chart.Volume(selection), chart.Length(selection), chart.Hold(selection), chart.Wailing(selection), beats, timeline.Snap);
            Commit(null, copy, "已在播放头位置复制音符。");
        }
        void Commit(Event before, Event after, string message)
        {
            if (before != null && after != null && before.Bytes.SequenceEqual(after.Bytes))
            { Select(before); Status("音符属性没有变化。"); return; }
            CommitEvents(chart.Replace(before, after), before, after, message);
        }
        void CommitEvents(Event[] events, Event before, Event after, string message)
        {
            InvalidatePreview();
            var edit = new Edit { Owner = doc, Chart = chart, Before = chart.Events, After = events, OldNote = before, NewNote = after };
            chart.Events = edit.After;
            Remember(edit);
            Select(after);
            Refresh();
            Status(message);
        }
        void Remember(Edit edit)
        {
            undo.Add(edit);
            if (undo.Count > 150) undo.RemoveAt(0);
            redo.Clear();
        }
        void History(bool forward)
        {
            var from = forward ? redo : undo;
            if (from.Count == 0) return;
            timeline.CancelPointer();
            InvalidatePreview();
            var edit = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            (forward ? undo : redo).Add(edit);
            if (edit.MusicFiles != null) ApplyMusicEdit(edit, forward);
            else if (edit.VolumeCharts != null) ApplyTrackVolumeEdit(edit, forward);
            else if (edit.NextSequence != null)
            {
                edit.Owner.Sequence = forward ? edit.NextSequence : edit.PreviousSequence;
                if (doc != edit.Owner) Box("documents").SelectedItem = edit.Owner;
                RefreshCharts(forward ? edit.Chart : edit.PreviousChart, true);
            }
            else
            {
                edit.Chart.Events = forward ? edit.After : edit.Before;
                if (doc != edit.Owner) Box("documents").SelectedItem = edit.Owner;
                if (chart != edit.Chart) Box("charts").SelectedItem = edit.Chart;
                Select(forward ? edit.NewNote : edit.OldNote);
                Refresh();
            }
            Status(forward ? "已重做。" : "已撤销。");
        }
        void ShowAutoNotes(bool visible)
        {
            timeline.ShowAutoNotes = visible;
            timeline.InvalidateVisual();
        }

        void SetSpeedOptions()
        {
            var speeds = ScrollSpeed.Choices(chart.Modern);
            timeline.GameSpeed = chart.Modern ? modernSpeed : classicSpeed;
            timeline.GameScrollCoefficient = speedFrom = speedTo = ScrollSpeed.Coefficient(chart.Modern, chart.Strings, timeline.GameSpeed);
            changingSpeed = true;
            try
            {
                Box("speed").ItemsSource = speeds.Select(ScrollSpeed.Label).ToArray();
                Box("speed").SelectedIndex = speeds.ToList().IndexOf(timeline.GameSpeed);
            }
            finally { changingSpeed = false; }
        }

        void ChangeSpeed()
        {
            if (changingSpeed || chart == null || Box("speed").SelectedIndex < 0) return;
            double multiplier = ScrollSpeed.Choices(chart.Modern)[Box("speed").SelectedIndex];
            if (chart.Modern) modernSpeed = multiplier; else classicSpeed = multiplier;
            timeline.GameSpeed = multiplier;
            timeline.UseGameSpeed = true;
            speedTo = ScrollSpeed.Coefficient(chart.Modern, chart.Strings, multiplier);
            speedFrom = playing ? timeline.GameScrollCoefficient : speedTo;
            speedStarted = clock.Elapsed.TotalSeconds;
            if (!playing) timeline.GameScrollCoefficient = speedTo;
            UpdateScroll();
            timeline.InvalidateVisual();
        }

        void Tool(bool add, bool open = false)
        {
            timeline.CancelPointer();
            timeline.AddMode = add;
            timeline.PlaceOpen = open;
            timeline.Cursor = add ? Cursors.Cross : Cursors.Arrow;
            Button("addTool").BorderBrush = add && !open ? Brushes.MediumTurquoise : (Brush)new BrushConverter().ConvertFromString("#354253");
            Button("addOpen").BorderBrush = open ? Brushes.MediumTurquoise : (Brush)new BrushConverter().ConvertFromString("#354253");
            Button("selectTool").BorderBrush = !add ? Brushes.MediumTurquoise : (Brush)new BrushConverter().ConvertFromString("#354253");
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (control && e.Key == Key.S) { Try(Save); e.Handled = true; return; }
            if (control && e.Key == Key.O) { Try(OpenFile); e.Handled = true; return; }
            if (control && e.Key == Key.N) { Try(NewBlankProject); e.Handled = true; return; }
            if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBoxItem ||
                (Box("lane").IsDropDownOpen || Box("wail").IsDropDownOpen || Box("wailRules").IsDropDownOpen ||
                 Box("snap").IsDropDownOpen || Box("zoom").IsDropDownOpen ||
                 Box("speed").IsDropDownOpen ||
                 Box("charts").IsDropDownOpen || Box("documents").IsDropDownOpen)) return;
            if (control && e.Key == Key.Z) History((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            else if (control && e.Key == Key.Y) History(true);
            else if (chart == null) return;
            else if (e.Key == Key.Escape) timeline.CancelPointer();
            else if (e.Key == Key.Space && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                ToggleAutoPlay();
            }
            else if (e.Key == Key.Space && !(Keyboard.FocusedElement is Button)) Try(TogglePlay);
            else if (e.Key == Key.Delete) Delete();
            else if (e.Key == Key.F1 || e.Key == Key.F2)
            {
                var speed = Box("speed");
                speed.SelectedIndex = Math.Max(0, Math.Min(speed.Items.Count - 1, speed.SelectedIndex + (e.Key == Key.F1 ? -1 : 1)));
            }
            else if (e.Key == Key.V) Tool(false);
            else if (e.Key == Key.N) Tool(true);
            else return;
            e.Handled = true;
        }

        void UpdateScroll()
        {
            scrollUpdating = true;
            try
            {
                Scroll.Maximum = Duration;
                Scroll.ViewportSize = timeline.ViewSeconds;
                Scroll.SmallChange = timeline.ViewSeconds / 8;
                Scroll.LargeChange = timeline.ViewSeconds;
                Scroll.Value = playhead;
            }
            finally { scrollUpdating = false; }
        }
        void Seek(double position)
        {
            playhead = Math.Max(0, Math.Min(Duration, position));
            if (autoMode)
            {
                if (playing) { StartAutoAudio(); ResetPlaybackClock(); }
                else automaticAudio.Stop();
                RenderPlayhead();
                return;
            }
            if (audioReady)
                player.Position = TimeSpan.FromSeconds(Math.Min(playhead, player.NaturalDuration.HasTimeSpan ?
                    player.NaturalDuration.TimeSpan.TotalSeconds : playhead));
            if (playing)
            {
                SyncAudio();
                ResetPlaybackClock();
            }
            else if (backingAudio.Active) backingAudio.Stop();
            RenderPlayhead();
        }
        void TogglePlay()
        {
            if (playing && !autoMode) { Pause(); return; }
            Pause();
            CancelRender();
            autoMode = false;
            if (playhead >= Duration) Seek(0);
            else Seek(playhead);
            SyncAudio();
            StartFrameUpdates();
            Button("play").Content = "暂停";
            UpdateScroll();
        }
        void SyncAudio()
        {
            if (autoMode) return;
            var pcm = backingAudio.Audio;
            if (pcm != null)
            {
                backingAudio.Start((int)Math.Min(pcm.Frames, playhead * pcm.Rate), false);
                if (playing) ResetPlaybackClock();
                return;
            }
            if (!audioReady) return;
            if (player.NaturalDuration.HasTimeSpan && playhead >= player.NaturalDuration.TimeSpan.TotalSeconds)
            { player.Pause(); mediaRunning = false; return; }
            player.Position = TimeSpan.FromSeconds(playhead);
            player.Play();
            mediaRunning = true;
            if (playing) ResetPlaybackClock();
        }
        void Pause()
        {
            if (playing) CompositionTarget.Rendering -= OnComposition;
            playing = false;
            mediaRunning = false;
            if (audioReady) player.Pause();
            if (automaticAudio.Active && !automaticAudio.Paused && !automaticAudio.Finished) automaticAudio.Pause(true);
            if (backingAudio.Active && !backingAudio.Paused && !backingAudio.Finished) backingAudio.Pause(true);
            timeline.AutoPlaying = false;
            Element<TextBlock>("frameRate").Visibility = Visibility.Collapsed;
            RenderPlayhead();
            Button("play").Content = "伴奏播放";
            if (previewRender == null) Button("autoplay").Content = "自动演奏";
        }
        bool AudioClockActive { get { return autoMode ? automaticAudio.Active : backingAudio.Active || mediaRunning; } }

        void ResetPlaybackClock()
        {
            double now = clock.Elapsed.TotalSeconds;
            previewClock.Start(playhead, now, AudioClockActive);
            nextAudioPoll = now;
        }

        void StartFrameUpdates()
        {
            playing = true;
            timeline.UseGameSpeed = true;
            UpdateScroll();
            ResetPlaybackClock();
            lastComposition = TimeSpan.MinValue;
            fpsStarted = Double.NaN;
            fpsFrames = 0;
            nextHudUpdate = 0;
            var indicator = Element<TextBlock>("frameRate");
            indicator.Text = "— FPS";
            indicator.Visibility = Visibility.Visible;
            CompositionTarget.Rendering += OnComposition;
        }

        void OnComposition(object sender, EventArgs args)
        {
            var stamp = ((RenderingEventArgs)args).RenderingTime;
            if (!playing || stamp == lastComposition) return;
            lastComposition = stamp;
            double now = clock.Elapsed.TotalSeconds;
            try { UpdatePlayback(now); }
            catch (InvalidOperationException error) { Pause(); Status(error.Message); }
            if (!playing) return;
            if (Double.IsNaN(fpsStarted)) fpsStarted = now;
            else fpsFrames++;
            if (now - fpsStarted >= 1.0)
            {
                Text("frameRate", (fpsFrames / (now - fpsStarted)).ToString("0") + " FPS");
                fpsStarted = now;
                fpsFrames = 0;
            }
        }

        void UpdatePlayback(double now)
        {
            if (timeline.GameScrollCoefficient != speedTo)
            {
                timeline.GameScrollCoefficient = ScrollSpeed.Blend(speedFrom, speedTo, now - speedStarted);
                if (timeline.GameScrollCoefficient == speedTo) UpdateScroll();
            }
            double? sample = null;
            bool audioActive = AudioClockActive;
            if (audioActive && now >= nextAudioPoll)
            {
                nextAudioPoll = now + 1.0 / 75;
                var wave = autoMode ? automaticAudio : backingAudio;
                if (wave.Active && wave.Finished)
                {
                    wave.Stop();
                    audioActive = false;
                }
                else sample = wave.Active ? (double)wave.Position / wave.Audio.Rate : player.Position.TotalSeconds;
            }
            playhead = previewClock.Update(now, audioActive, sample);
            if (playhead >= Duration) { playhead = Duration; Pause(); }
            else
            {
                bool updateHud = now >= nextHudUpdate;
                if (updateHud) nextHudUpdate = now + 0.05;
                RenderPlayhead(updateHud, true);
            }
        }

        void RenderPlayhead(bool updateHud = true, bool compositionFrame = false)
        {
            timeline.Playhead = playhead;
            timeline.Combo = ComboAt(playhead * (chart == null ? 0 : chart.Rate));
            if (compositionFrame) timeline.DrawFrame();
            else timeline.InvalidateVisual();
            if (!updateHud) return;
            Text("time", Timeline.TimeText(playhead, true));
            if (chart != null && chart.Modern) UpdatePhraseCursor();
            scrollUpdating = true;
            try { Scroll.Value = playhead; }
            finally { scrollUpdating = false; }
        }

        int ComboAt(double tick)
        {
            int low = 0, high = comboTicks.Length;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (comboTicks[mid] <= tick) low = mid + 1; else high = mid;
            }
            return low;
        }

        void CancelRender()
        {
            if (previewRender == null) return;
            previewRender.Cancel();
            previewRender = null;
            Button("autoplay").Content = "自动演奏";
        }

        void InvalidatePreview()
        {
            CancelRender();
            if (autoMode) Pause();
            automaticAudio.Load(null);
            autoMode = false;
            comboTicks = new uint[0];
        }

        async void ToggleAutoPlay()
        {
            if (playing && autoMode) { Try(Pause); return; }
            if (previewRender != null) { CancelRender(); Status("已取消谱面渲染。"); return; }
            if (automaticAudio.Audio != null) { Try(StartAuto); return; }
            Try(Pause);
            var source = new CancellationTokenSource();
            previewRender = source;
            Button("autoplay").Content = "取消渲染";
            Status("正在渲染当前谱面的音色与伴奏…");
            var selected = chart;
            var snapshot = selected.Events;
            var backing = doc.Backing == null ? null : doc.Backing(selected);
            var ifs = doc.IfsBacking == null ? null : doc.IfsBacking(selected);
            var ifsPcm = ifs != null && ifs == activeIfsBacking ? backingAudio.Audio : null;
            var imported = doc.ImportedBackingFor(selected);
            var bank = doc.Bank == null ? null : doc.Bank(selected);
            var currentBank = doc.SoundBanks[BankIndex];
            byte[] voiceSnapshot = currentBank == null ? null : currentBank.Bytes;
            var defaults = doc.DrumDefaults;
            string attach = externalBacking;
            Classic.Pcm pcm = null;
            Exception failure = null;
            try
            {
                pcm = await Task.Run(() =>
                {
                    var keysounds = voiceSnapshot ?? (bank == null ? null : bank());
                    var common = defaults == null || selected.Strings ? null : defaults();
                    if (attach != null && attach.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                        return ChartPreview.RenderWithBacking(selected, snapshot, ReadPcmWave(attach), keysounds, common, source.Token);
                    if (attach == null && ifs != null)
                        return ChartPreview.RenderWithBacking(selected, snapshot, ifsPcm ?? Classic.Adpcm.ReadBgm(ifs.Read()),
                            keysounds, common, source.Token);
                    if (attach == null && imported != null)
                        return ChartPreview.RenderWithBacking(selected, snapshot, imported, keysounds, common, source.Token);
                    byte[] bgm = attach != null ? Modern.Asset.Loose(attach).Read() : backing == null ? null : backing();
                    return ChartPreview.Render(selected, snapshot, bgm, keysounds, common, source.Token);
                }, source.Token).ConfigureAwait(false);
            }
            catch (Exception e) { failure = e; }
            try
            {
                if (window.Dispatcher.HasShutdownStarted) return;
                await window.Dispatcher.InvokeAsync(() =>
                {
                    if (previewRender != source) return;
                    previewRender = null;
                    Button("autoplay").Content = "自动演奏";
                    try
                    {
                        if (failure != null) throw failure;
                        automaticAudio.Load(pcm);
                        comboTicks = snapshot.Where(e => selected.IsNote(e) && !selected.Auto(e))
                            .Select(e => e.Tick).OrderBy(t => t).ToArray();
                        StartAuto();
                        Status(pcm.Detail);
                    }
                    catch (Exception e)
                    {
                        InvalidatePreview();
                        Status("自动演奏失败：" + e.Message);
                    }
                });
            }
            catch (TaskCanceledException) { }
            finally { source.Dispose(); }
        }

        void StartAuto()
        {
            Pause();
            autoMode = true;
            if (playhead >= Duration) playhead = 0;
            StartAutoAudio();
            StartFrameUpdates();
            timeline.AutoPlaying = true;
            Button("autoplay").Content = "暂停演奏";
            UpdateScroll();
            RenderPlayhead();
        }

        void StartAutoAudio()
        {
            var pcm = automaticAudio.Audio;
            int frame = (int)Math.Min(pcm.Frames, Math.Floor(playhead * pcm.Rate));
            automaticAudio.Start(frame, false);
        }

        internal static Classic.Pcm ReadPcmWave(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream))
            {
                const uint riff = 0x46464952, wave = 0x45564157, fmt = 0x20746D66, data = 0x61746164;
                if (stream.Length < 44 || reader.ReadUInt32() != riff)
                    throw new InvalidDataException("无法读取 16 位 PCM WAV。");
                reader.ReadUInt32();
                if (reader.ReadUInt32() != wave) throw new InvalidDataException("无法读取 WAV。");
                int channels = 0, rate = 0;
                while (stream.Position + 8 <= stream.Length)
                {
                    uint kind = reader.ReadUInt32(), length = reader.ReadUInt32();
                    long start = stream.Position;
                    if ((long)length > stream.Length - start) break;
                    if (kind == fmt && length >= 16)
                    {
                        int format = reader.ReadUInt16();
                        channels = reader.ReadUInt16(); rate = reader.ReadInt32();
                        reader.ReadInt32(); reader.ReadInt16();
                        int bits = reader.ReadUInt16();
                        if (format != 1 || bits != 16 || channels < 1 || channels > 2 || rate < 8000 || rate > 192000)
                            throw new InvalidDataException("需要单声道或双声道的 16 位 PCM WAV。");
                    }
                    if (kind == data && channels != 0 && length > 0 && length <= 128 * 1024 * 1024 && length % (channels * 2) == 0)
                    {
                        byte[] raw = reader.ReadBytes((int)length);
                        var pcm = new short[raw.Length / 2];
                        Buffer.BlockCopy(raw, 0, pcm, 0, raw.Length);
                        return new Classic.Pcm(pcm, rate, channels);
                    }
                    stream.Position = start + length + (length & 1);
                }
                throw new InvalidDataException("WAV 数据无效或过大。");
            }
        }
        void Attach()
        {
            var dialog = new OpenFileDialog {
                Filter = "音频文件与 IFS 包|*.wav;*.mp3;*.wma;*.m4a;*.bin;*.ifs|IFS 音频包|*.ifs|所有文件|*.*",
                Multiselect = true
            };
            if (CustomLocalization.ShowFileDialog(dialog, window) != true) return;
            if (dialog.FileNames.All(path => Path.GetExtension(path).Equals(".ifs", StringComparison.OrdinalIgnoreCase)))
            {
                AttachIfsAudio(dialog.FileNames);
                return;
            }
            if (dialog.FileNames.Length != 1) throw new InvalidDataException("请选择一个音频文件，或同时选择 BGM 和 SEQ 的 IFS。");
            string file = dialog.FileName;
            InvalidatePreview();
            if (file.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                OpenBacking(Modern.Asset.Loose(file).Read(), Path.GetFileName(file));
                externalBacking = file;
            }
            else
            {
                OpenAudio(file, Path.GetFileName(file), false);
                externalBacking = file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? file : null;
                if (externalBacking == null)
                    Status("已载入试听音频。自动演奏可混用游戏伴奏、BMP BIN 或 16 位 PCM WAV。");
            }
        }
        void ChooseSkin()
        {
            string selected = CustomFolderPicker.Choose(window,
                chart.Modern ? "选择包含 data/product/afp 的 GITADORA 目录" : "选择 GFDM Shared 或 data 目录",
                doc == null ? catalogPath : doc.ArchivePath ?? doc.Source ?? catalogPath);
            if (selected == null) return;
            if (chart.Modern)
            {
                var skin = GameSkin.LoadModern(selected);
                if (skin == null) throw new InvalidDataException("所选目录中未找到 GITADORA 音符素材。");
                manualModernSkin = skin;
            }
            else
            {
                string root = Classic.Catalog.DataDirectory(selected);
                int version = root == null ? 0 : Classic.Catalog.Versions(root).DefaultIfEmpty().Max();
                if (version == 0) throw new InvalidDataException("所选目录中未找到 GFDM Shared 的版本清单。");
                var skin = GameSkin.TryLoadClassic(new Classic.Catalog(root, version));
                if (skin == null) throw new InvalidDataException("所选目录中未找到 GFDM 音符素材。");
                manualClassicSkin = skin;
            }
            ApplySkin();
            Status("已应用本机游戏素材。");
        }
        void ApplySkin()
        {
            var custom = chart.Modern ? manualModernSkin : manualClassicSkin;
            timeline.Skin = custom ?? GameSkin.Embedded(chart.Modern);
            Text("skinStatus", custom == null ? "内置原版游戏素材" : "已应用外部游戏素材");
            timeline.InvalidateVisual();
        }
        void LoadBacking()
        {
            if (doc.IfsBacking != null && doc.IfsBacking(chart) != null)
            {
                Pause();
                InvalidatePreview();
                RestoreIfsBacking();
                Status("已载入 " + activeIfsBacking.Name + "。");
                return;
            }
            if (doc.ImportedBackingFor(chart) != null)
            {
                Pause();
                InvalidatePreview();
                CloseAudio();
                LoadImportedBacking();
                Status("已载入 DTX 伴奏。");
                return;
            }
            var file = doc.Backing == null ? null : doc.Backing(chart);
            if (file != null)
            {
                InvalidatePreview();
                OpenBacking(file(), "曲库伴奏");
                externalBacking = null;
            }
        }
        void LoadImportedBacking()
        {
            backingAudio.Load(doc.ImportedBackingFor(chart));
            externalBacking = null;
            Text("audioName", "DTX 伴奏");
        }
        void OpenBacking(byte[] bytes, string label)
        {
            OpenPcmBacking(Classic.Adpcm.ReadBgm(bytes), label);
        }
        void OpenPcmBacking(Classic.Pcm pcm, string label)
        {
            string file = Path.Combine(Path.GetTempPath(), "gfdm-chart-" + Guid.NewGuid().ToString("N") + ".wav");
            try { pcm.WriteWave(file); OpenAudio(file, label, true); }
            catch { if (File.Exists(file)) File.Delete(file); throw; }
        }
        void OpenAudio(string path, string label, bool temporary)
        {
            Pause();
            CloseAudio();
            if (temporary) tempAudio = path;
            player.Open(new Uri(path, UriKind.Absolute));
            Text("audioName", label);
            Status("已载入 " + label + "。播放头以音频时间定位。");
        }
        void CloseAudio()
        {
            useIfsBacking = false;
            activeIfsBacking = null;
            backingAudio.Load(null);
            player.Close();
            audioReady = mediaRunning = false;
            if (tempAudio != null)
            {
                try { File.Delete(tempAudio); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                tempAudio = null;
            }
            Text("audioName", "无音频");
        }
    }

    static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            new Editor().Run(args);
        }
    }
}
