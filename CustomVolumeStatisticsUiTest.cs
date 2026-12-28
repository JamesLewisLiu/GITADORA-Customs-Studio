using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomVolumeStatisticsUiTest
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        static void Check(bool value, string message)
        { if (!value) throw new InvalidDataException(message); }

        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Volume statistics UI test output already exists: " + root);
            Directory.CreateDirectory(root);
            var project = CustomProject.CreateBlank(Path.Combine(root, "project"), "Volume statistics", "Studio", 20043, 0, 120, 4);
            var drums = Sequence.New(true, 0, 20043, 120, 4, false).AddDifficulty(0, 3, null, false);
            var guitar = Sequence.New(true, 1, 20043, 120, 4, false);
            var sequence = Sequence.Combine(20043, drums.Blocks.First(block => block.Kind == 1),
                drums.Blocks.Concat(guitar.Blocks).Where(block => block.Editable).ToArray());
            project.Document.Sequence = sequence;
            var basic = sequence.Blocks.Single(block => block.Editable && block.Part == 0 && block.Level == 1);
            var extreme = sequence.Blocks.Single(block => block.Editable && block.Part == 0 && block.Level == 3);
            var strings = sequence.Blocks.Single(block => block.Editable && block.Part == 1);
            Add(sequence, basic, 150, 0, 9, 20, false);
            Add(sequence, basic, 225, 0, 9, 20, false);
            Add(sequence, basic, 300, 0, 9, 80, false);
            Add(sequence, basic, 375, 0, 10, 20, false);
            Add(sequence, basic, 450, 2, 10, 100, false);
            Add(sequence, basic, 600, 255, 11, 77, true);
            Add(sequence, extreme, 150, 0, 9, 127, false);
            Add(sequence, extreme, 225, 0, 9, 20, false);
            Add(sequence, extreme, 300, 1, 10, 0, false);
            Add(sequence, strings, 150, 1, 9, 66, false);
            project.Document.SoundBanks[0] = Bank(false);
            project.Document.SoundBanks[1] = Bank(true);
            project.Settings.DtxSlots = new[] { "0:1" };
            project.Settings.DtxVolumeEncoding = 0;
            project.Save(false);

            // Statistics must read current in-memory edits, rather than the saved SQ3.
            var before = basic.Events.Single(note => basic.IsNote(note) && note.Tick == 300);
            var changed = basic.Edit(before, before.Tick, basic.Lane(before), false, basic.Sound(before), 200, 0, 0,
                WailDirection.None, new BeatGrid(sequence, basic));
            basic.Events = basic.Replace(before, changed);
            Check(project.HasChanges(), "Fixture did not contain an unsaved volume edit");
            byte[] encoded = sequence.Encode();
            var events = sequence.Blocks.Select(block => block.Events).ToArray();
            var banks = project.Document.SoundBanks.ToArray();
            var bankBytes = banks.Select(bank => (byte[])bank.Bytes.Clone()).ToArray();
            var files = Directory.GetFiles(project.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, CustomProject.ShaFile);
            bool dirty = project.Document.Dirty;
            bool ownApp = Application.Current == null;
            var app = Application.Current ?? new Application();
            var editor = new Editor();
            var owner = (Window)typeof(Editor).GetField("window", Private).GetValue(editor);
            owner.ShowActivated = false;
            owner.ShowInTaskbar = false;
            owner.WindowStartupLocation = WindowStartupLocation.Manual;
            owner.Left = -1500;
            owner.Show();
            try
            {
                typeof(Editor).GetMethod("UseProject", Private).Invoke(editor, new object[] { project });
                var autosave = (DispatcherTimer)typeof(Editor).GetField("projectAutosave", Private).GetValue(editor);
                if (autosave != null) autosave.Stop();
                ((ComboBox)owner.FindName("charts")).SelectedItem = basic;
                typeof(Editor).GetMethod("Select", Private).Invoke(editor, new object[] { changed });
                typeof(Editor).GetMethod("Seek", Private).Invoke(editor, new object[] { 1.25 });
                var undo = (IList)typeof(Editor).GetField("undo", Private).GetValue(editor);
                var redo = (IList)typeof(Editor).GetField("redo", Private).GetValue(editor);
                var undoSentinel = new Edit();
                var redoSentinel = new Edit();
                undo.Add(undoSentinel);
                redo.Add(redoSentinel);
                double playhead = (double)typeof(Editor).GetField("playhead", Private).GetValue(editor);
                Check(((Button)owner.FindName("volumeStatistics")).IsEnabled, "Volume statistics button was disabled on an editable chart");
                Dialog(editor, owner, dialog =>
                {
                    var scope = Find<ComboBox>(dialog, "volumeStatisticsScope");
                    var automatic = Find<CheckBox>(dialog, "volumeStatisticsAuto");
                    var search = Find<TextBox>(dialog, "volumeStatisticsSearch");
                    var tabs = Find<TabControl>(dialog, "volumeStatisticsTabs");
                    var tracks = Find<DataGrid>(dialog, "volumeStatisticsTracks");
                    var tones = Find<DataGrid>(dialog, "volumeStatisticsTones");
                    var summary = Find<TextBlock>(dialog, "volumeStatisticsSummary");
                    Check(scope.SelectedIndex == 0 && automatic.IsChecked == true && tabs.SelectedIndex == 0,
                        "Statistics did not default to current difficulty, AUTO included and track summary");
                    Check(tracks.IsReadOnly && tones.IsReadOnly && !tracks.CanUserAddRows && !tones.CanUserAddRows,
                        "Statistics table allowed data editing or insertion");
                    Check(Rows(tracks).Length == 4 && Rows(tones).Length == 5 && summary.Text.Contains("6 个音符"),
                        "Initial statistics did not list distinct HH volumes with exact note totals");
                    CheckStatisticTranslations(summary.Text);
                    foreach (var grid in new[] { tracks, tones })
                    {
                        var paths = grid.Columns.OfType<DataGridTextColumn>().Select(column => ((Binding)column.Binding).Path.Path).ToArray();
                        Check(paths.Contains("Volume") && paths.Contains("Notes") && paths.Contains("ExportVolumes") &&
                            !paths.Intersect(new[] { "Minimum", "Maximum", "Average", "ExportMinimum", "ExportMaximum", "ExportAverage" }).Any(),
                            "Statistics retained extrema/averages instead of value and occurrence columns");
                    }
                    var hihatTrack = Track(tracks, "DM", "HH", 20);
                    Check(View<int>(hihatTrack, "Notes") == 3 && View<int>(hihatTrack, "ToneCount") == 2,
                        "Lane frequency did not combine identical volumes across sound IDs");
                    CheckCell(dialog, tracks, hihatTrack, "Volume", "20");
                    CheckCell(dialog, tracks, hihatTrack, "Notes", "3");
                    tabs.SelectedIndex = 1;
                    var hihatItem = Rows(tones).Single(item => Stats(item).Part == 0 && Stats(item).Lane == 0 && Stats(item).SoundId == 9 && Stats(item).Volume == 20);
                    var hihat = Stats(hihatItem);
                    Check(hihat.Notes == 2 && hihat.ExportVolumes.Length == 1 && hihat.ExportVolumes[0].Volume == 50 && hihat.ExportVolumes[0].Count == 2,
                        "Repeated volume values did not produce one row with an exact count and Hook frequency");
                    var unsavedItem = Rows(tones).Single(item => Stats(item).Part == 0 && Stats(item).Lane == 0 && Stats(item).SoundId == 9 && Stats(item).Volume == 200);
                    var unsaved = Stats(unsavedItem);
                    Check(unsaved.Notes == 1 && unsaved.ExportVolumes.Length == 1 && unsaved.ExportVolumes[0].Volume == 127 &&
                        unsaved.ExportVolumes[0].Count == 1 && unsaved.ExportLimitedNotes == 1 && unsaved.InvalidNotes == 0 &&
                        !Rows(tones).Select(Stats).Any(row => row.Part == 0 && row.Lane == 0 && row.SoundId == 9 && row.Volume == 80),
                        "Frequencies showed the saved volume or omitted the unsaved legacy DTX limit");
                    dialog.UpdateLayout();
                    CheckCell(dialog, tones, hihatItem, "Volume", "20");
                    CheckCell(dialog, tones, hihatItem, "Notes", "2");
                    CheckCell(dialog, tones, hihatItem, "ExportVolumes", "50 × 2");
                    CheckCell(dialog, tones, unsavedItem, "Volume", "200");
                    CheckCell(dialog, tones, unsavedItem, "Notes", "1");
                    SavePreview(dialog, Path.Combine(root, "volume-statistics.png"));

                    automatic.IsChecked = false;
                    Check(Rows(tracks).Length == 3 && Rows(tones).Length == 4 &&
                        Rows(tones).Select(Stats).All(row => row.Lane != CustomTrackVolume.Automatic),
                        "AUTO exclusion did not update both tables");
                    scope.SelectedIndex = 1;
                    Check(Rows(tracks).Length == 5 && Rows(tones).Length == 6 && Rows(tones).Select(Stats).Sum(row => row.Notes) == 8,
                        "Current instrument scope did not include both DM difficulties");
                    hihatItem = Rows(tones).Single(item => Stats(item).Part == 0 && Stats(item).Lane == 0 && Stats(item).SoundId == 9 && Stats(item).Volume == 20);
                    hihat = Stats(hihatItem);
                    Check(hihat.Notes == 3 && hihat.ExportVolumes.Select(value => value.Volume).SequenceEqual(new[] { 20, 50 }) &&
                        hihat.ExportVolumes.Select(value => value.Count).SequenceEqual(new[] { 1, 2 }),
                        "Cross-difficulty equal source values did not merge or lost native/legacy Hook frequencies");
                    string hookText = View<string>(hihatItem, "ExportVolumes");
                    Check(hookText.Contains("20 × 1") && hookText.Contains("50 × 2"), "Hook frequency presentation omitted one migrated/native result");
                    CheckCell(dialog, tones, hihatItem, "Notes", "3");
                    CheckCell(dialog, tones, hihatItem, "ExportVolumes", hookText);
                    hihatTrack = Track(tracks, "DM", "HH", 20);
                    Check(View<int>(hihatTrack, "Notes") == 4 && View<int>(hihatTrack, "ToneCount") == 2 &&
                        View<string>(hihatTrack, "ExportVolumes").Contains("20 × 1") && View<string>(hihatTrack, "ExportVolumes").Contains("50 × 3"),
                        "Track frequencies failed to combine IDs and difficulty mappings");
                    scope.SelectedIndex = 2;
                    Check(Rows(tracks).Length == 6 && Rows(tones).Length == 7 && Rows(tones).Select(Stats).Sum(row => row.Notes) == 9 &&
                        Rows(tones).Select(Stats).Any(row => row.Part == 1), "All-instrument scope omitted GF or changed AUTO filtering");
                    automatic.IsChecked = true;
                    Check(Rows(tracks).Length == 7 && Rows(tones).Length == 8 && Rows(tones).Select(Stats).Sum(row => row.Notes) == 10 &&
                        Rows(tracks).Sum(item => View<int>(item, "Notes")) == 10 && summary.Text.Contains("10 个音符"),
                        "AUTO inclusion or all-instrument total was incorrect");
                    tones.Items.SortDescriptions.Add(new SortDescription("Volume", ListSortDirection.Ascending));
                    Check(tones.Items.Cast<object>().Select(item => View<int>(item, "Volume")).SequenceEqual(new[] { 0, 20, 20, 66, 77, 100, 127, 200 }),
                        "Volume frequencies were not sorted numerically across distinct values");
                    tones.Items.SortDescriptions.Clear();

                    search.Text = "shared-hi";
                    Check(Rows(tones).Length == 4 && Rows(tones).Select(Stats).All(row => row.SoundId == 9),
                        "Sound name filtering did not apply across instruments");
                    search.Text = "10";
                    Check(Rows(tones).Length == 3 && Rows(tones).Select(Stats).All(row => row.SoundId == 10) &&
                        View<int>(Track(tracks, "DM", "HH", 20), "Notes") == 1,
                        "Decimal ID filtering did not recompute the lane volume frequency");
                    search.Text = "HH";
                    Check(Rows(tracks).Length == 3 && Rows(tones).Length == 4 && Rows(tones).Select(Stats).Sum(row => row.Notes) == 6,
                        "Lane name filtering omitted a value or overcounted a repeated frequency");
                    search.Text = "0x000B";
                    Check(Rows(tracks).Length == 1 && Rows(tones).Length == 1 && Stats(Rows(tones).Single()).SoundId == 11,
                        "Hexadecimal sound ID filtering did not find AUTO in both tables");
                    search.Text = "no-such-voice-7654321";
                    Check(Rows(tracks).Length == 0 && Rows(tones).Length == 0, "Empty search result retained stale statistics");
                    search.Clear();
                    Check(Rows(tones).Length == 8, "Clearing search did not restore the current scope");
                    tabs.SelectedIndex = 0;
                });

                Check(sequence.Encode().SequenceEqual(encoded) && sequence.Blocks.Select((block, index) => Object.ReferenceEquals(block.Events, events[index])).All(value => value),
                    "Viewing statistics mutated sequence bytes or event arrays");
                Check(project.Document.SoundBanks.Select((bank, index) => Object.ReferenceEquals(bank, banks[index]) && bank.Bytes.SequenceEqual(bankBytes[index])).All(value => value),
                    "Viewing statistics modified a VA3 bank or cached a replacement");
                Check(Object.ReferenceEquals(typeof(Editor).GetField("selection", Private).GetValue(editor), changed) &&
                    Object.ReferenceEquals(typeof(Editor).GetField("chart", Private).GetValue(editor), basic) &&
                    (double)typeof(Editor).GetField("playhead", Private).GetValue(editor) == playhead &&
                    undo.Count == 1 && Object.ReferenceEquals(undo[0], undoSentinel) && redo.Count == 1 && Object.ReferenceEquals(redo[0], redoSentinel),
                    "Viewing statistics changed selection, chart, playhead or undo/redo history");
                Check(project.HasChanges() && project.Document.Dirty == dirty && files.Count == Directory.GetFiles(project.Root, "*", SearchOption.AllDirectories).Length &&
                    files.All(file => CustomProject.ShaFile(file.Key) == file.Value), "Viewing statistics saved or changed project state/files");
                Console.WriteLine("PASS volume statistics WPF distinct-value frequencies, repeated/cross-ID/cross-difficulty counts, no extrema/average columns, scope/AUTO/name/decimal/hex-ID/lane filters, rendered values/counts, unsaved volume and Hook mappings, read-only document/bank/history/files");
            }
            finally
            {
                typeof(Editor).GetField("project", Private).SetValue(editor, null);
                project.Document.MarkSaved();
                owner.Close();
                if (ownApp) app.Shutdown();
            }
        }

        static SoundBank Bank(bool strings)
        {
            var pcm = new Pcm(Enumerable.Range(0, 1200).Select(index => (short)(600 * Math.Sin(index / 9.0))).ToArray(), 48000, 1);
            return new SoundBank(DtxAudio.CreateBank(new[]
            {
                new DtxAudio.Sample { Id = 9, Name = "shared-hi", Pan = 64, Pcm = pcm },
                new DtxAudio.Sample { Id = 10, Name = "pedal", Pan = 64, Pcm = pcm },
                new DtxAudio.Sample { Id = 11, Name = "automatic", Pan = 64, Pcm = pcm }
            }, strings), true, strings ? "strings.va3" : "drum.va3");
        }

        static void Add(Sequence sequence, SequenceBlock block, uint tick, int lane, uint sound, byte volume, bool automatic)
        {
            block.Events = block.Replace(null, block.Edit(null, tick, lane, automatic, sound, volume, 0, 0,
                WailDirection.None, new BeatGrid(sequence, block)));
        }

        static object[] Rows(DataGrid grid)
        { return grid.ItemsSource.Cast<object>().ToArray(); }

        static T View<T>(object row, string property)
        { return (T)row.GetType().GetProperty(property).GetValue(row, null); }

        static object Track(DataGrid grid, string part, string lanePrefix, int volume)
        { return Rows(grid).Single(row => View<string>(row, "Part") == part && View<string>(row, "Lane").StartsWith(lanePrefix, StringComparison.Ordinal) && View<int>(row, "Volume") == volume); }

        static void CheckStatisticTranslations(string summary)
        {
            string language = CustomLocalization.Language;
            try
            {
                CustomLocalization.SetLanguage("zh-CN");
                Check(CustomLocalization.T(summary) == summary && CustomLocalization.T("出现次数") == "出现次数", "Chinese frequency labels changed their source text");
                CustomLocalization.SetLanguage("en-US");
                Check(CustomLocalization.T("音量值") == "Volume level" && CustomLocalization.T("出现次数") == "Occurrences" &&
                    CustomLocalization.T("Hook 音量（值 × 次数）") == "Hook levels (value × count)", "English frequency column labels were not translated");
                Check(CustomLocalization.T(summary) == "1 difficulties · 3 lanes · 4 lane/sound groups · 4 volume levels · 6 notes · Zero 0 · Old DTX capped 1 · Above 127 0 · Bank notices 0",
                    "English frequency summary lost its distinct-value or occurrence totals");
                CustomLocalization.SetLanguage("ja-JP");
                Check(CustomLocalization.T("音量值") == "音量値" && CustomLocalization.T("出现次数") == "出現回数" &&
                    CustomLocalization.T("Hook 音量（值 × 次数）") == "Hook 音量（値 × 回数）", "Japanese frequency column labels were not translated");
                Check(CustomLocalization.T(summary) == "1 難易度 · 3 レーン · 4 音色グループ · 4 種類の音量 · 6 ノーツ · 音量ゼロ 0 · 旧 DTX 上限処理 1 · 127 超過 0 · バンク注意 0",
                    "Japanese frequency summary lost its distinct-value or occurrence totals");
            }
            finally { CustomLocalization.SetLanguage(language); }
        }

        static void CheckCell(Window dialog, DataGrid grid, object row, string path, string expected)
        {
            var column = grid.Columns.OfType<DataGridTextColumn>().Single(item =>
            {
                var binding = item.Binding as Binding;
                return binding != null && binding.Path != null && binding.Path.Path == path;
            });
            grid.ScrollIntoView(row, column);
            dialog.UpdateLayout();
            grid.UpdateLayout();
            var cell = column.GetCellContent(row) as TextBlock;
            Check(cell != null && cell.Text == expected,
                "Rendered volume statistics cell " + path + " should show " + expected + ", got " + (cell == null ? "no text cell" : cell.Text));
        }

        static void SavePreview(Window dialog, string output)
        {
            var visual = (FrameworkElement)dialog.Content;
            dialog.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            // The content has a transparent background; include the window's white backdrop.
            var backdrop = new DrawingVisual();
            using (var drawing = backdrop.RenderOpen()) drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, visual.ActualWidth, visual.ActualHeight));
            bitmap.Render(backdrop);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(output)) encoder.Save(stream);
        }

        static CustomVolumeStatistics.Row Stats(object row)
        {
            var direct = row as CustomVolumeStatistics.Row;
            if (direct != null) return direct;
            var property = row.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(item => item.PropertyType == typeof(CustomVolumeStatistics.Row));
            if (property != null) return (CustomVolumeStatistics.Row)property.GetValue(row, null);
            var field = row.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(item => item.FieldType == typeof(CustomVolumeStatistics.Row));
            if (field != null) return (CustomVolumeStatistics.Row)field.GetValue(row);
            throw new InvalidDataException("Tone statistics view did not retain its source statistics row");
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var nested in Descendants(child)) yield return nested;
        }

        static T Find<T>(DependencyObject root, string name) where T : FrameworkElement
        {
            var control = Descendants(root).OfType<T>().SingleOrDefault(item => item.Name == name);
            Check(control != null, "Missing volume statistics control " + name);
            return control;
        }

        static void Dialog(Editor editor, Window owner, Action<Window> inspect)
        {
            Exception failure = null;
            var queued = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var dialog = owner.OwnedWindows.OfType<Window>().SingleOrDefault(window => window.IsVisible && window.Title == "音色音量统计");
                try
                {
                    Check(dialog != null, "Volume statistics window did not open");
                    Check(dialog.Content is DockPanel, "Volume statistics layout was not a DockPanel");
                    inspect(dialog);
                }
                catch (Exception error) { failure = error; }
                finally { if (dialog != null) dialog.Close(); }
            }));
            typeof(Editor).GetMethod("ShowVolumeStatistics", Private).Invoke(editor, null);
            Check(queued.Status == DispatcherOperationStatus.Completed, "Volume statistics window did not process its test interaction");
            if (failure != null) throw failure;
        }
    }
}
