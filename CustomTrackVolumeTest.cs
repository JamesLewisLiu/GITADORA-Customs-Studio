using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomTrackVolumeTest
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        static void Check(bool value, string message)
        { if (!value) throw new InvalidDataException(message); }

        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Track volume test output already exists: " + root);
            Directory.CreateDirectory(root);
            var project = CustomProject.CreateBlank(Path.Combine(root, "project"), "Track volume", "Studio", 20042, 0, 120, 4);
            project.Document.Sequence = Sequence.New(true, 0, 20042, 120, 4, false).AddDifficulty(0, 3, null, false);
            var basic = project.Document.Sequence.Blocks.Single(block => block.Editable && block.Level == 1);
            var extreme = project.Document.Sequence.Blocks.Single(block => block.Editable && block.Level == 3);
            Add(project.Document.Sequence, basic, 300, 2, 127, false);
            Add(project.Document.Sequence, basic, 600, 0, 80, false);
            Add(project.Document.Sequence, basic, 150, 255, 77, true);
            Add(project.Document.Sequence, extreme, 450, 2, 50, false);
            Add(project.Document.Sequence, extreme, 600, 1, 65, false);
            project.Document.SoundBanks[0] = new SoundBank(DtxAudio.CreateBank(new[] { new DtxAudio.Sample { Id = 9, Name = "shared",
                Pan = 64, Pcm = new Pcm(Enumerable.Range(0, 2400).Select(i => (short)(900 * Math.Sin(i / 4.0))).ToArray(), 48000, 1) } }, false), true, "shared.va3");
            project.Save(false);
            var original = project.Document.Sequence.Blocks.Where(block => block.Editable).Select(block => block.Events).ToArray();
            byte[] bank = (byte[])project.Document.SoundBanks[0].Bytes.Clone();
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
                Dialog(editor, owner, panel =>
                {
                    Configure(panel, 2, true, false, 0);
                }, false);
                Check(!project.HasChanges() && project.Document.Sequence.Blocks.Where(block => block.Editable).Select((block, i) =>
                    block.Events.SelectMany(note => note.Bytes).SequenceEqual(original[i].SelectMany(note => note.Bytes))).All(value => value),
                    "Cancelled track volume editing modified the project");

                Dialog(editor, owner, panel =>
                {
                    Configure(panel, 2, true, false, 100);
                    Check(panel.Children.OfType<TextBlock>().Any(text => text.Text.Contains("将修改 2 个")), "Batch preview did not count both difficulties");
                }, true);
                Check(Volume(basic, 2) == 100 && Volume(extreme, 2) == 100 && Volume(basic, 0) == 80 &&
                    basic.Volume(basic.Events.Single(note => basic.IsNote(note) && basic.Auto(note))) == 77,
                    "Bulk lane edit did not target only BD across the chosen instrument");
                Check(project.Document.SoundBanks[0].Bytes.SequenceEqual(bank), "Track volume editing modified a shared VA3 sound");
                foreach (var block in new[] { basic, extreme })
                    for (int i = 0; i < block.Events.Length; i++)
                        Check(original[block == basic ? 0 : 1][i].Bytes.Where((value, at) => at != 45)
                            .SequenceEqual(block.Events[i].Bytes.Where((value, at) => at != 45)), "Bulk edit changed fields other than Volume");
                project.Save(false);
                var reopened = CustomProject.Open(project.Root, false);
                Check(reopened.Document.Sequence.Blocks.Where(block => block.Editable).All(block => Volume(block, 2) == 100), "Track volumes did not survive save/reopen");
                History(editor, false);
                Check(Volume(basic, 2) == 127 && Volume(extreme, 2) == 50 && project.Document.Dirty, "One undo did not restore every affected difficulty");
                History(editor, true);
                Check(Volume(basic, 2) == 100 && Volume(extreme, 2) == 100 && !project.Document.Dirty, "One redo did not restore the saved batch");

                Dialog(editor, owner, panel => Configure(panel, 0, false, true, 200), true);
                Check(Volume(basic, 0) == 127 && Volume(extreme, 2) == 100, "SQ3 percentage mode exceeded its native 127 limit or changed another difficulty");
                Dialog(editor, owner, panel => Configure(panel, CustomTrackVolume.Automatic, true, false, 0), true);
                Check(basic.Volume(basic.Events.Single(note => basic.IsNote(note) && basic.Auto(note))) == 0 && Volume(basic, 0) == 127,
                    "AUTO-only editing affected playable notes");
                History(editor, false);
                Check(basic.Volume(basic.Events.Single(note => basic.IsNote(note) && basic.Auto(note))) == 77, "Undo did not restore AUTO volume");
                project.Save(false);
                Check(CustomProject.Open(project.Root, false).Document.Sequence.Blocks.Where(block => block.Editable && block.Level == 1)
                    .Select(block => Volume(block, 0)).Single() == 127, "Percentage track volume did not persist");
                Offsets(editor, owner, project, basic, extreme, bank);
                OtherFormats();
                Console.WriteLine("PASS track volume fixed/percent/offset modes, add/subtract validation and limits, cancel, multi-difficulty undo/redo and reopen, shared VA3/other lane/AUTO isolation, SQ2/SQ3/GF matching");
            }
            finally
            {
                typeof(Editor).GetField("project", Private).SetValue(editor, null);
                project.Document.MarkSaved();
                owner.Close();
                if (ownApp) app.Shutdown();
            }
        }

        static void Offsets(Editor editor, Window owner, CustomProject project, SequenceBlock basic, SequenceBlock extreme, byte[] bank)
        {
            // Return to the original varied volumes so offsets must preserve the difference between difficulties.
            History(editor, false);
            History(editor, false);
            Check(Volume(basic, 2) == 127 && Volume(extreme, 2) == 50 && Volume(basic, 0) == 80, "Offset fixture did not restore original lane volumes");
            project.Save(false);
            byte[] unchanged = project.Document.Sequence.Encode();
            var events = new[] { basic.Events, extreme.Events };
            var files = Directory.GetFiles(project.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, CustomProject.ShaFile);
            Dialog(editor, owner, panel =>
            {
                ConfigureMode(panel, 2, true, 2, "100");
                var plus = Find<Button>(panel, "trackVolumeAdd");
                var minus = Find<Button>(panel, "trackVolumeSubtract");
                Check(plus.Visibility == Visibility.Visible && minus.Visibility == Visibility.Visible &&
                    Find<Button>(panel, "trackVolumeApply").Visibility == Visibility.Collapsed &&
                    (string)plus.Content == "加" && (string)minus.Content == "减" && (string)Find<Button>(panel, "trackVolumeCancel").Content == "取消调整",
                    "Offset mode did not show the requested Add/Subtract/Cancel controls");
                string preview = Find<TextBlock>(panel, "trackVolumePreview").Text;
                Check(preview.Contains("50–127") && preview.Contains("0–27") && preview.Contains("加") && preview.Contains("减"),
                    "Offset preview did not show original and both add/subtract ranges");
                OffsetTranslations(preview, false);
                SaveVisual(Window.GetWindow(panel), Path.Combine(Path.GetDirectoryName(project.Root), "offset-preview.png"));
                foreach (string invalid in new[] { "", "-100", "1.5", "invalid", "2147483648" })
                {
                    Find<TextBox>(panel, "trackVolumeValue").Text = invalid;
                    Check(!plus.IsEnabled && !minus.IsEnabled, "Offset accepted an invalid unsigned integer: " + invalid);
                }
                Find<TextBox>(panel, "trackVolumeValue").Text = "0";
                Check(!plus.IsEnabled && !minus.IsEnabled, "A zero offset enabled a no-op adjustment");
                OffsetTranslations(Find<TextBlock>(panel, "trackVolumePreview").Text, true);
                Find<TextBox>(panel, "trackVolumeValue").Text = Int32.MaxValue.ToString();
                Check(plus.IsEnabled && minus.IsEnabled, "A supported large offset overflowed or was rejected");
            }, "trackVolumeCancel");
            Check(unchanged.SequenceEqual(project.Document.Sequence.Encode()) && !project.HasChanges() &&
                files.Count == Directory.GetFiles(project.Root, "*", SearchOption.AllDirectories).Length &&
                files.All(file => CustomProject.ShaFile(file.Key) == file.Value), "Cancelling relative adjustment changed source state or project files");

            Dialog(editor, owner, panel => ConfigureMode(panel, 2, true, 2, "100"), "trackVolumeSubtract");
            Check(Volume(basic, 2) == 27 && Volume(extreme, 2) == 0 && Volume(basic, 0) == 80 && Volume(extreme, 1) == 65 &&
                basic.Volume(basic.Events.Single(note => basic.IsNote(note) && basic.Auto(note))) == 77,
                "Subtract 100 did not preserve dynamics, scope, other lanes or AUTO");
            Check(project.Document.SoundBanks[0].Bytes.SequenceEqual(bank), "An offset changed the shared sound library");
            foreach (var block in new[] { basic, extreme })
                for (int i = 0; i < block.Events.Length; i++)
                    Check(events[block == basic ? 0 : 1][i].Bytes.Where((value, at) => at != 45)
                        .SequenceEqual(block.Events[i].Bytes.Where((value, at) => at != 45)), "An offset changed a non-volume event field");
            project.Save(false);
            var reopened = CustomProject.Open(project.Root, false);
            Check(Volume(reopened.Document.Sequence.Blocks.Single(block => block.Editable && block.Level == 1), 2) == 27 &&
                Volume(reopened.Document.Sequence.Blocks.Single(block => block.Editable && block.Level == 3), 2) == 0,
                "Relative subtraction did not survive save/reopen");
            History(editor, false);
            Check(Volume(basic, 2) == 127 && Volume(extreme, 2) == 50, "One undo did not restore the entire relative subtraction");
            History(editor, true);
            Check(Volume(basic, 2) == 27 && Volume(extreme, 2) == 0 && !project.HasChanges(), "One redo did not restore the saved relative subtraction");
            Dialog(editor, owner, panel => ConfigureMode(panel, 2, true, 2, "100"), "trackVolumeAdd");
            Check(Volume(basic, 2) == 127 && Volume(extreme, 2) == 100, "Add 100 used a fixed value or did not clamp at 127");
            History(editor, false);
            Check(Volume(basic, 2) == 27 && Volume(extreme, 2) == 0, "Undo did not restore the offset values before addition");
            History(editor, true);
            Check(Volume(basic, 2) == 127 && Volume(extreme, 2) == 100, "Redo did not restore the offset addition");

            Dialog(editor, owner, panel =>
            {
                ConfigureMode(panel, 2, false, 2, "100");
                Check(!Find<Button>(panel, "trackVolumeAdd").IsEnabled && Find<Button>(panel, "trackVolumeSubtract").IsEnabled,
                    "A lane already at the upper limit enabled a no-op addition");
            }, "trackVolumeCancel");
            Dialog(editor, owner, panel => ConfigureMode(panel, CustomTrackVolume.Automatic, true, 2, "100"), "trackVolumeSubtract");
            Check(basic.Volume(basic.Events.Single(note => basic.IsNote(note) && basic.Auto(note))) == 0 && Volume(basic, 2) == 127 &&
                Volume(extreme, 2) == 100, "AUTO offset leaked into playable notes");
            Dialog(editor, owner, panel =>
            {
                ConfigureMode(panel, CustomTrackVolume.Automatic, true, 2, "100");
                Check(!Find<Button>(panel, "trackVolumeSubtract").IsEnabled && Find<Button>(panel, "trackVolumeAdd").IsEnabled,
                    "A lane already at zero enabled a no-op subtraction");
            }, "trackVolumeCancel");
            History(editor, false);
            Dialog(editor, owner, panel => ConfigureMode(panel, CustomTrackVolume.AllPlayable, false, 2, "10"), "trackVolumeSubtract");
            Check(Volume(basic, 2) == 117 && Volume(basic, 0) == 70 && Volume(extreme, 2) == 100 &&
                basic.Volume(basic.Events.Single(note => basic.IsNote(note) && basic.Auto(note))) == 77,
                "All-playable offset did not isolate the current difficulty and AUTO");
            project.Save(false);
            Check(Volume(CustomProject.Open(project.Root, false).Document.Sequence.Blocks.Single(block => block.Editable && block.Level == 1), 0) == 70,
                "The final all-lane offset did not persist");
        }

        static void OtherFormats()
        {
            foreach (bool modern in new[] { false, true })
            {
                var sequence = Sequence.New(modern, 1, 91, 120, 4, false);
                var block = sequence.Blocks.Single(chart => chart.Editable);
                Add(sequence, block, 200, 1, 70, false);
                Add(sequence, block, 300, 3, 80, false);
                var before = block.Events;
                var after = CustomTrackVolume.Change(block, 3, true, 200);
                Check(after.Where(block.IsNote).Select(block.Volume).SequenceEqual(new byte[] { 70, (byte)(modern ? 127 : 160) }), "Guitar combination lane matching or native limit was incorrect");
                int volumeOffset = modern ? 45 : 12;
                Check(before.SelectMany(note => note.Bytes.Where((value, at) => at != volumeOffset))
                    .SequenceEqual(after.SelectMany(note => note.Bytes.Where((value, at) => at != volumeOffset))), "SQ2/SQ3 batch edit changed event payloads");
            }
            Check(CustomTrackVolume.Value(200, true, 200) == 127 && CustomTrackVolume.Value(100, true, 80) == 80 &&
                CustomTrackVolume.Value(0, true, 400) == 0, "Track volume percentage rounding or saturation was incorrect");
            Check(CustomTrackVolume.Offset(50, 100) == 127 && CustomTrackVolume.Offset(127, -100) == 27 &&
                CustomTrackVolume.Offset(50, -100) == 0 && CustomTrackVolume.Offset(77, 0) == 77 &&
                CustomTrackVolume.Offset(77, Int32.MaxValue) == 127 && CustomTrackVolume.Offset(77, Int32.MinValue) == 0 &&
                CustomTrackVolume.Offset(200, 100, 255) == 255, "Relative volume arithmetic overflowed or violated native/legacy limits");
            foreach (bool modern in new[] { false, true })
            {
                var sequence = Sequence.New(modern, 1, 92, 120, 4, false);
                var block = sequence.Blocks.Single(chart => chart.Editable);
                Add(sequence, block, 200, 1, 70, false);
                Add(sequence, block, 300, 3, 80, false);
                Add(sequence, block, 400, 3, 77, true);
                var before = block.Events.SelectMany(note => note.Bytes).ToArray();
                var after = CustomTrackVolume.ChangeOffset(block, 3, 100);
                Check(after.Where(block.IsNote).Select(block.Volume).SequenceEqual(new byte[] { 70, (byte)(modern ? 127 : 180), 77 }),
                    "Offset matching did not distinguish a GF chord, another lane and AUTO");
                int offset = modern ? 45 : 12;
                Check(block.Events.SelectMany(note => note.Bytes.Where((value, at) => at != offset))
                    .SequenceEqual(after.SelectMany(note => note.Bytes.Where((value, at) => at != offset))) &&
                    block.Events.SelectMany(note => note.Bytes).SequenceEqual(before), "Offset helper modified source bytes or non-volume payload");
            }
        }

        static void Add(Sequence sequence, SequenceBlock block, uint tick, int lane, byte volume, bool automatic)
        {
            var note = block.Edit(null, tick, lane, automatic, 9, volume, block.Strings ? 40u : 0, 0, WailDirection.None, new BeatGrid(sequence, block));
            if (block.Modern) note.Bytes[47] = 165;
            block.Events = block.Replace(null, note);
        }

        static byte Volume(SequenceBlock block, int lane)
        { return block.Volume(block.Events.Single(note => block.IsNote(note) && !block.Auto(note) && block.Lane(note) == lane)); }

        static void History(Editor editor, bool forward)
        { typeof(Editor).GetMethod("History", Private).Invoke(editor, new object[] { forward }); }

        static void Configure(Panel panel, int lane, bool allDifficulties, bool percentage, int value)
        { ConfigureMode(panel, lane, allDifficulties, percentage ? 1 : 0, value.ToString()); }

        static void ConfigureMode(Panel panel, int lane, bool allDifficulties, int mode, string value)
        {
            var choices = panel.Children.OfType<ComboBox>().ToArray();
            choices[0].SelectedItem = choices[0].Items.Cast<LaneChoice>().Single(item => item.Number == lane);
            choices[1].SelectedIndex = allDifficulties ? 1 : 0;
            choices[2].SelectedIndex = mode;
            Find<TextBox>(panel, "trackVolumeValue").Text = value;
        }

        static void Dialog(Editor editor, Window owner, Action<Panel> configure, bool apply)
        { Dialog(editor, owner, configure, apply ? "trackVolumeApply" : "trackVolumeCancel"); }

        static T Find<T>(Panel panel, string name) where T : FrameworkElement
        {
            var direct = panel.Children.OfType<T>().FirstOrDefault(control => control.Name == name);
            if (direct != null) return direct;
            return panel.Children.OfType<Panel>().Select(child => Find<T>(child, name)).FirstOrDefault(control => control != null);
        }

        static void OffsetTranslations(string preview, bool zero)
        {
            string language = CustomLocalization.Language;
            try
            {
                CustomLocalization.SetLanguage("en-US");
                string english = "2 difficulties · 2 matching notes · Current levels 50–127" + Environment.NewLine +
                    (zero ? "Add 0: 50–127 · 0 changes · 0 capped at maximum" : "Add 100: 127–127 · 1 changes · 2 capped at maximum") + Environment.NewLine +
                    (zero ? "Subtract 0: 50–127 · 0 changes · 0 capped at zero" : "Subtract 100: 0–27 · 2 changes · 1 capped at zero") +
                    (zero ? Environment.NewLine + "An amount of 0 leaves volumes unchanged." : "");
                Check(CustomLocalization.T(preview) == english, "English offset translation lost a range, limit count or zero suffix");
                Check(CustomLocalization.T("加") == "Add" && CustomLocalization.T("减") == "Subtract" &&
                    CustomLocalization.T("取消调整") == "Cancel adjustment", "English offset actions were not translated");
                CustomLocalization.SetLanguage("ja-JP");
                string japanese = "2 難易度 · 2 個の対象ノーツ · 現在の音量値 50–127" + Environment.NewLine +
                    (zero ? "0 加算：50–127 · 0 個を変更 · 0 個が上限に到達" : "100 加算：127–127 · 1 個を変更 · 2 個が上限に到達") + Environment.NewLine +
                    (zero ? "0 減算：50–127 · 0 個を変更 · 0 個が下限に到達" : "100 減算：0–27 · 2 個を変更 · 1 個が下限に到達") +
                    (zero ? Environment.NewLine + "値が 0 のため音量は変わりません。" : "");
                Check(CustomLocalization.T(preview) == japanese, "Japanese offset translation lost a range, limit count or zero suffix");
                Check(CustomLocalization.T("加") == "加算" && CustomLocalization.T("减") == "減算" &&
                    CustomLocalization.T("取消调整") == "調整をキャンセル", "Japanese offset actions were not translated");
            }
            finally { CustomLocalization.SetLanguage(language); }
        }

        static void SaveVisual(Window window, string path)
        {
            window.UpdateLayout();
            var content = (FrameworkElement)window.Content;
            int width = Math.Max(1, (int)Math.Ceiling(content.ActualWidth));
            int height = Math.Max(1, (int)Math.Ceiling(content.ActualHeight));
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawRectangle(window.Background ?? Brushes.White, null, new Rect(0, 0, width, height));
                context.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }

        static void Dialog(Editor editor, Window owner, Action<Panel> configure, string action)
        {
            Exception failure = null;
            var queued = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var dialog = owner.OwnedWindows.OfType<Window>().SingleOrDefault(window => window.IsVisible && window.Title == "整轨道音量");
                try
                {
                    Check(dialog != null, "Track volume dialog did not open");
                    var panel = (Panel)dialog.Content;
                    configure(panel);
                    var button = Find<Button>(panel, action);
                    Check(button.IsEnabled, "Requested track volume action was disabled");
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception error) { failure = error; if (dialog != null) dialog.Close(); }
            }));
            typeof(Editor).GetMethod("EditTrackVolumes", Private).Invoke(editor, null);
            Check(queued.Status == DispatcherOperationStatus.Completed, "Track volume dialog did not process its test interaction");
            if (failure != null) throw failure;
        }
    }
}
