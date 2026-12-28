using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;

namespace GfdmChartEditor
{
    static class CustomSettingsUiTest
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        static void Check(bool value, string message)
        { if (!value) throw new InvalidDataException(message); }

        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Settings UI test output already exists: " + root);
            Directory.CreateDirectory(root);
            string settingsPath = Path.Combine(root, "preferences", "settings.json");
            string mdbPath = Path.Combine(root, "MDB 中文 日本語.xml"), notesPath = Path.Combine(root, "notes_info.xml");
            var native = Sequence.New(true, 0, 20071, 120, 4, false);
            new XElement("mdb", CustomProjectXml.Mdb(new ProjectSettings { TargetId = 20071,
                Title = "新建项目 日本語 Title", Artist = "Studio", FirstVersion = "17 16" }, native.Blocks.Where(block => block.Editable))).Save(mdbPath);
            new XElement("seq_xg", new NotesInfo(20071, new[] { native }).CreateRow()).Save(notesPath);
            string hookRoot = Path.Combine(root, "Hook 输出 日本語");
            string originalOverride = Environment.GetEnvironmentVariable("GFDM_STUDIO_SETTINGS");
            string originalLanguage = CustomLocalization.Language;
            bool ownApp = Application.Current == null;
            var app = Application.Current ?? new Application();
            var previousShutdown = app.ShutdownMode;
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Editor editor = null;
            Window owner = null;
            try
            {
                Environment.SetEnvironmentVariable("GFDM_STUDIO_SETTINGS", settingsPath);
                editor = new Editor();
                owner = Show(editor);
                Check(!File.Exists(settingsPath) && CustomLocalization.Language == "ja-JP", "Opening the editor wrote preferences or ignored initial Japanese");
                UiLanguage(owner, "ja-JP");
                SaveVisual(owner, Path.Combine(root, "initial-ja.png"));
                var document = (Document)typeof(Editor).GetField("doc", Private).GetValue(editor);
                var chart = (SequenceBlock)typeof(Editor).GetField("chart", Private).GetValue(editor);
                var note = chart.Events.First(chart.IsNote);
                typeof(Editor).GetMethod("Select", Private).Invoke(editor, new object[] { note });
                typeof(Editor).GetMethod("Seek", Private).Invoke(editor, new object[] { 1.25 });
                byte[] sequence = document.Sequence.Encode();
                bool dirty = document.Dirty;
                var undo = (IList)typeof(Editor).GetField("undo", Private).GetValue(editor);
                var redo = (IList)typeof(Editor).GetField("redo", Private).GetValue(editor);
                var undoSentinel = new Edit();
                var redoSentinel = new Edit();
                undo.Add(undoSentinel);
                redo.Add(redoSentinel);
                double playhead = (double)typeof(Editor).GetField("playhead", Private).GetValue(editor);
                string mdbHash = CustomProject.ShaFile(mdbPath), notesHash = CustomProject.ShaFile(notesPath);

                Dialog(editor, owner, dialog =>
                {
                    Check(Find<ComboBox>(dialog, "settingsLanguage").Items.Cast<object>().Select(item => item.ToString())
                        .SequenceEqual(new[] { "日本語", "English", "한국어", "简体中文", "繁體中文" }), "Language names lost their requested order or native spelling");
                    LanguageListPreview(dialog, Path.Combine(root, "language-order.png"));
                    Configure(dialog, "ko-KR", mdbPath, hookRoot);
                    Click(dialog, "settingsCancel");
                });
                Check(!File.Exists(settingsPath) && Settings(editor).Language == "ja-JP" && CustomLocalization.Language == "ja-JP",
                    "Cancelling settings saved preferences or changed the language");

                Dialog(editor, owner, dialog =>
                {
                    Configure(dialog, "en-US", "  \"" + mdbPath + "\"  ", "  \"" + hookRoot + "\"  ");
                    Click(dialog, "settingsSave");
                });
                var saved = CustomUserSettings.Load(settingsPath);
                Check(saved.Language == "en-US" && saved.DefaultEditMdbPath == mdbPath && saved.HookExportRoot == hookRoot &&
                    Settings(editor).Language == "en-US" && !Directory.Exists(hookRoot),
                    "Saving English/quoted paths failed, or saving a default export path created output files");
                UiLanguage(owner, "en-US");
                CommonDialog(editor, owner, "EditTrackVolumes", "整轨道音量");
                CommonDialog(editor, owner, "OpenSoundBank", "VA3 音色库");
                Directory.CreateDirectory(hookRoot);
                Check((string)typeof(Editor).GetMethod("HookExportStartDirectory", Private).Invoke(editor, null) == hookRoot,
                    "Hook export picker did not use the saved default root");
                Directory.Delete(hookRoot);
                SaveVisual(owner, Path.Combine(root, "main-en.png"));
                PresentationData();
                byte[] validPreferences = File.ReadAllBytes(settingsPath);

                Dialog(editor, owner, dialog =>
                {
                    Configure(dialog, "ko-KR", notesPath, hookRoot);
                    Click(dialog, "settingsSave");
                    Check(dialog.IsVisible && !String.IsNullOrWhiteSpace(Find<TextBlock>(dialog, "settingsProblem").Text) &&
                        File.ReadAllBytes(settingsPath).SequenceEqual(validPreferences), "A Notes XML was saved as the default MDB");
                    Configure(dialog, "zh-TW", mdbPath, mdbPath);
                    Click(dialog, "settingsSave");
                    Check(dialog.IsVisible && !String.IsNullOrWhiteSpace(Find<TextBlock>(dialog, "settingsProblem").Text) &&
                        File.ReadAllBytes(settingsPath).SequenceEqual(validPreferences), "A file was saved as the Hook export directory");
                    Click(dialog, "settingsCancel");
                });
                Check(Settings(editor).Language == "en-US", "Validation failure or cancellation changed active preferences");

                Dialog(editor, owner, dialog =>
                {
                    SaveVisual(dialog, Path.Combine(root, "settings-en.png"));
                    Configure(dialog, "ja-JP", mdbPath, hookRoot);
                    Click(dialog, "settingsSave");
                });
                UiLanguage(owner, "ja-JP", "live switch");
                SaveVisual(owner, Path.Combine(root, "main-ja.png"));
                PresentationData();
                Check(CustomUserSettings.Load(settingsPath).Language == "ja-JP", "Japanese was not persisted");
                var reopened = new Editor();
                var reopenedWindow = Show(reopened);
                try
                {
                    UiLanguage(reopenedWindow, "ja-JP", "reopen");
                    Check(Settings(reopened).DefaultEditMdbPath == mdbPath && Settings(reopened).HookExportRoot == hookRoot,
                        "A new editor did not restore saved language and default paths");
                    OpenNativeEdit(reopened, reopenedWindow, root, native, mdbPath);
                }
                finally { reopenedWindow.Close(); }

                foreach (string code in new[] { "ko-KR", "zh-TW" })
                {
                    Dialog(editor, owner, dialog =>
                    {
                        Configure(dialog, code, mdbPath, hookRoot);
                        Click(dialog, "settingsSave");
                    });
                    UiLanguage(owner, code, "live switch");
                    Check(CustomUserSettings.Load(settingsPath).Language == code, "New language was not persisted: " + code);
                    SaveVisual(owner, Path.Combine(root, "main-" + code + ".png"));
                    PresentationData();
                    CommonDialog(editor, owner, "EditTrackVolumes", "整轨道音量");
                    var localized = new Editor();
                    var localizedWindow = Show(localized);
                    try
                    {
                        UiLanguage(localizedWindow, code, "reopen");
                        Check(Settings(localized).DefaultEditMdbPath == mdbPath && Settings(localized).HookExportRoot == hookRoot,
                            "A reopened editor lost default paths for " + code);
                    }
                    finally { localizedWindow.Close(); }
                    byte[] accepted = File.ReadAllBytes(settingsPath);
                    Dialog(editor, owner, dialog =>
                    {
                        Configure(dialog, "ja-JP", "", "");
                        Click(dialog, "settingsCancel");
                    });
                    UiLanguage(owner, code, "cancelled switch");
                    Check(File.ReadAllBytes(settingsPath).SequenceEqual(accepted) && Settings(editor).Language == code,
                        "Cancelling a new-language switch changed preferences: " + code);
                }

                Dialog(editor, owner, dialog =>
                {
                    Configure(dialog, "zh-CN", "", "");
                    Click(dialog, "settingsSave");
                });
                UiLanguage(owner, "zh-CN");
                saved = CustomUserSettings.Load(settingsPath);
                Check(saved.Language == "zh-CN" && saved.DefaultEditMdbPath == "" && saved.HookExportRoot == "",
                    "Cleared paths or return to Chinese did not persist");
                Check(document.Sequence.Encode().SequenceEqual(sequence) && document.Dirty == dirty &&
                    Object.ReferenceEquals(typeof(Editor).GetField("selection", Private).GetValue(editor), note) &&
                    Object.ReferenceEquals(typeof(Editor).GetField("chart", Private).GetValue(editor), chart) &&
                    (double)typeof(Editor).GetField("playhead", Private).GetValue(editor) == playhead &&
                    undo.Count == 1 && Object.ReferenceEquals(undo[0], undoSentinel) && redo.Count == 1 && Object.ReferenceEquals(redo[0], redoSentinel),
                    "Editing preferences changed sequence/dirty state, selection, chart, playback position or history");
                Check(CustomProject.ShaFile(mdbPath) == mdbHash && CustomProject.ShaFile(notesPath) == notesHash && !Directory.Exists(hookRoot),
                    "Settings modified source XML or created an export directory");
                Console.WriteLine("PASS settings WPF Japanese initial UI and cancelled change, five-language live switch/reopen, requested order and regional fonts, quoted/cleared paths, unchanged author/XML data and chart/history/files");
            }
            finally
            {
                if (owner != null) owner.Close();
                Environment.SetEnvironmentVariable("GFDM_STUDIO_SETTINGS", originalOverride);
                CustomLocalization.SetLanguage(originalLanguage);
                app.ShutdownMode = previousShutdown;
                if (ownApp) app.Shutdown();
            }
        }

        static void UiLanguage(Window owner, string code, string context = "")
        {
            var create = (Button)owner.FindName("newFile");
            var settings = (Button)owner.FindName("settings");
            string newLabel = code == "zh-CN" ? "新建项目" : code == "en-US" ? "New project" : code == "ja-JP" ? "新規プロジェクト" :
                code == "ko-KR" ? "새 프로젝트" : "新增專案";
            string settingsLabel = code == "zh-CN" ? "设置" : code == "en-US" ? "Settings" : code == "ko-KR" ? "설정" : "設定";
            Check(CustomLocalization.Language == code && (string)create.Content == newLabel && (string)settings.Content == settingsLabel,
                "Main window labels did not switch to " + code + " (" + context + "): active=" + CustomLocalization.Language +
                ", new=" + create.Content + ", settings=" + settings.Content);
            var maps = CustomLocalization.UiFont.FamilyMaps;
            bool western = code == "en-US" || code == "ja-JP";
            string latin = western ? "Arial" : CustomLocalization.ChineseFontName;
            string kana = western ? "Yu Gothic UI" : CustomLocalization.ChineseFontName;
            Check(maps.Any(map => map.Target == latin && map.Unicode.Contains("0000")) &&
                maps.Any(map => map.Target == kana && map.Unicode.Contains("3040")),
                "The interface font did not use the selected language's Latin/Kana faces: " + code);
            string han = code == "ja-JP" ? "Yu Gothic UI" : CustomLocalization.ChineseFontName;
            Check(maps.Any(map => map.Target == han && map.Unicode.IndexOf("4E00", StringComparison.OrdinalIgnoreCase) >= 0) &&
                create.FontFamily.FamilyMaps.Any(map => map.Target == han && map.Unicode.IndexOf("4E00", StringComparison.OrdinalIgnoreCase) >= 0) &&
                settings.FontFamily.FamilyMaps.Any(map => map.Target == han && map.Unicode.IndexOf("4E00", StringComparison.OrdinalIgnoreCase) >= 0),
                "The interface font did not use the selected Han face or was not applied to controls: " + code + " / " + han + " / " +
                String.Join(";", maps.Select(map => map.Target + ":" + map.Unicode)));
            Check(maps.Any(map => map.Target.IndexOf("#Source Han Sans KR", StringComparison.Ordinal) >= 0 &&
                map.Unicode.IndexOf("AC00", StringComparison.OrdinalIgnoreCase) >= 0), "Korean authored text did not retain a Source Han Hangul fallback");
            if (!western)
            {
                string family = "Source Han Sans " + (code == "ko-KR" ? "KR" : code == "zh-TW" ? "TW" : "CN");
                GlyphTypeface glyphs;
                Check(new Typeface(new FontFamily(han), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out glyphs),
                    "The packaged Source Han face could not be loaded: " + code + " / " + han);
                Check(glyphs.FamilyNames.Values.Any(name => name == family),
                    "The configured Source Han face silently used a different font: " + code + " / " + String.Join(";", glyphs.FamilyNames.Values));
                string probe = (code == "ko-KR" ? "한국어" : code == "zh-TW" ? "繁體中文" : "简体中文") + "Aa09";
                Check(probe.All(character => glyphs.CharacterToGlyphMap.ContainsKey(character) && glyphs.CharacterToGlyphMap[character] != 0),
                    "The packaged Source Han face was missing characters used by " + code);
            }
        }

        sealed class AuthoredText { public string Value { get; set; } }

        static void CommonDialog(Editor editor, Window owner, string method, string sourceTitle)
        {
            Exception failure = null;
            var queued = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var dialog = owner.OwnedWindows.Cast<Window>().SingleOrDefault(item => item.IsVisible);
                try
                {
                    Check(dialog != null && dialog.Title == CustomLocalization.T(sourceTitle), "Common dialog did not use the selected language: " + method);
                    Check(Descendants(dialog).OfType<Button>().All(button => !(button.Content is string) ||
                        (string)button.Content == CustomLocalization.T((string)button.Content)), "Common dialog retained untranslated action labels: " + method);
                }
                catch (Exception error) { failure = error; }
                finally { if (dialog != null) dialog.Close(); }
            }));
            typeof(Editor).GetMethod(method, Private).Invoke(editor, null);
            Check(queued.Status == DispatcherOperationStatus.Completed, "Common dialog did not run its interaction: " + method);
            if (failure != null) throw failure;
        }

        static void OpenNativeEdit(Editor editor, Window owner, string root, Sequence sequence, string mdb)
        {
            string previous = Environment.CurrentDirectory;
            string destination = Path.Combine(root, "native-edit");
            string source = Path.Combine(root, "detached-input", "d20071.sq3");
            Directory.CreateDirectory(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(source));
            File.WriteAllBytes(source, sequence.Encode());
            bool prompted = false;
            var cancelUnexpected = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                prompted = true;
                foreach (var dialog in owner.OwnedWindows.Cast<Window>().ToArray()) if (dialog.IsVisible) dialog.Close();
            }));
            try
            {
                Environment.CurrentDirectory = destination;
                typeof(Editor).GetMethod("OpenEditProject", Private).Invoke(editor, new object[] { Editor.ReadPath(source), source });
                var project = (CustomProject)typeof(Editor).GetField("project", Private).GetValue(editor);
                Check(!prompted && project != null && project.Settings.EditMode && project.Settings.GameMdbPath == mdb &&
                    project.Settings.FirstVersion == "17 16" && project.Settings.Title == "新建项目 日本語 Title" &&
                    File.Exists(Path.Combine(project.Root, "project.json")), "Saved default MDB did not create an EDIT project without another picker");
            }
            finally { cancelUnexpected.Abort(); Environment.CurrentDirectory = previous; }
        }

        static void PresentationData()
        {
            const string text = "新建项目 日本語 새 프로젝트 新增專案";
            const string xml = "<mdb_data><title_name>新建项目 日本語</title_name><music_id>20071</music_id></mdb_data>";
            var edit = new TextBox { Text = text };
            var code = new TextBox { Text = xml, IsReadOnly = true };
            string samplePath = Path.Combine(Path.GetTempPath(), "新建项目", "日本語", "mdb.xml");
            var path = new TextBox { Text = samplePath };
            var literalTitle = CustomLocalization.PreserveData(new TextBlock { Text = text });
            var boundTitle = new TextBlock { DataContext = new AuthoredText { Value = text } };
            boundTitle.SetBinding(TextBlock.TextProperty, new Binding("Value"));
            var panel = new StackPanel();
            foreach (var element in new FrameworkElement[] { edit, code, path, literalTitle, boundTitle }) panel.Children.Add(element);
            var probe = new Window { Content = panel };
            CustomLocalization.Apply(probe);
            Check(edit.Text == text && code.Text == xml && path.Text == samplePath && literalTitle.Text == text && boundTitle.Text == text,
                "Localization translated editable author data, a path, raw XML or a literal/bound song title");
            probe.Close();
        }

        static CustomUserSettings Settings(Editor editor)
        { return (CustomUserSettings)typeof(Editor).GetField("userSettings", Private).GetValue(editor); }

        static void SaveVisual(Window window, string path)
        {
            window.UpdateLayout();
            SaveElement((FrameworkElement)window.Content, window.Background ?? Brushes.White, path);
        }

        static void LanguageListPreview(Window dialog, string path)
        {
            var language = Find<ComboBox>(dialog, "settingsLanguage");
            language.IsDropDownOpen = true;
            dialog.UpdateLayout();
            dialog.Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
            var popup = (Popup)language.Template.FindName("PART_Popup", language);
            Check(popup != null && popup.IsOpen && popup.Child is FrameworkElement,
                "The native-language list did not expand for the font/order preview");
            SaveElement((FrameworkElement)popup.Child, Brushes.White, path);
            language.IsDropDownOpen = false;
        }

        static void SaveElement(FrameworkElement content, Brush background, string path)
        {
            content.UpdateLayout();
            int width = Math.Max(1, (int)Math.Ceiling(content.ActualWidth));
            int height = Math.Max(1, (int)Math.Ceiling(content.ActualHeight));
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawRectangle(background, null, new Rect(0, 0, width, height));
                context.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }

        static Window Show(Editor editor)
        {
            var owner = (Window)typeof(Editor).GetField("window", Private).GetValue(editor);
            owner.ShowActivated = false;
            owner.ShowInTaskbar = false;
            owner.WindowStartupLocation = WindowStartupLocation.Manual;
            owner.Left = -1600;
            owner.Show();
            owner.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            return owner;
        }

        static void Configure(Window dialog, string code, string mdb, string hook)
        {
            var language = Find<ComboBox>(dialog, "settingsLanguage");
            language.SelectedItem = language.Items.Cast<object>().Single(item => (string)item.GetType().GetProperty("Code").GetValue(item, null) == code);
            Find<TextBox>(dialog, "settingsMdb").Text = mdb;
            Find<TextBox>(dialog, "settingsHookRoot").Text = hook;
        }

        static void Click(Window dialog, string name)
        { Find<Button>(dialog, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var nested in Descendants(child)) yield return nested;
        }

        static T Find<T>(DependencyObject root, string name) where T : FrameworkElement
        {
            var control = Descendants(root).OfType<T>().SingleOrDefault(item => item.Name == name);
            Check(control != null, "Settings dialog is missing " + name);
            return control;
        }

        static void Dialog(Editor editor, Window owner, Action<Window> inspect)
        {
            Exception failure = null;
            var queued = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var dialog = owner.OwnedWindows.OfType<Window>().SingleOrDefault(window => window.IsVisible);
                try
                {
                    Check(dialog != null, "Settings dialog did not open");
                    inspect(dialog);
                    Check(!dialog.IsVisible, "Settings dialog test did not close the modal window");
                }
                catch (Exception error) { failure = error; if (dialog != null && dialog.IsVisible) dialog.Close(); }
            }));
            typeof(Editor).GetMethod("ShowSettings", Private).Invoke(editor, null);
            Check(queued.Status == DispatcherOperationStatus.Completed, "Settings dialog did not process its scheduled interaction");
            if (failure != null) throw failure;
        }
    }
}
