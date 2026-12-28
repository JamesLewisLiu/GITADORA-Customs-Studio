using System;
using System.Globalization;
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
    static class CustomToneClipUiTest
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        const int Rate = 48000;

        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Tone UI test output already exists: " + root);
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "Percussion 01.wav");
            var source = Percussion();
            source.WriteWave(path);
            string hash = CustomProject.ShaFile(path);
            bool ownApp = Application.Current == null;
            var app = Application.Current ?? new Application();
            var editor = new Editor();
            var owner = (Window)typeof(Editor).GetField("window", Private).GetValue(editor);
            var doc = (Document)typeof(Editor).GetField("doc", Private).GetValue(editor);
            var chart = (SequenceBlock)typeof(Editor).GetField("chart", Private).GetValue(editor);
            int family = chart.Strings ? 1 : 0;
            var originalBank = doc.SoundBanks[family];
            var existing = Bank(7, chart.Strings);
            var defaults = Bank(8, chart.Strings);
            doc.SoundBanks[family] = existing;
            byte[] initial = (byte[])existing.Bytes.Clone();
            byte[] originalNotes = doc.Sequence.Encode();
            owner.ShowActivated = false;
            owner.ShowInTaskbar = false;
            owner.WindowStartupLocation = WindowStartupLocation.Manual;
            owner.Left = -1600;
            owner.Show();
            try
            {
                Dialog(owner, () => typeof(Editor).GetMethod("OpenSoundBank", Private).Invoke(editor, null), dialog =>
                {
                    var create = VisualChild<Button>(dialog, "createTone");
                    Check(create != null && create.IsVisible && create.IsEnabled, "The VA3 library does not offer audio import.");
                    dialog.Close();
                });

                Func<object> chooseMode = () => typeof(Editor).GetMethod("ChooseToneClipMode", Private).Invoke(editor,
                    new object[] { owner, path });
                object wholeMode = Dialog(owner, chooseMode, dialog =>
                {
                    SavePreview(dialog, Path.Combine(root, "import-mode.png"));
                    Click(dialog, "toneWholeFile");
                });
                object sliceMode = Dialog(owner, chooseMode, dialog => Click(dialog, "toneSliceFile"));
                object cancelMode = Dialog(owner, chooseMode, dialog => Click(dialog, "toneModeCancel"));
                Check(wholeMode is bool && (bool)wholeMode && sliceMode is bool && !(bool)sliceMode && cancelMode == null &&
                    ReferenceEquals(doc.SoundBanks[family], existing), "Import mode selection or cancellation changed the bank.");
                Func<bool, object> edit = whole => typeof(Editor).GetMethod("EditToneClip", Private).Invoke(editor,
                    new object[] { owner, path, defaults, CustomAudio.Read(path), whole });
                Func<object> open = () => edit(false);
                var cancelled = Dialog(owner, open, dialog =>
                {
                    var waveform = Control<CustomToneWaveform>(dialog, "toneWaveform");
                    Check(waveform.ActualWidth > 0 && waveform.ActualHeight > 0, "The loaded WAV did not display a waveform.");
                    var clock = Control<TextBlock>(dialog, "toneTime");
                    string initialTime = clock.Text;
                    waveform.BeginSelection(waveform.XForFrame(Rate / 2));
                    waveform.EndSelection();
                    Check(waveform.StartFrame == Rate / 2 && clock.Text != initialTime && !String.IsNullOrEmpty(clock.Text),
                        "Clicking the ruler did not update the displayed start time.");
                    waveform.BeginSelection(waveform.XForFrame(2 * Rate));
                    waveform.DragSelection(waveform.XForFrame(5 * Rate / 4));
                    waveform.EndSelection();
                    Check(waveform.StartFrame == 5 * Rate / 4 && waveform.FrameCount == 3 * Rate / 4,
                        "A backwards drag did not preserve the selected interval.");
                    int pointer = waveform.StartFrame;
                    waveform.ZoomAt(waveform.XForFrame(pointer), 120);
                    Check(waveform.StartFrame == pointer && waveform.FrameCount == 3 * Rate / 4, "Zoom changed the selection.");
                    waveform.Fit();
                    SavePreview(dialog, Path.Combine(root, "selection.png"));
                    Click(dialog, "toneAdd");
                    Check(Seconds(dialog, "toneStart") == 1.25 && Seconds(dialog, "toneLength") == .75,
                        "The selected waveform interval did not reach the tone settings.");
                    Click(dialog, "toneCancel");
                    Check(dialog.IsVisible && Control<Button>(dialog, "toneAdd").IsVisible,
                        "Cancelling tone settings did not return to waveform selection.");
                    Click(dialog, "toneAll");
                    Check(waveform.StartFrame == 0 && waveform.FrameCount == source.Frames,
                        "Selecting the entire source left audio outside the current range.");
                    Click(dialog, "toneClose");
                });
                Check(cancelled == null && ReferenceEquals(doc.SoundBanks[family], existing) && !existing.Dirty &&
                    existing.Bytes.SequenceEqual(initial), "Cancellation changed the VA3 bank.");

                var accepted = Dialog(owner, open, dialog =>
                {
                    Click(dialog, "toneAdd");
                    var waveform = Control<CustomToneWaveform>(dialog, "toneWaveform");
                    var id = Control<TextBox>(dialog, "toneId");
                    var gain = Control<TextBox>(dialog, "toneVolume");
                    var start = Control<TextBox>(dialog, "toneStart");
                    var length = Control<TextBox>(dialog, "toneLength");
                    uint suggested;
                    Check(SoundBank.TryId(id.Text, out suggested) && suggested > 0 && suggested < 0xfff0 &&
                        existing.Find(suggested) == null && defaults.Find(suggested) == null, "The suggested ID is unavailable.");
                    foreach (var value in new[] { "7", "8", "0", "0xFFF0", "65536", "invalid" }) Reject(dialog, id, value);
                    id.Text = "21";
                    foreach (var value in new[] { "-1", "128", "" }) Reject(dialog, gain, value);
                    gain.Text = "96";
                    foreach (var value in new[] { "-0.1", "4", "NaN" }) Reject(dialog, start, value);
                    start.Text = "0.25";
                    foreach (var value in new[] { "0", "-1", "3", "NaN" }) Reject(dialog, length, value);
                    length.Text = "0.125";
                    var name = Control<TextBox>(dialog, "toneName");
                    name.Text = "Kick 02";
                    name.Focus();
                    dialog.UpdateLayout();
                    Check(waveform.StartFrame == Rate / 4 && waveform.FrameCount == Rate / 8, "Typed times did not update the waveform.");
                    Check(ReferenceEquals(doc.SoundBanks[family], existing) && existing.Bytes.SequenceEqual(initial),
                        "Editing settings committed audio before Save.");
                    SavePreview(dialog, Path.Combine(root, "settings.png"));
                    Click(dialog, "toneSave");
                });
                var bank = doc.SoundBanks[family];
                var sample = bank.Find(21);
                Check(accepted is int && (int)accepted == 21 && bank.Dirty && sample != null && sample.Name == "Kick 02" && bank.RawVolume(sample) == 96 &&
                    sample.Channels == 2 && sample.Rate == Rate && bank.Find(7) != null, "Save did not add the requested stereo sample.");
                byte[] expected = Adpcm.Encode(new Pcm(source.Samples.Skip(Rate / 2).Take(Rate / 4).ToArray(), Rate, 2));
                Check(sample.Size == expected.Length && expected.SequenceEqual(bank.Bytes.Skip(sample.Offset).Take(sample.Size)),
                    "The saved VA3 audio does not match the chosen interval.");
                var lastId = Dialog(owner, open, dialog =>
                {
                    var waveform = Control<CustomToneWaveform>(dialog, "toneWaveform");
                    Click(dialog, "toneAdd");
                    var keepOpen = Control<CheckBox>(dialog, "toneContinue");
                    Check(keepOpen.IsChecked == false, "Single-tone save should be the initial mode.");
                    keepOpen.IsChecked = true;
                    var id = Control<TextBox>(dialog, "toneId");
                    var volume = Control<TextBox>(dialog, "toneVolume");
                    var length = Control<TextBox>(dialog, "toneLength");
                    id.Text = "22";
                    volume.Text = "76";
                    length.Text = "0.25";
                    Click(dialog, "toneSave");
                    Check(dialog.IsVisible && Control<Button>(dialog, "toneAdd").IsVisible && waveform.StartFrame == Rate / 4,
                        "Saving the first of several sounds did not advance to the next selection.");
                    Click(dialog, "toneAdd");
                    uint suggested;
                    Check(keepOpen.IsChecked == true && SoundBank.TryId(id.Text, out suggested) && suggested != 22 &&
                        suggested > 0 && suggested < 0xfff0 && bank.Find(suggested) == null && defaults.Find(suggested) == null,
                        "Continuing did not keep the mode or suggest an available ID.");
                    Reject(dialog, id, "22");
                    id.Text = "23";
                    length.Text = "0.25";
                    Click(dialog, "toneSave");
                    Check(dialog.IsVisible && waveform.StartFrame == Rate / 2 && Control<Button>(dialog, "toneAdd").IsVisible,
                        "Saving the second sound did not advance the source cursor.");
                    Click(dialog, "toneAdd");
                    Click(dialog, "toneCancel");
                    Click(dialog, "toneClose");
                });
                var combined = doc.SoundBanks[family];
                Check(lastId is int && (int)lastId == 23 && new uint[] { 7, 21, 22, 23 }.All(number => combined.Find(number) != null) &&
                    combined.RawVolume(combined.Find(22)) == 76 && combined.Find(22).Size == Rate / 4 && combined.Find(23).Size == Rate / 4,
                    "Closing after multiple saves lost a tone, its volume, or the last selected ID.");
                var declined = Dialog(owner, () => edit(true), dialog =>
                {
                    var start = Control<TextBox>(dialog, "toneStart");
                    var length = Control<TextBox>(dialog, "toneLength");
                    Check(Control<Button>(dialog, "toneSave").IsVisible && start.IsReadOnly && length.IsReadOnly &&
                        Seconds(dialog, "toneStart") == 0 && Seconds(dialog, "toneLength") == 3,
                        "Whole-file import did not start in settings with a locked full duration.");
                    Click(dialog, "toneCancel");
                });
                Check(declined == null && ReferenceEquals(doc.SoundBanks[family], combined),
                    "Cancelling whole-file import committed a tone.");
                var fullId = Dialog(owner, () => edit(true), dialog =>
                {
                    Control<TextBox>(dialog, "toneId").Text = "29";
                    Control<TextBox>(dialog, "toneVolume").Text = "91";
                    SavePreview(dialog, Path.Combine(root, "whole-file.png"));
                    Click(dialog, "toneSave");
                });
                var complete = doc.SoundBanks[family];
                var full = complete.Find(29);
                Check(fullId is int && (int)fullId == 29 && full != null && complete.RawVolume(full) == 91 &&
                    full.Size == source.Frames && Adpcm.Encode(source).SequenceEqual(complete.Bytes.Skip(full.Offset).Take(full.Size)) &&
                    complete.Find(23) != null, "Whole-file import truncated audio or replaced an existing tone.");
                Check(CustomProject.ShaFile(path) == hash && existing.Bytes.SequenceEqual(initial) && doc.Sequence.Encode().SequenceEqual(originalNotes),
                    "Creating a tone modified its input WAV, prior VA3 or chart.");
                Console.WriteLine("PASS tone editor WPF entry and mode prompt, exact whole-file and selected audio, click/drag/zoom, settings, invalid input, cancel, continuous clips and bank isolation");
            }
            finally
            {
                doc.SoundBanks[family] = originalBank;
                owner.Close();
                if (ownApp) app.Shutdown();
            }
        }

        static Pcm Percussion()
        {
            var samples = new short[Rate * 3 * 2];
            var random = new Random(41);
            for (int frame = 0; frame < samples.Length / 2; frame++)
            {
                int beat = frame / (Rate / 4);
                double time = (frame % (Rate / 4)) / (double)Rate;
                double gain = (beat % 4 == 1 ? 1 : beat % 4 == 3 ? 0.62 : 0.26) * Math.Exp(-time * (beat % 3 == 0 ? 52 : 19));
                double hit = Math.Sin(2 * Math.PI * (127 - time * 140) * time) + (random.NextDouble() - .5) * .7;
                samples[2 * frame] = (short)(hit * gain * 21000);
                samples[2 * frame + 1] = (short)(hit * gain * 16000);
            }
            return new Pcm(samples, Rate, 2);
        }

        static SoundBank Bank(int id, bool strings)
        {
            var tone = new DtxAudio.Sample { Id = id, Pan = 64, Name = "Existing", Pcm = new Pcm(new short[500], Rate, 1) };
            return new SoundBank(DtxAudio.CreateBank(new[] { tone }, strings), true, "test.va3");
        }

        static object Dialog(Window owner, Func<object> open, Action<Window> inspect)
        {
            Exception failure = null;
            var queued = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var dialog = owner.OwnedWindows.OfType<Window>().SingleOrDefault(item => item.IsVisible);
                try
                {
                    Check(dialog != null, "Expected a modal sound editor.");
                    dialog.UpdateLayout();
                    inspect(dialog);
                    Check(!dialog.IsVisible, "The sound editor did not close after the last action.");
                }
                catch (Exception error) { failure = error; if (dialog != null && dialog.IsVisible) dialog.Close(); }
            }));
            object result = open();
            Check(queued.Status == DispatcherOperationStatus.Completed, "The modal sound editor interaction did not run.");
            if (failure != null) throw failure;
            return result;
        }

        static T VisualChild<T>(DependencyObject element, string name) where T : FrameworkElement
        {
            var control = element as T;
            if (control != null && control.Name == name) return control;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            {
                var match = VisualChild<T>(VisualTreeHelper.GetChild(element, i), name);
                if (match != null) return match;
            }
            return null;
        }

        static T Control<T>(Window dialog, string name) where T : FrameworkElement
        {
            var control = dialog.FindName(name) as T ?? VisualChild<T>(dialog, name);
            Check(control != null, "Missing control: " + name);
            return control;
        }

        static void Click(Window dialog, string name)
        {
            var button = Control<Button>(dialog, name);
            Check(button.IsEnabled && button.IsVisible, "Disabled or hidden action: " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (dialog.IsVisible) dialog.UpdateLayout();
        }

        static void Reject(Window dialog, TextBox field, string value)
        {
            field.Text = value;
            var save = Control<Button>(dialog, "toneSave");
            if (save.IsEnabled) Click(dialog, "toneSave");
            Check(dialog.IsVisible, "The clip editor accepted invalid input for " + field.Name + ": " + value);
        }

        static double Seconds(Window dialog, string field)
        { return Double.Parse(Control<TextBox>(dialog, field).Text, CultureInfo.InvariantCulture); }

        static void SavePreview(Window dialog, string path)
        {
            dialog.UpdateLayout();
            var content = (FrameworkElement)dialog.Content;
            int width = (int)Math.Ceiling(content.ActualWidth), height = (int)Math.Ceiling(content.ActualHeight);
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(dialog.Background ?? Brushes.White, null, new Rect(0, 0, width, height));
                drawing.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
            }
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }

        static void Check(bool valid, string message)
        { if (!valid) throw new InvalidDataException(message); }
    }
}
