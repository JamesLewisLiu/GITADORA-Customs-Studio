using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class Test
    {
        static void Check(bool condition, string description)
        {
            if (!condition) throw new Exception(description);
        }

        static void PlaceTap(Timeline timeline, uint tick, int lane, bool automatic = false)
        {
            timeline.Place(new NotePlacement { Tick = tick, Lanes = new[] { lane }, Automatic = automatic });
        }

        static void VerifyAudioEncoding()
        {
            // Regression vectors from the exhaustive encoder, including ties at 64,
            // large polarity changes, saturated predictions and an odd final mono sample.
            short[] samples = { 64, 0, 32, 96, 224, 103, 32767, -32768, 32767, 32767, 32767, -32768,
                -32768, -32768, 0, 127, 32000, -32000, 32767, 32767, -32768, -32768, 1234, 0, 32767 };
            var mono = new Pcm(samples, 48000, 1);
            var stereo = new Pcm(samples.Take(24).ToArray(), 48000, 2);
            Check(BitConverter.ToString(Adpcm.Encode(mono)) == "08-00-29-7F-77-7F-C8-50-5F-70-FC-58-60" &&
                BitConverter.ToString(CustomAudio.EncodeBmp(stereo), 32) == "00-00-20-7F-77-7F-FF-04-7F-77-FF-25",
                "ADPCM tie, clipping or channel behavior changed");
        }

        static void VerifyDefaultDrums()
        {
            string[] names = { "CHHf", "SNf", "BDf", "HTTf", "MTTf", "CUPf", "crash1", "LTTf", "FHH" };
            var chart = Sequence.New(true, 0, 91, 120, 8, false).Blocks[1];
            var bank = new Bank(DrumSounds.Bank, false);
            for (int lane = 0; lane < names.Length; lane++)
            {
                var sample = bank.FindModern((uint)DrumSounds.Id(lane));
                Check(sample != null && sample.Name.EndsWith(names[lane], StringComparison.OrdinalIgnoreCase), "Wrong default drum mapping for lane " + lane);
                var seq = Sequence.New(true, 0, 91, 120, 8, false);
                chart = seq.Blocks[1];
                var grid = new BeatGrid(seq, chart);
                var note = chart.Edit(null, 300, lane, false, 0, 127, 0, 0, WailDirection.None, grid);
                var missingAuto = chart.Edit(null, 600, 255, true, 65000, 127, 0, 0, WailDirection.None, grid);
                var pcm = ChartPreview.Render(chart, new[] { note, missingAuto }, null, null, null, CancellationToken.None);
                Check(pcm.Detail.Contains("1 个原版默认鼓音") && pcm.Detail.Contains("1 个缺失自动音色") &&
                    pcm.Frames == 48000 + bank.Decode(sample).Frames && pcm.Samples.Skip(96000).Any(v => v != 0), "Default pad was silent or synthetic");
            }
            Console.WriteLine("9 embedded native DM default voices and missing AUTO suppression PASS");
        }

        static void RoundTrip(byte[] input)
        {
            var original = Sequence.Read(input);
            Check(input.SequenceEqual(original.Encode()), "Unedited export differs");
            foreach (int index in Enumerable.Range(0, original.Blocks.Length).Where(i => original.Blocks[i].Editable))
            {
                var target = original.Blocks[index];
                var grid = new BeatGrid(original, target);
                var notes = target.Events.Where(target.IsNote).ToArray();
                var reference = notes.FirstOrDefault(n => !target.Auto(n));
                uint tick = reference == null ? target.ClampTick(grid.Snap(target.End / 4.0, 4), false) : reference.Tick;
                int lane = target.Strings ? 3 : 1;
                var added = target.Edit(null, tick, lane, false, 13, 91, target.Strings ? 42u : 0, 0,
                    target.Strings ? WailDirection.Up : WailDirection.None, grid);
                var modified = reference == null ? null : target.Edit(reference, reference.Tick, target.Lane(reference),
                    target.Auto(reference), target.Sound(reference), (byte)(target.Volume(reference) ^ 1),
                    target.Length(reference), target.Hold(reference), target.Wailing(reference), grid);
                if (modified != null)
                {
                    Check(reference.Bytes.Zip(modified.Bytes, (a, b) => a != b).Count(x => x) == 1, "Unexpected bytes changed");
                    target.Events = target.Replace(reference, modified);
                }
                target.Events = target.Replace(null, added);
                var reloaded = Sequence.Read(original.Encode());
                var output = reloaded.Blocks[index];
                Check(output.Events.Length == target.Original.Length + 1, "Wrong event count");
                Check(output.Events.Any(item => item.Bytes.SequenceEqual(added.Bytes)), "Inserted event missing");
                foreach (int i in Enumerable.Range(0, reloaded.Blocks.Length).Where(i => i != index))
                {
                    Check(original.Blocks[i].Prefix.SequenceEqual(reloaded.Blocks[i].Prefix), "Unrelated header changed");
                    Check(original.Blocks[i].Events.SelectMany(e => e.Bytes).SequenceEqual(reloaded.Blocks[i].Events.SelectMany(e => e.Bytes)),
                        "Unrelated events changed");
                }
                Check(target.Original.Where(e => !target.IsNote(e)).SelectMany(e => e.Bytes)
                    .SequenceEqual(output.Events.Where(e => !output.IsNote(e)).SelectMany(e => e.Bytes)), "Markers changed");
                target.Events = target.Replace(added, null);
                Check(Sequence.Read(original.Encode()).Blocks[index].Events.Length == target.Original.Length, "Delete failed");
                target.Events = target.Original;
            }
            Check(input.SequenceEqual(original.Encode()), "Restore differs");
        }

        static void DifficultyBlocks(Sequence original)
        {
            var source = original.Blocks.First(b => b.Editable);
            var free = original.AvailableLevels(source.Part);
            Check(free.Length > 0, "Fixture needs an unused difficulty");
            byte[] before = original.Encode();
            var inserted = source.Edit(null, source.ClampTick(source.End / 4, true), source.Strings ? 1 : 0,
                true, 88, 104, 105, 0, WailDirection.None, new BeatGrid(original, source));
            source.Events = source.Replace(null, inserted);
            byte[] edited = original.Encode();
            var copied = original.AddDifficulty(source.Part, free[0], source, true);
            var encoded = copied.Encode();
            var reopened = Sequence.Read(encoded);
            var target = reopened.Blocks.Last();
            Check(Bin.UInt(encoded, 12) == encoded.Length && Bin.UInt(encoded, 24) == original.Blocks.Length + 1,
                "SQ3 directory size after appending a difficulty");
            Check(reopened.MusicId == original.MusicId && target.Part == source.Part && target.Level == free[0] &&
                target.Events.SelectMany(e => e.Bytes).SequenceEqual(source.Events.SelectMany(e => e.Bytes)),
                "Copied difficulty did not preserve the current event payload");
            Check(!ReferenceEquals(copied.Blocks.Last().Events[0].Bytes, source.Events[0].Bytes), "Event bytes shared across difficulties");
            int existingLength = edited.Length - original.Header.Length - original.Footer.Length;
            Check(edited.Skip(original.Header.Length).Take(existingLength).SequenceEqual(encoded.Skip(original.Header.Length).Take(existingLength)),
                "Adding a difficulty changed existing SQ3 blocks");
            var blank = Sequence.Read(original.AddDifficulty(source.Part, free[0], source, false).Encode()).Blocks.Last();
            Check(!blank.Events.Any(blank.IsNote) && blank.End == source.End && blank.Events.SelectMany(e => e.Bytes)
                .SequenceEqual(source.Events.Where(e => !source.IsNote(e)).SelectMany(e => e.Bytes)), "Blank difficulty lost the original play bounds");
            bool duplicate = false;
            try { copied.AddDifficulty(source.Part, free[0], source, true); }
            catch (InvalidDataException) { duplicate = true; }
            Check(duplicate, "Existing difficulty could be overwritten");
            source.Events = source.Original;
            Check(before.SequenceEqual(original.Encode()), "Fixture could not return to the original bytes");
        }

        static void VerifyBank(Document document)
        {
            var block = document.Sequence.Blocks.First(b => b.Editable);
            var read = document.Bank(block);
            Check(read != null, "Expected a real VA3 fixture");
            byte[] bytes = read();
            var bank = new SoundBank(bytes, block.Modern, "fixture.va3");
            var sample = bank.Decoder.Samples.First(s => s.Valid);
            int index = bank.Decoder.Samples.IndexOf(sample);
            int offset = Bin.Int(bytes, 20) + 64 * index;
            int volume = bank.RawVolume(sample), pan = bank.RawPan(sample);
            int gain = volume == 75 ? 76 : 75, balance = pan == 65 ? 64 : 65;
            Check(bank.SetMix(sample, gain, balance) && bank.Dirty && bank.Bytes[offset + 24] == gain &&
                bank.Bytes[offset + 25] == balance && bytes.Take(offset + 24).SequenceEqual(bank.Bytes.Take(offset + 24)) &&
                bytes.Skip(offset + 26).SequenceEqual(bank.Bytes.Skip(offset + 26)), "VA3 mix edited unrelated bytes");

            int channels = block.Strings ? 1 : 2;
            int frames = block.Strings ? 35001 : 7001;
            var raw = Enumerable.Range(0, frames * channels).Select(i => (short)(12000 * Math.Sin(i * 0.12))).ToArray();
            var replacement = new Pcm(raw, 44100, channels);
            var wave = Path.Combine(Path.GetTempPath(), "gfdm-tone-" + Guid.NewGuid().ToString("N") + ".wav");
            try
            {
                replacement.WriteWave(wave);
                bank.Replace(bank.Decoder.Samples[index], Editor.ReadPcmWave(wave));
            }
            finally { File.Delete(wave); }
            var after = new Bank(bank.Bytes, !block.Modern);
            var changed = after.Samples[index];
            var pcm = after.Decode(changed);
            Check(changed.Id == sample.Id && changed.Name == sample.Name && changed.Rate == 44100 && changed.Channels == channels &&
                pcm.Frames >= replacement.Frames && pcm.Frames <= replacement.Frames + 1 &&
                pcm.Samples.Zip(raw, (decoded, expected) => Math.Abs(decoded - expected)).Average() < 800,
                "WAV replacement changed the ID or did not decode back to the imported audio");
            var original = new Bank(bytes, !block.Modern);
            Check(original.Samples.Count == after.Samples.Count, "VA3 replacement changed the number of samples");
            for (int i = 0; i < original.Samples.Count; i++)
            {
                if (i == index) continue;
                var old = original.Samples[i];
                var current = after.Samples[i];
                Check(old.Id == current.Id && old.Valid == current.Valid && old.Size == current.Size && old.Rate == current.Rate &&
                    old.Volume == current.Volume && old.Pan == current.Pan, "A different VA3 sample changed after replacement");
                if (old.Valid)
                    for (int n = 0; n < old.Size; n++)
                        Check(bytes[old.Offset + n] == bank.Bytes[current.Offset + n], "A different VA3 audio payload changed after replacement");
            }

            var export = Path.Combine(Path.GetTempPath(), "gfdm-bank-" + Guid.NewGuid().ToString("N") + ".va3");
            try
            {
                bank.Export(export);
                Check(!bank.Dirty && File.ReadAllBytes(export).SequenceEqual(bank.Bytes), "VA3 export did not match the edited bank");
                var protectedBank = new SoundBank(bytes, block.Modern, "source.va3", export);
                bool refused = false;
                try { protectedBank.Export(export); }
                catch (InvalidDataException) { refused = true; }
                Check(refused, "VA3 export can overwrite the bank currently in use");
            }
            finally { File.Delete(export); }
        }

        static void Fixtures()
        {
            var classicSkin = GameSkin.Embedded(false);
            var modernSkin = GameSkin.Embedded(true);
            Check(Enumerable.Range(0, 3).All(i => classicSkin.Note(true, i) != null) &&
                Enumerable.Range(0, 6).All(i => classicSkin.Note(false, i) != null) && classicSkin.Open != null,
                "SQ2 assets missing from executable");
            Check(Enumerable.Range(0, 5).All(i => modernSkin.Note(true, i) != null && modernSkin.Header(true, i) != null) &&
                Enumerable.Range(0, 9).All(i => modernSkin.Note(false, i) != null && modernSkin.Header(false, i) != null) &&
                modernSkin.Open != null && modernSkin.Wail != null, "SQ3 assets missing from executable");
            var board = GameSkin.EmbeddedImage("gf", "lane-body");
            var judge = GameSkin.EmbeddedImage("gf", "judge-up");
            Check(board != null && board.PixelWidth == 360 && board.PixelHeight == 1080 &&
                judge != null && judge.PixelWidth == 378 && judge.PixelHeight == 60 &&
                GameSkin.EmbeddedImage("gf", "fret-head") != null && GameSkin.EmbeddedImage("gf", "wail-label") != null,
                "Original GF chart artwork missing from executable");
            var drumBody = GameSkin.EmbeddedImage("dm", "lane-body");
            Check(drumBody != null && drumBody.PixelWidth == 782 && drumBody.PixelHeight == 1082 &&
                Enumerable.Range(0, 9).All(i => GameSkin.EmbeddedImage("dm", "pad-" + i.ToString("00")) != null) &&
                GameSkin.EmbeddedImage("dm", "judge") != null, "Original DM chart artwork missing from executable");
            Check(new[] { "up", "down", "front" }.All(direction => GameSkin.EmbeddedImage("gf", "wail-note-" + direction) != null &&
                GameSkin.EmbeddedImage("gf", "judge-" + direction) != null) && GameSkin.EmbeddedImage("gf", "hit-red") == null,
                "Wailing sprites or disabled light pillars are incorrect");
            Check(ScrollSpeed.Choices(true).Count == 40 && ScrollSpeed.Choices(false).Count == 21 &&
                ScrollSpeed.Coefficient(true, false, 10) == 13 && ScrollSpeed.Coefficient(true, true, 10) == 7 &&
                ScrollSpeed.Coefficient(false, true, 20) == 13.67 && ScrollSpeed.Coefficient(false, false, 20) == 23 &&
                ScrollSpeed.Blend(1, 3, ScrollSpeed.TransitionSeconds / 2) == 2, "Native SPEED tables");
            var playbackClock = new PreviewClock();
            playbackClock.Start(0, 0, true);
            double previousPosition = 0, worstStep = 0;
            for (int i = 1; i <= 1200; i++)
            {
                double now = i / 120.0;
                double? sample = i % 2 == 0 ? (double?)Math.Floor(now / 0.032) * 0.032 : null;
                double currentPosition = playbackClock.Update(now, true, sample);
                if (i > 18)
                {
                    double step = currentPosition - previousPosition;
                    Check(step > 0, "Quantized audio stopped or reversed the 120 FPS clock");
                    worstStep = Math.Max(worstStep, step);
                }
                previousPosition = currentPosition;
            }
            Check(worstStep < 0.010 && Math.Abs(previousPosition - 10) < 0.045,
                "120 FPS preview clock drift or visible jumps");
            playbackClock.Start(7.5, 20, true);
            Check(playbackClock.Update(20.01, true, 37.5) == 7.5 &&
                playbackClock.Update(20.02, true, 7.516) == 7.516, "Stale media position after seeking");
            Console.WriteLine("120 FPS clock at 32 ms audio steps: max position change {0:0.00} ms, final drift {1:0.00} ms",
                worstStep * 1000, Math.Abs(previousPosition - 10) * 1000);
            var phrase = new PhraseSection(2, 11803, 2);
            var demoPhrases = new[] { new PhraseSection(1, 0, 1), phrase };
            Check(phrase.NativeTick == 3540 && PhraseTable.CurrentNumber(demoPhrases, 11.799) == 1 &&
                PhraseTable.CurrentNumber(demoPhrases, 11.8) == 2, "Phrase time must follow native truncation");
            for (int type = 0; type < 2; type++)
                for (int part = 0; part < (type == 0 ? 4 : 3); part++)
                {
                    var fixture = Sequence.New(type != 0, part, 42, 123.45, 12, false);
                    Check(fixture.MusicId == 42 && fixture.Blocks[1].Part == part, "Wrong template");
                    RoundTrip(fixture.Encode());
                }
            var demo = Sequence.New(true, 1, 0, 120, 12, true);
            var chart = demo.Blocks[1];
            var grid = new BeatGrid(demo, chart);
            Check(grid.Snap(72, 2) == 75 && grid.Position(75) == 240, "Beat grid error");
            var uneven = Sequence.New(true, 1, 91, 305, 12, false, 4);
            var unevenGrid = new BeatGrid(uneven, uneven.Blocks[1]);
            Check(uneven.Blocks[1].Level == 4 && unevenGrid.Position(unevenGrid.Snap(14, 4), 4) == 120, "Rounded subdivisions drift");
            var subdivisions = Timeline.Subdivisions(unevenGrid, 0, 8).ToArray();
            Check(subdivisions.Length == 7 && Math.Abs(subdivisions[3] - unevenGrid.Span(0) / 2) < 0.001,
                "1/32 grid must keep all seven divisions, including the midpoint");
            var modernDrum = Sequence.New(true, 0, 6, 120, 8, false).Blocks[1];
            var classicDrum = Sequence.New(false, 0, 6, 120, 8, false).Blocks[1];
            Check(Timeline.LaneOrder(modernDrum).SequenceEqual(new[] { 6, 0, 8, 1, 3, 2, 4, 7, 5 }) &&
                Timeline.LaneOrder(classicDrum).SequenceEqual(Enumerable.Range(0, 6)), "Drum lane order");
            var held = chart.Events.First(n => chart.IsNote(n) && chart.Hold(n) > 0);
            var moved = chart.Edit(held, 3000, chart.Lane(held), chart.Auto(held), chart.Sound(held), chart.Volume(held), 120, 120, WailDirection.Up, grid);
            Check(chart.Hold(moved) == 120 && chart.Length(moved) == 120 && chart.Wail(moved) &&
                Bin.UInt(moved.Bytes, 16) == 9600 && Bin.UInt(moved.Bytes, 20) == 384, "SQ3 timing fields");
            var down = chart.Edit(moved, moved.Tick, chart.OpenLane, false, 15, 100, 120, 120, WailDirection.Down, grid);
            Check(chart.Wailing(down) == WailDirection.Down && (down.Bytes[50] & 3) == 3 &&
                down.Bytes[49] == 2 && chart.IsOpen(chart.Lane(down)) && down.Bytes[48] == 0,
                "SQ3 down Wailing and OPEN bitmask");
            var unknownBytes = (byte[])down.Bytes.Clone();
            unknownBytes[49] = 127;
            var unknown = new Event(unknownBytes);
            var preserved = chart.Edit(unknown, unknown.Tick, chart.OpenLane, false, 15, 90, 120, 120, chart.Wailing(unknown), grid);
            Check(chart.Wailing(unknown) == WailDirection.Unknown && preserved.Bytes[49] == 127, "Unknown Wailing bytes must be preserved");
            chart.XgWailing = true;
            var front = chart.Edit(down, down.Tick, chart.OpenLane, false, 15, 100, 120, 120, WailDirection.Front, grid);
            Check(front.Bytes[49] == 1 && chart.Wailing(front) == WailDirection.Front, "XG2 front Wailing");
            chart.XgWailing = false;
            Check(chart.Wailing(front) == WailDirection.Up, "M32 must interpret raw direction 1 as up");
            var bytes = demo.Encode();
            bool rejected = false;
            try { Sequence.Read(bytes.Take(bytes.Length - 10).ToArray()); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Truncation was accepted");
            RoundTrip(bytes);
        }

        static void WaitFor(Func<bool> decide, string failure, int timeout = 6000)
        {
            if (decide()) return;
            var frame = new DispatcherFrame();
            var start = System.Diagnostics.Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += (s, e) =>
            {
                if (decide() || start.ElapsedMilliseconds >= timeout) frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Check(decide(), failure);
        }

        static void Capture(Window window, string path)
        {
            window.UpdateLayout();
            var content = (UIElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) png.Save(file);
        }

        static void CheckCentered(Timeline timeline)
        {
            double left, right;
            if (timeline.Chart.Strings)
            {
                double lane = timeline.LaneCenter(1) - timeline.LaneCenter(0);
                left = timeline.LaneCenter(0) - lane / 2;
                right = left + lane * (timeline.Chart.Modern ? 5 * (1 + 66.0 / 294) : 3) + (timeline.Chart.Modern ? 0 : 46);
            }
            else
            {
                var pad = timeline.DrumPadBounds(0);
                double scale = pad.Width / 92;
                left = pad.Left - 2 * scale;
                right = left + 782 * scale;
            }
            if (timeline.ShowAutoNotes) right = timeline.AutoTrackCenter() + 23;
            Check(Math.Abs(left + right - timeline.ActualWidth) < 0.01 && left >= 71.99,
                "Playfield is not centered in the editor viewport");
        }

        static void SubmitDialog(Window owner, Action open, string title, Action<Panel> configure, Func<Panel, Button> submit = null)
        {
            Exception failure = null;
            var queued = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var dialog = owner.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == title);
                try
                {
                    Check(dialog != null, "Expected dialog: " + title);
                    var panel = (Panel)dialog.Content;
                    configure(panel);
                    var button = submit == null ? panel.Children.OfType<Button>().Single() : submit(panel);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception e)
                {
                    failure = e;
                    if (dialog != null) dialog.Close();
                }
            }));
            open();
            if (queued.Status != DispatcherOperationStatus.Completed) { queued.Abort(); throw new Exception("Dialog did not open: " + title); }
            if (failure != null) throw failure;
        }

        static void UiDifficulties(Editor editor, Window window, Timeline timeline, Action<string> click, BindingFlags fields)
        {
            string root = Path.Combine(Path.GetTempPath(), "gfdm-new-project-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                UiDtxImportMode(editor, window, fields, false);
                UiProjectDifficulties(editor, window, timeline, click, fields, root);
                UiEditProjectOpen(editor, window, timeline, click, fields, root);
            }
            finally { Directory.Delete(root, true); }
        }

        static void LoadStandalone(Editor editor, BindingFlags fields, string path)
        {
            typeof(Editor).GetMethod("SetDocuments", fields).Invoke(editor, new object[] { Editor.ReadPath(path) });
        }

        static void UiProjectDifficulties(Editor editor, Window window, Timeline timeline, Action<string> click, BindingFlags fields, string root)
        {
            var documents = (ComboBox)window.FindName("documents");
            foreach (var existing in (Document[])documents.ItemsSource) existing.MarkSaved();
            string temporary = Editor.AvailableProjectDirectory(root, "临时项目");
            Check(temporary == Path.Combine(root, "临时项目"), "Temporary project path did not use the selected parent");
            Directory.CreateDirectory(temporary);
            Check(Editor.AvailableProjectDirectory(root, "临时项目") == Path.Combine(root, "临时项目-2"),
                "Temporary project path did not avoid an existing directory");
            string projectPath = Path.Combine(root, "song");
            SubmitDialog(window, () => click("newFile"), "新建谱面项目", panel =>
            {
                panel.Children.OfType<ComboBox>().Single().SelectedIndex = 1;
                var text = panel.Children.OfType<TextBox>().ToArray();
                string defaultPath = panel.Children.OfType<DockPanel>().Single().Children.OfType<TextBox>().Single().Text;
                Check(text[0].Text == "临时项目" && String.Equals(Path.GetDirectoryName(Path.GetFullPath(defaultPath)).TrimEnd('\\', '/'),
                    Path.GetFullPath(Environment.CurrentDirectory).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(defaultPath).StartsWith("临时项目", StringComparison.Ordinal),
                    "New project did not default to a temporary project in the current directory");
                text[0].Text = "原创测试曲"; text[1].Text = "Studio";
                text[2].Text = "20091"; text[3].Text = "150"; text[4].Text = "32";
                panel.Children.OfType<DockPanel>().Single().Children.OfType<TextBox>().Single().Text = projectPath;
            });
            var doc = (Document)documents.SelectedItem;
            var blank = CustomProject.Open(Path.Combine(projectPath, CustomProject.FileName), false);
            Check(blank.Settings.Title == "原创测试曲" && blank.Settings.Artist == "Studio" && blank.Settings.SourceId == 0 &&
                blank.Settings.TargetId == 20091 && blank.Settings.Phrases.Length == 1 && !blank.Settings.PhraseConfirmed &&
                blank.Document.Sequence.DifficultyParts().SequenceEqual(new[] { 1, 2 }) && doc.Sequence.MusicId == 20091 &&
                !doc.Dirty && doc.Sequence.Blocks.Length == 1 && timeline.Chart == null &&
                (string)((Button)window.FindName("saveFile")).Content == "保存项目" &&
                !((Button)window.FindName("copyDifficulty")).IsEnabled, "New project did not save its blank chart and settings");
            bool refused = false;
            try { CustomProject.CreateBlank(projectPath, "Other", "", 0, 0, 120, 4); }
            catch (IOException) { refused = true; }
            Check(refused, "New project overwrote an existing project");
            var timing = doc.Sequence.Blocks.Single();
            SubmitDialog(window, () => click("newDifficulty"), "新增空白难度", panel => { });
            Check(timeline.Chart.Label == "BSC-G" && timeline.Chart.End == 15360 && !timeline.Chart.Events.Any(timeline.Chart.IsNote),
                "First blank difficulty did not use the shared timing");
            click("undo");
            Check(timeline.Chart == null && doc.Sequence.Blocks.Single() == timing, "Undo first difficulty did not restore the empty editor");
            click("redo");
            var source = timeline.Chart;
            PlaceTap(timeline, 240, 3);
            PlaceTap(timeline, 360, 1, true);
            UiDtxImportMode(editor, window, fields, true);
            UiDtxAppendConflicts(editor, window, fields, root);
            SubmitDialog(window, () => click("copyDifficulty"), "复制为新难度", panel =>
            {
                var choices = panel.Children.OfType<ComboBox>().ToArray();
                Check(!choices[0].IsEnabled && !choices[1].Items.Contains("BSC"), "Copy offered an occupied slot or another instrument");
                choices[1].SelectedItem = "MAS";
            });
            var copied = timeline.Chart;
            Check(copied.Label == "MAS-G" && copied.Events.SelectMany(e => e.Bytes).SequenceEqual(source.Events.SelectMany(e => e.Bytes)),
                "Copy did not include unsaved notes and automatic sounds");
            click("undo");
            Check(timeline.Chart == source && !doc.Sequence.Blocks.Contains(copied), "Undo did not remove the copied difficulty");
            click("redo");
            Check(timeline.Chart == copied, "Redo did not restore the copied difficulty");
            PlaceTap(timeline, 480, 4);
            Check(copied.Events.Count(copied.IsNote) == 3 && source.Events.Count(source.IsNote) == 2, "Copied notes could not be edited independently");
            SubmitDialog(window, () => click("newDifficulty"), "新增空白难度", panel =>
            {
                var choices = panel.Children.OfType<ComboBox>().ToArray();
                choices[0].SelectedItem = "贝斯";
                choices[1].SelectedItem = "BSC";
            });
            Check(timeline.Chart.Label == "BSC-B" && !timeline.Chart.Events.Any(timeline.Chart.IsNote), "Bass could not be added alongside guitar");
            var export = Path.Combine(root, "g20091.sq3");
            try
            {
                Editor.Export(doc, export);
                Check(doc.Dirty, "Export of a standalone SQ3 marked the project saved");
                UiProjectPhrases(window, click, doc);
                UiProjectXml(window, click, editor, fields, projectPath);
                click("saveFile");
                var saved = CustomProject.Open(projectPath, false);
                Check(!saved.HasChanges() && saved.Document.Sequence.Encode().SequenceEqual(File.ReadAllBytes(export)) &&
                    saved.Settings.Phrases.Select(p => p.Milliseconds).SequenceEqual(new[] { 0, 15500 }) && saved.Settings.Phrases[1].Type == 12 &&
                    !saved.Settings.PhraseConfirmed, "Project save lost chart or Phrase edits");
                string cover = Path.Combine(root, "cover.png");
                var image = new PngBitmapEncoder();
                image.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4)));
                using (var stream = File.Create(cover)) image.Save(stream);
                saved.Settings.Cover = CustomProject.CopyAsset(saved.Root, cover, "cover");
                saved.Save(false);
                UiHookExportMode(window, editor, fields, HookExportMode.Custom);
                UiProjectMissingExport(window, editor, fields, saved, root);
                var package = CustomHookExport.Export(CustomProject.Open(projectPath, false), Path.Combine(root, "hook"));
                var members = GitadoraAudio.Ifs.Members(Path.Combine(package, "m20091_seq.ifs"));
                Check(!Directory.GetFiles(package, "*.sq3").Any() && !Directory.GetFiles(package, "*.sq2").Any() &&
                    Sequence.Read(members.Single(member => member.Name == "g20091.sq3").Read()).MusicId == 20091,
                    "New project could not export a Hook package");
                var phraseXml = XElement.Load(Path.Combine(package, "phrase_address_list.xml"));
                Check((int)phraseXml.Element("num") == 2 && (int)phraseXml.Element("address2") == 15500 && (int)phraseXml.Element("type2") == 12,
                    "Hook export lost the edited Phrase address or type");
                var mdb = XElement.Load(Path.Combine(package, "mdb.xml"));
                Check((string)mdb.Element("title_name") == "更新曲名" && (int)mdb.Element("genre") == 3 &&
                    mdb.Element("xg_diff_list").Value.Split(' ')[1] == "420", "Hook export lost the edited MDB values");
                click("undo");
                Check(doc.Dirty && doc.Sequence.Blocks.Length == 3, "Undo after export did not mark the changed difficulty directory");
                click("redo");
                Check(!doc.Dirty, "Redo did not restore the exported difficulty directory");
                LoadStandalone(editor, fields, export);
                var restored = (Document)documents.SelectedItem;
                Check(restored.Sequence.Blocks.Where(b => b.Editable).Select(b => b.Label).SequenceEqual(new[] { "BSC-G", "MAS-G", "BSC-B" }) &&
                    restored.Sequence.Blocks[2].Events.Count(restored.Sequence.Blocks[2].IsNote) == 3 && !restored.Dirty,
                    "Multi-difficulty SQ3 did not reopen with all changes");
            }
            finally { File.Delete(export); }
            Console.WriteLine("WPF new project, blank and copied difficulties, undo/redo, project save, standalone SQ3 and Hook export PASS");
        }

        static void UiDtxImportMode(Editor editor, Window owner, BindingFlags fields, bool canAppend)
        {
            var active = typeof(Editor).GetField("project", fields).GetValue(editor);
            var document = (Document)typeof(Editor).GetField("doc", fields).GetValue(editor);
            var sequence = document.Sequence.Encode();
            int undo = ((System.Collections.ICollection)typeof(Editor).GetField("undo", fields).GetValue(editor)).Count;
            var method = typeof(Editor).GetMethod("ChooseDtxImportMode", fields);
            object mode = null;
            Action open = () => mode = method.Invoke(editor, new object[0]);
            Func<Panel, string, Button> button = (panel, caption) => panel.Children.OfType<StackPanel>().Single()
                .Children.OfType<Button>().Single(item => (string)item.Content == caption);
            SubmitDialog(owner, open, "从 DTX 导入", panel =>
            {
                var choices = panel.Children.OfType<RadioButton>().ToArray();
                Check(choices.Length == 2 && choices[0].IsChecked == !canAppend && choices[1].IsChecked == canAppend &&
                    choices[1].IsEnabled == canAppend, "DTX import did not default to the appropriate project mode");
            }, panel => button(panel, "取消"));
            Check(mode == null, "Cancelling DTX import selected a mode");
            SubmitDialog(owner, open, "从 DTX 导入", panel => { }, panel => button(panel, "继续"));
            Check(mode is bool && (bool)mode == canAppend, "DTX mode did not follow its selected default");
            if (canAppend)
            {
                SubmitDialog(owner, open, "从 DTX 导入", panel => panel.Children.OfType<RadioButton>().First().IsChecked = true,
                    panel => button(panel, "继续"));
                Check(mode is bool && !(bool)mode, "An open project could not explicitly import into a new project");
            }
            var import = typeof(Editor).GetMethod("ImportDtxProject", fields, null, new[] { typeof(string) }, null);
            SubmitDialog(owner, () => import.Invoke(editor, new object[] { "not-selected.zip" }), "从 DTX 导入", panel => { },
                panel => button(panel, "取消"));
            Check(ReferenceEquals(active, typeof(Editor).GetField("project", fields).GetValue(editor)) &&
                ReferenceEquals(document, typeof(Editor).GetField("doc", fields).GetValue(editor)) &&
                sequence.SequenceEqual(document.Sequence.Encode()) &&
                ((System.Collections.ICollection)typeof(Editor).GetField("undo", fields).GetValue(editor)).Count == undo,
                "Cancelling DTX import changed the current project, notes or undo history");
        }

        static void UiDtxAppendConflicts(Editor editor, Window owner, BindingFlags fields, string root)
        {
            string source = Path.Combine(root, "append_BSC.dtx");
            File.WriteAllText(source, "#TITLE Append UI\n#ARTIST Studio\n#BPM 150\n#00021:01\n", Encoding.UTF8);
            var inputs = new[] { DtxImport.Read(source) };
            var active = (CustomProject)typeof(Editor).GetField("project", fields).GetValue(editor);
            byte[] sequence = active.Document.Sequence.Encode();
            bool changed = active.HasChanges();
            var method = typeof(Editor).GetMethod("ConfirmDtxAppend", fields);
            object policy = null;
            Action open = () => policy = method.Invoke(editor, new object[] { inputs });
            Func<Panel, string, Button> button = (panel, caption) => panel.Children.OfType<StackPanel>().Single()
                .Children.OfType<Button>().Single(item => (string)item.Content == caption);
            foreach (string caption in new[] { "取消", "跳过已有", "替换已有" })
            {
                SubmitDialog(owner, open, "追加 DTX 难度冲突", panel =>
                {
                    Check(panel.Children.OfType<TextBlock>().Single().Text.Contains("BSC · 吉他") && button(panel, "跳过已有").IsDefault,
                        "DTX conflict dialog did not identify the occupied slot or default to skipping it");
                }, panel => button(panel, caption));
                Check(caption == "取消" ? policy == null : policy is bool && (bool)policy == (caption == "替换已有"),
                    "DTX conflict choice did not return skip, replace or cancel");
            }
            Check(sequence.SequenceEqual(active.Document.Sequence.Encode()) && active.HasChanges() == changed,
                "Choosing an append conflict policy changed unsaved chart edits");
            Console.WriteLine("WPF DTX new/append defaults, explicit new project, cancelled import and skip/replace conflict choices PASS");
        }

        static void UiEditProjectOpen(Editor editor, Window owner, Timeline timeline, Action<string> click, BindingFlags fields, string root)
        {
            string workingDirectory = Environment.CurrentDirectory;
            string sourceRoot = Path.Combine(root, "game");
            string music = Path.Combine(sourceRoot, "data", "music");
            string xml = Path.Combine(sourceRoot, "data", "product", "xml");
            Directory.CreateDirectory(music);
            Directory.CreateDirectory(xml);
            var guitar = Sequence.New(true, 1, 27, 140, 8, false);
            var drum = Sequence.New(true, 0, 27, 140, 8, false);
            var settings = new ProjectSettings { TargetId = 27, Title = "EDIT UI source", Artist = "Studio", FirstVersion = "4 3" };
            var row = CustomProjectXml.Mdb(settings, guitar.Blocks.Concat(drum.Blocks));
            row.Element("first_ver").Value = "4 3";
            new XElement("mdb", row).Save(Path.Combine(xml, "mdb_gw_delta.xml"));
            string loose = Path.Combine(music, "g0027.sq3");
            File.WriteAllBytes(loose, guitar.Encode());
            string archive = Path.Combine(music, "m0027_seq.ifs");
            File.WriteAllBytes(archive, GitadoraAudio.CustomArchives.CreateIfs(new Dictionary<string, byte[]> {
                { "g0027.sq3", guitar.Encode() }, { "d0027.sq3", drum.Encode() }
            }));
            var sourceHashes = new[] { loose, archive }.ToDictionary(path => path, CustomProject.ShaFile);
            try
            {
                Environment.CurrentDirectory = root;
                foreach (string source in new[] { loose, archive })
                {
                    typeof(Editor).GetMethod("LoadPath", fields).Invoke(editor, new object[] { source });
                    var active = (CustomProject)typeof(Editor).GetField("project", fields).GetValue(editor);
                    Check(active != null && active.Settings.EditMode && active.Settings.SourceId == 27 && active.Settings.TargetId == 27 &&
                        active.Settings.FirstVersion == "4 3" && active.Settings.GameMdbPath == Path.Combine(xml, "mdb_gw_delta.xml") &&
                        Path.GetDirectoryName(active.Root) == root && File.Exists(Path.Combine(active.Root, CustomProject.FileName)) &&
                        (string)((Button)owner.FindName("saveFile")).Content == "保存项目", "SQ / IFS opening did not create a local EDIT project");
                    int count = active.Document.Sequence.Blocks.Count(block => block.Editable);
                    Check(count == (source == loose ? 1 : 2) && CustomProjectXml.Files.All(file => File.Exists(Path.Combine(active.Root, file))) &&
                        !Directory.GetFiles(active.Root).Any(path => Path.GetExtension(path).Equals(".ifs", StringComparison.OrdinalIgnoreCase) ||
                            Path.GetFileName(path) == "cover.png"), "EDIT root omitted XML or generated game media packages");
                    PlaceTap(timeline, 240, 0);
                    click("saveFile");
                    var reopened = CustomProject.Open(active.Root, false);
                    Check(reopened.Document.Sequence.Encode().SequenceEqual(active.Document.Sequence.Encode()) &&
                        reopened.Settings.FirstVersion == "4 3" && !reopened.HasChanges() &&
                        sourceHashes[source] == CustomProject.ShaFile(source), "EDIT save lost changes or overwrote the original chart");
                }
                var previous = (CustomProject)typeof(Editor).GetField("project", fields).GetValue(editor);
                string detached = Path.Combine(root, "detached", "g0027.sq3");
                Directory.CreateDirectory(Path.GetDirectoryName(detached));
                File.Copy(loose, detached);
                typeof(Editor).GetField("editGameMdbPath", fields).SetValue(editor, null);
                SubmitDialog(owner, () => typeof(Editor).GetMethod("LoadPath", fields).Invoke(editor, new object[] { detached }),
                    "选择 EDIT 原曲 MDB", panel => { }, panel => panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                        .Single(button => (string)button.Content == "取消"));
                Check(ReferenceEquals(previous, typeof(Editor).GetField("project", fields).GetValue(editor)),
                    "Cancelling missing game metadata replaced the active EDIT project");
                SubmitDialog(owner, () => typeof(Editor).GetMethod("LoadPath", fields).Invoke(editor, new object[] { detached }),
                    "选择 EDIT 原曲 MDB", panel => panel.Children.OfType<DockPanel>().Single().Children.OfType<TextBox>().Single().Text =
                        "  \"" + Path.Combine(xml, "mdb_gw_delta.xml") + "\"  ", panel => panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                            .Single(button => (string)button.Content == "读取并创建项目"));
                var pasted = (CustomProject)typeof(Editor).GetField("project", fields).GetValue(editor);
                Check(pasted.Settings.EditMode && pasted.Settings.FirstVersion == "4 3" && pasted.Settings.EditSource == Path.GetFullPath(detached),
                    "Pasted original MDB did not create the detached SQ3 EDIT project");
                UiHookExportMode(owner, editor, fields, HookExportMode.Edit);
                UiDtxImportMode(editor, owner, fields, true);
                Console.WriteLine("WPF SQ / IFS EDIT project creation, original first_ver, XML-only media layout, save, metadata paste and cancel PASS");
            }
            finally { Environment.CurrentDirectory = workingDirectory; }
        }

        static void UiHookExportMode(Window owner, Editor editor, BindingFlags fields, HookExportMode expected)
        {
            var method = typeof(Editor).GetMethod("ChooseHookExportMode", fields);
            var project = (CustomProject)typeof(Editor).GetField("project", fields).GetValue(editor);
            bool changed = project.HasChanges();
            object choice = null;
            foreach (string action in new[] { "hookExportCancel", "hookExportContinue" })
            {
                SubmitDialog(owner, () => choice = method.Invoke(editor, null), "选择 Hook 曲包类型", panel =>
                {
                    var edit = panel.Children.OfType<RadioButton>().Single(button => button.Name == "hookExportEdit");
                    var custom = panel.Children.OfType<RadioButton>().Single(button => button.Name == "hookExportCustom");
                    bool isEdit = expected == HookExportMode.Edit;
                    Check(edit.IsChecked == isEdit && edit.IsEnabled == isEdit && custom.IsChecked == !isEdit && custom.IsEnabled == !isEdit,
                        "Hook export did not select the valid layout and explain the incompatible option");
                }, panel => panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(button => button.Name == action));
                Check(action == "hookExportCancel" ? choice == null : choice is HookExportMode && (HookExportMode)choice == expected,
                    "Hook export layout dialog did not return cancel or the selected package mode");
            }
            Check(project.HasChanges() == changed && project.Settings.EditMode == (expected == HookExportMode.Edit),
                "Choosing a Hook package mode modified the project");
        }

        static void UiProjectMissingExport(Window owner, Editor editor, BindingFlags fields, CustomProject saved, string root)
        {
            var active = (CustomProject)typeof(Editor).GetField("project", fields).GetValue(editor);
            var activeDiagnostics = active.Settings.Diagnostics;
            bool activeAccepted = active.Settings.AcceptMissing;
            var savedDiagnostics = saved.Settings.Diagnostics;
            bool savedAccepted = saved.Settings.AcceptMissing;
            var missing = new[] { new ProjectDiagnostic { Reference = "1C", Source = "test.dtx", Part = 1, Level = 1, Measure = 94 } };
            var confirm = typeof(Editor).GetMethod("ConfirmProjectExport", fields);
            Func<Panel, string, Button> choice = (panel, label) => panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                .Single(button => (string)button.Content == label);
            object[] arguments = null;
            bool proceed = false;
            Action open = () => { arguments = new object[] { false }; proceed = (bool)confirm.Invoke(editor, arguments); };
            try
            {
                // Validate the native COM dialog's real vtable/configuration without waiting for user input.
                string currentDirectory = Environment.CurrentDirectory;
                foreach (var start in new[] { Tuple.Create(root, Path.GetFullPath(root)),
                    Tuple.Create("\"" + root + "\"", Path.GetFullPath(root)),
                    Tuple.Create(Path.Combine(root, "未创建的目录-" + Guid.NewGuid().ToString("N"), "子目录"), Path.GetFullPath(root)),
                    Tuple.Create("", Path.GetFullPath(currentDirectory)),
                    Tuple.Create("\0", Path.GetFullPath(currentDirectory)) })
                {
                    var directoryDialog = CustomFolderPicker.Create("Folder selection test", start.Item1);
                    CustomFolderPicker.IShellItem nativeFolder = null;
                    try
                    {
                        uint options;
                        directoryDialog.GetOptions(out options);
                        Check((options & 0x868) == 0x868, "Shell folder dialog did not select filesystem folders without changing CWD");
                        directoryDialog.GetFolder(out nativeFolder);
                        Check(String.Equals(CustomFolderPicker.FileSystemPath(nativeFolder), start.Item2, StringComparison.OrdinalIgnoreCase) &&
                            Environment.CurrentDirectory == currentDirectory, "Shell folder dialog did not resolve its initial directory or changed CWD");
                    }
                    finally { CustomFolderPicker.Release(nativeFolder); CustomFolderPicker.Release(directoryDialog); }
                }

                active.Settings.Diagnostics = missing;
                active.Settings.AcceptMissing = false;
                SubmitDialog(owner, open, "缺音导出确认", panel =>
                {
                    var buttons = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
                    Check(buttons.Select(button => (string)button.Content).SequenceEqual(new[] { "是", "否", "取消" }) &&
                        buttons[2].IsDefault && buttons[2].IsCancel, "Missing audio export choices or default were incorrect");
                }, panel => choice(panel, "取消"));
                Check(!proceed && !(bool)arguments[0] && !active.Settings.AcceptMissing, "Cancel accepted missing audio or continued export");

                SubmitDialog(owner, open, "缺音导出确认", panel => { }, panel => choice(panel, "是"));
                Check(proceed && (bool)arguments[0] && !active.Settings.AcceptMissing,
                    "Yes did not accept missing audio for only the current export");

                Exception repairFailure = null;
                DispatcherOperation closeRepair = null;
                bool sawRepair = false;
                SubmitDialog(owner, open, "缺音导出确认", panel =>
                {
                    closeRepair = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        var repair = owner.OwnedWindows.Cast<Window>().FirstOrDefault(window => window.IsVisible && window.Title == "补充缺音");
                        try
                        {
                            Check(repair != null, "No did not open the missing audio repair dialog");
                            var repairPanel = (Panel)repair.Content;
                            var references = repairPanel.Children.OfType<ComboBox>().Single();
                            Check(references.Items.Cast<string>().SequenceEqual(new[] { "1C" }) && (string)references.SelectedItem == "1C",
                                "Repair dialog did not select the unresolved WAV reference");
                            sawRepair = true;
                        }
                        catch (Exception e) { repairFailure = e; }
                        finally { if (repair != null) repair.Close(); }
                    }));
                }, panel => choice(panel, "否"));
                if (closeRepair.Status != DispatcherOperationStatus.Completed) closeRepair.Abort();
                if (repairFailure != null) throw repairFailure;
                Check(sawRepair && !proceed && !(bool)arguments[0] && !active.Settings.AcceptMissing,
                    "No continued export or accepted missing audio after opening repair");

                saved.Settings.Diagnostics = missing;
                saved.Settings.AcceptMissing = false;
                string output = Path.Combine(root, "missing-hook");
                bool rejected = false;
                try { CustomHookExport.Export(saved, output); }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected && !Directory.Exists(output), "Unaccepted missing audio created a Hook package");
                string exported = CustomHookExport.Export(saved, output, true);
                var report = CustomPackage.Json().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(exported, "export-report.json")));
                Check((bool)report["accepted_missing"] && !saved.Settings.AcceptMissing &&
                    !CustomProject.Open(saved.Root, false).Settings.AcceptMissing &&
                    File.Exists(Path.Combine(exported, "m20091_seq.ifs")) && File.Exists(Path.Combine(exported, "m20091_bgm.ifs")),
                    "One-time missing audio export failed or changed the saved project preference");
                Console.WriteLine("Native Shell Hook folder configuration, missing audio Yes/No/Cancel, WAV repair selection and one-time export acceptance PASS");
            }
            finally
            {
                active.Settings.Diagnostics = activeDiagnostics;
                active.Settings.AcceptMissing = activeAccepted;
                saved.Settings.Diagnostics = savedDiagnostics;
                saved.Settings.AcceptMissing = savedAccepted;
            }
        }

        static void UiProjectXml(Window window, Action<string> click, Editor editor, BindingFlags fields, string root)
        {
            Func<Panel, string, Button> button = (panel, label) => panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                .Single(b => (string)b.Content == label);
            Action<string, Action, Action<XElement>> edit = (file, open, update) =>
                SubmitDialog(window, open, "编辑 " + file, panel =>
                {
                    var text = panel.Children.OfType<TextBox>().Single();
                    var row = XElement.Parse(text.Text);
                    update(row);
                    text.Text = row.ToString();
                }, panel => button(panel, "保存到项目"));
            Action<string> openXml = file => typeof(Editor).GetMethod("EditProjectXml", fields).Invoke(editor, new object[] { file });
            edit("mdb.xml", () => openXml("mdb.xml"), mdb =>
            {
                mdb.Element("title_name").Value = "更新曲名";
                mdb.Element("genre").Value = "3";
                var ratings = mdb.Element("xg_diff_list").Value.Split(' ');
                ratings[1] = "420";
                mdb.Element("xg_diff_list").Value = String.Join(" ", ratings);
            });
            edit("notes_info.xml", () => click("exportNotesInfo"), notes => notes.Descendants("notes_nr").First().Value = "99");
            var saved = CustomProject.Open(root, false);
            var rowSaved = CustomProjectXml.Get(saved, "notes_info.xml");
            Check((int)rowSaved.Descendants("notes_nr").First() == 99 && saved.Settings.Ratings["guitar"]["basic"] == 420 &&
                saved.Settings.MdbFields["genre"] == "3" && saved.Settings.Title == "更新曲名", "XML edits did not reopen from the project");
            bool mismatch = false;
            try { CustomProjectXml.NotesForHook(saved, new[] { saved.Document.Sequence }); }
            catch (InvalidDataException) { mismatch = true; }
            Check(mismatch, "Wrong user-entered note statistics passed Hook validation");
            SubmitDialog(window, () => click("exportNotesInfo"), "编辑 notes_info.xml", panel =>
                button(panel, "按谱面重新统计").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), panel => button(panel, "保存到项目"));
            edit("phrase_address_list.xml", () => openXml("phrase_address_list.xml"), phrase =>
            {
                phrase.Element("address2").Value = "15500";
                phrase.Element("type2").Value = "12";
            });
            var history = CustomPackage.Json().Deserialize<ProjectHistory>(File.ReadAllText(Path.Combine(root, CustomProject.FileName)));
            var revision = Path.Combine(root, "revisions", history.Current);
            Check(CustomProjectXml.Files.All(file => File.Exists(Path.Combine(revision, file))), "Save did not write all three XML files");
            string table = Path.Combine(root, "import-phrase.xml");
            var expected = XElement.Load(Path.Combine(revision, "phrase_address_list.xml"));
            var other = new XElement(expected);
            other.Element("music_id").Value = "40";
            new XElement("phrase_data", new XElement("scene_data", other, expected)).Save(table);
            Check(XNode.DeepEquals(CustomProjectXml.ReadFile(saved, "phrase_address_list.xml", table), expected), "XML editor could not select the current song from a table");
            Console.WriteLine("WPF XML editing, snapshot files, reopen, table import and Notes/SQ3 mismatch validation PASS");
        }

        static void UiProjectPhrases(Window window, Action<string> click, Document doc)
        {
            Func<Panel, string, Button> action = (panel, text) => panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                .Single(b => (string)b.Content == text);
            SubmitDialog(window, () => click("phraseEdit"), "编辑 Phrase", panel =>
            {
                var track = panel.Children.OfType<PhraseProgressBar>().Single();
                Check(track.ActualWidth > 400 && track.PlaceOrSelect(track.XForTime(7200)) && track.Count == 2, "Click did not place a Phrase marker");
            }, panel => action(panel, "取消"));
            Check(doc.Phrases.Length == 1 && doc.Phrases[0].Milliseconds == 0, "Cancel changed the project Phrase");
            SubmitDialog(window, () => click("phraseEdit"), "编辑 Phrase", panel =>
            {
                var track = panel.Children.OfType<PhraseProgressBar>().Single();
                track.PlaceOrSelect(track.XForTime(7800));
                track.PlaceOrSelect(track.XForTime(21000));
                track.PlaceOrSelect(track.XForTime(7800));
                Check(track.Count == 3 && track.SelectedIndex == 1, "Clicking a marker did not select it");
                track.BeginDrag(track.XForTime(7800));
                track.DragTo(track.XForTime(35000));
                track.EndDrag();
                Check(track.Selected.Milliseconds == 20999 && !track.SetTime(21000), "Dragging crossed or overlapped a neighboring marker");
                track.SelectPoint(2);
                track.RemovePoint();
                var fields = panel.Children.OfType<Grid>().Single().Children.OfType<StackPanel>().SelectMany(p => p.Children.Cast<UIElement>()).ToArray();
                var milliseconds = fields.OfType<TextBox>().Single();
                var type = fields.OfType<ComboBox>().Last();
                var choices = type.Items.Cast<PhraseTypeChoice>().ToArray();
                Check(choices.Select(item => item.Value).SequenceEqual(Enumerable.Range(1, 15)) && choices.First().ToString() == "1 · Intro" &&
                    choices.Last().ToString() == "15 · Outro" && choices.Where(item => item.Value >= 9 && item.Value <= 11)
                    .All(item => item.ToString().EndsWith("Special", StringComparison.Ordinal)), "Type selector did not provide native names and numbers");
                milliseconds.Text = "15123";
                type.SelectedValue = 9;
                fields.OfType<Button>().Single(b => (string)b.Content == "设定时间").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                panel.Children.OfType<CheckBox>().Single().IsChecked = true;
                Check(track.Selected.Milliseconds == 15123 && track.Selected.Type == 9, "Exact time or type did not update the selected marker: time=" +
                    track.Selected.Milliseconds + ", type=" + track.Selected.Type + ", text=" + type.Text + ", selected=" + type.SelectedValue + ", timeText=" + milliseconds.Text);
            }, panel => action(panel, "应用并保存"));
            Check(doc.Phrases.Length == 2 && doc.Phrases[1].Milliseconds == 15123 && doc.Phrases[1].Type == 9, "Phrase sidebar did not update after save");
            SubmitDialog(window, () => click("phraseEdit"), "编辑 Phrase", panel =>
            {
                panel.Children.OfType<PhraseProgressBar>().Single().SelectPoint(1);
                panel.Children.OfType<Grid>().Single().Children.OfType<StackPanel>().SelectMany(field => field.Children.OfType<ComboBox>()).Last().Text = "255";
            }, panel => action(panel, "应用并保存"));
            Check(doc.Phrases[1].Type == 255 && (string)XElement.Load(Path.Combine(Path.GetDirectoryName(doc.Source), CustomProjectXml.PhraseFile))
                .Element("type2") == "255", "Editable Phrase type did not save an unknown native byte value as numeric XML");
            SubmitDialog(window, () => click("phraseEdit"), "编辑 Phrase", panel =>
            {
                panel.Children.OfType<PhraseProgressBar>().Single().SelectPoint(1);
                var type = panel.Children.OfType<Grid>().Single().Children.OfType<StackPanel>().SelectMany(field => field.Children.OfType<ComboBox>()).Last();
                Check(type.Items.Cast<PhraseTypeChoice>().Any(item => item.Value == 255) && (int)type.SelectedValue == 255 &&
                    CustomPhraseTypes.Choices(0).First().Value == 0, "Unknown Phrase type was lost when reopening the editor");
                type.SelectedValue = 9;
            }, panel => action(panel, "应用并保存"));
            var limit = new PhraseProgressBar(Enumerable.Range(0, 16).Select(i => new ProjectPhrase { Milliseconds = i * 1000, Type = i }).ToArray(), 32000, 0);
            limit.Measure(new Size(680, 88));
            limit.Arrange(new Rect(0, 0, 680, 88));
            Check(!limit.PlaceOrSelect(limit.XForTime(22000)) && limit.Count == 16 && limit.CopyPoints()[0].Type == 0,
                "Phrase cap or legacy value preservation failed");
            Console.WriteLine("WPF Phrase bar placement, drag limits, exact time, type, deletion, cancel and 16-point cap PASS");
        }

        static void UiSoundId(Editor editor, Window window, Timeline timeline, Action<string> click, BindingFlags fields)
        {
            var bank = (SoundBank)typeof(Editor).GetMethod("CurrentSoundBank", fields).Invoke(editor, null);
            var output = (WaveOutput)typeof(Editor).GetField("soundAudio", fields).GetValue(editor);
            var note = timeline.Chart.Events.First(timeline.Chart.IsNote);
            uint before = timeline.Chart.Sound(note);
            var target = bank.Decoder.Samples.First(sample => sample.Valid && sample.Id != before && sample.Size > 4000 && bank.Find((uint)sample.Id) == sample);
            timeline.Select(note);
            var id = (TextBox)window.FindName("sound");
            id.Text = "0x" + target.Id.ToString("X4");
            click("previewSound");
            var expected = bank.Decoder.Decode(target);
            Check(output.Active && output.Audio.Rate == expected.Rate && output.Audio.Samples.SequenceEqual(expected.Samples),
                "Clickable Sound ID did not preview the pending value");
            Check(timeline.Chart.Sound(note) == before, "Sound ID preview committed the edit");
            WaitFor(() => output.Position > 0, "Sound ID preview did not advance on WinMM");
            var defaults = (SoundBank)typeof(Editor).GetMethod("DefaultDrumBank", fields).Invoke(editor, null);
            var fallback = defaults == null ? null : defaults.Decoder.Samples.FirstOrDefault(s => s.Valid && bank.Find((uint)s.Id) == null);
            if (fallback != null)
            {
                id.Text = fallback.Id.ToString();
                click("previewSound");
                Check(output.Audio.Samples.SequenceEqual(defaults.Decoder.Decode(defaults.Find((uint)fallback.Id)).Samples),
                    "Sound ID preview did not use the common drum bank");
            }
            id.Text = UInt32.MaxValue.ToString();
            Exception failure = null;
            var queued = window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "VA3 音色库");
                try
                {
                    Check(dialog != null, "VA3 library dialog missing");
                    var root = (DockPanel)dialog.Content;
                    var list = root.Children.OfType<ListView>().Single();
                    var search = root.Children.OfType<DockPanel>().SelectMany(panel => panel.Children.OfType<TextBox>()).Single();
                    search.Text = "0x" + target.Id.ToString("X4");
                    Check(list.Items.Count == 1 && list.SelectedItem != null, "VA3 ID search did not select the sample");
                    var actions = root.Children.OfType<StackPanel>().Single().Children.OfType<WrapPanel>().First();
                    var use = actions.Children.OfType<Button>().Single(button => Equals(button.Content, "填入音符 ID"));
                    use.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception e) { failure = e; if (dialog != null) dialog.Close(); }
            }));
            click("bank");
            if (queued.Status != DispatcherOperationStatus.Completed) { queued.Abort(); throw new Exception("VA3 library dialog did not open"); }
            if (failure != null) throw failure;
            Check(id.Text == target.Id.ToString() && !output.Active && timeline.Chart.Sound(note) == before,
                "VA3 browser did not fill the pending sound ID");
            click("apply");
            Check(timeline.Chart.Sound(timeline.Selected) == target.Id, "Applying an ID from the VA3 browser failed");
            click("undo");
            Console.WriteLine("WPF clickable Sound ID, WinMM one-shot, VA3 lookup and assignment PASS");
        }

        static void UiGestures(Editor editor, Window window, Timeline timeline, Action<string> click, BindingFlags fields)
        {
            Action<int, bool> load = (part, modern) =>
            {
                var doc = new Document { Sequence = Sequence.New(modern, part, 91, 120, 8, false), Name = "gestures" };
                doc.MarkSaved();
                typeof(Editor).GetMethod("SetDocuments", fields).Invoke(editor, new object[] { new[] { doc } });
                window.UpdateLayout();
                click("addTool");
                timeline.Seek(0.95);
            };
            var none = System.Windows.Input.ModifierKeys.None;
            int timestamp = 10000;
            load(1, true);
            var chart = timeline.Chart;
            double head = timeline.Playhead;
            var gfStart = new Point(timeline.LaneCenter(0), timeline.Y(300));
            Check(timeline.BeginPointer(gfStart, none), "GF chord pointer could not start");
            timeline.UpdatePointer(new Point(timeline.LaneCenter(1), gfStart.Y));
            Check(!chart.Events.Any(chart.IsNote), "GF chord committed before release");
            timeline.FinishPointer(new Point(timeline.LaneCenter(2), gfStart.Y + 35), timestamp += 40);
            var chord = chart.Events.Single(chart.IsNote);
            Check(chord.Tick == 300 && chart.Lane(chord) == 7 && chart.Hold(chord) == 0 && timeline.Playhead == head,
                "GF horizontal gesture did not create one chord at the anchor tick");

            var holdStart = new Point(timeline.LaneCenter(3), timeline.Y(450));
            timeline.BeginPointer(holdStart, none);
            var holdEnd = new Point(holdStart.X, timeline.Y(600));
            timeline.UpdatePointer(holdEnd);
            Check(chart.Events.Count(chart.IsNote) == 1, "GF HOLD committed while dragging");
            timeline.FinishPointer(holdEnd, timestamp += 40);
            var hold = timeline.Selected;
            Check(hold.Tick == 450 && chart.Hold(hold) == 150 && (hold.Bytes[50] & 2) != 0 && chart.Lane(hold) == 8,
                "GF vertical gesture did not write native HOLD at the snapped endpoints");

            var reverseStart = new Point(timeline.LaneCenter(4), timeline.Y(600));
            Check(timeline.BeginPointer(reverseStart, none), "Reverse HOLD start fell outside the viewport");
            timeline.FinishPointer(new Point(reverseStart.X, timeline.Y(525)), timestamp += 40);
            Check(timeline.Selected.Tick == 525 && chart.Hold(timeline.Selected) == 75, "Reverse HOLD did not use the earlier endpoint as its head");
            click("undo");
            Check(chart.Events.Count(chart.IsNote) == 2, "Undo HOLD did not remove just one note");

            var chordMoved = new Point(gfStart.X, timeline.Y(375));
            timeline.BeginPointer(gfStart, none, timestamp += 40);
            timeline.UpdatePointer(chordMoved);
            Check(chart.Events.Contains(chord), "Moving a placed note committed before release");
            timeline.FinishPointer(chordMoved, timestamp += 40);
            Check(timeline.Selected.Tick == 375 && chart.Lane(timeline.Selected) == 7 && chart.Hold(timeline.Selected) == 0 &&
                chart.Events.Count(chart.IsNote) == 2, "Dragging an existing note in placement mode did not move it");

            timeline.BeginPointer(chordMoved, none, timestamp += 40);
            timeline.FinishPointer(chordMoved, timestamp += 20);
            var movedChord = timeline.Selected;
            timeline.BeginPointer(chordMoved, none, timestamp += 40);
            var resizeEnd = new Point(chordMoved.X, timeline.Y(450));
            timeline.UpdatePointer(resizeEnd);
            Check(chart.Hold(movedChord) == 0 && chart.Events.Contains(movedChord), "HOLD was resized before release");
            timeline.FinishPointer(resizeEnd, timestamp += 40);
            Check(timeline.Selected.Tick == 375 && chart.Hold(timeline.Selected) == 75 && (timeline.Selected.Bytes[50] & 2) != 0 &&
                chart.Events.Count(chart.IsNote) == 2, "Second-click drag did not set HOLD on the existing note");

            timeline.BeginPointer(chordMoved, none, timestamp += 40);
            timeline.FinishPointer(gfStart, timestamp += 40);
            Check(timeline.Selected.Tick == 300 && chart.Hold(timeline.Selected) == 75 && timeline.Playhead == head,
                "Direct drag did not move the whole HOLD with its duration");
            click("undo"); click("undo"); click("undo");

            timeline.BeginPointer(holdStart, none, timestamp += 40);
            timeline.FinishPointer(holdStart, timestamp += 20);
            timeline.BeginPointer(holdStart, none, timestamp += System.Windows.Forms.SystemInformation.DoubleClickTime + 1);
            timeline.FinishPointer(new Point(holdStart.X, timeline.Y(525)), timestamp += 40);
            Check(timeline.Selected.Tick == 525 && chart.Hold(timeline.Selected) == 150, "Slow second press was treated as a double-click HOLD drag");
            click("undo");

            timeline.BeginPointer(holdStart, none, timestamp += 40);
            timeline.FinishPointer(holdStart, timestamp += 20);
            timeline.BeginPointer(holdStart, none, timestamp += 40);
            timeline.FinishPointer(new Point(holdStart.X, timeline.Y(375)), timestamp += 40);
            Check(timeline.Selected.Tick == 450 && chart.Hold(timeline.Selected) == 0 && (timeline.Selected.Bytes[50] & 2) == 0,
                "Resizing before the head did not clear HOLD while preserving the beat");
            click("undo");

            double lane = timeline.LaneCenter(1) - timeline.LaneCenter(0);
            var wailPoint = new Point(timeline.LaneCenter(4) + lane / 2 + 5 * lane * 66 / 294 / 2, holdStart.Y);
            var wailRules = (ComboBox)window.FindName("wailRules");
            wailRules.SelectedIndex = 0;
            foreach (var direction in new[] { WailDirection.Up, WailDirection.Down, WailDirection.None })
            {
                timeline.ClickTimeline(wailPoint, none);
                Check(chart.Wailing(timeline.Selected) == direction && timeline.Selected.Tick == 450 && chart.Hold(timeline.Selected) == 150,
                    "M32 Wailing side track did not cycle correctly");
            }
            wailRules.SelectedIndex = 1;
            foreach (var direction in new[] { WailDirection.Up, WailDirection.Down, WailDirection.Front, WailDirection.None, WailDirection.Up })
            {
                timeline.ClickTimeline(wailPoint, none);
                Check(chart.Wailing(timeline.Selected) == direction, "XG2 Wailing side track did not cycle correctly");
            }
            Check(chart.Events.Count(chart.IsNote) == 2 && timeline.Playhead == head, "Wailing created an extra note or moved the playhead");

            Action<int> tapHold = time => { timeline.BeginPointer(holdStart, none, time); timeline.FinishPointer(holdStart, time); };
            var previous = timeline.Selected;
            tapHold(timestamp += 40);
            tapHold(timestamp += System.Windows.Forms.SystemInformation.DoubleClickTime + 1);
            tapHold(timestamp += 40);
            Check(timeline.Selected == previous, "Slow taps unexpectedly converted the note to OPEN");
            tapHold(timestamp += 40);
            Check(chart.IsOpen(chart.Lane(timeline.Selected)) && chart.Hold(timeline.Selected) == chart.Hold(previous) &&
                chart.Sound(timeline.Selected) == chart.Sound(previous) && chart.Wailing(timeline.Selected) == chart.Wailing(previous) &&
                chart.Events.Count(chart.IsNote) == 2 && timeline.Playhead == head, "Fast triple-click did not preserve and convert the existing GF note");
            click("undo");
            Check(timeline.Selected == previous && chart.Lane(previous) == 8, "OPEN conversion did not undo atomically");
            click("selectTool");
            tapHold(timestamp += 40); tapHold(timestamp += 40); tapHold(timestamp += 40);
            Check(chart.IsOpen(chart.Lane(timeline.Selected)), "Triple-click only worked in placement mode");

            load(1, true);
            chart = timeline.Chart;
            var sound = (TextBox)window.FindName("sound");
            Check(sound.IsEnabled && timeline.Selected == null, "Sound ID cannot be entered before placing the first note");
            click("addOpen");
            Action<uint> placeOpen = tick =>
            {
                Check(timeline.ClickTimeline(new Point(timeline.LaneCenter(0), timeline.Y(tick)), none) &&
                    timeline.Selected != null && timeline.Selected.Tick == tick && chart.IsOpen(chart.Lane(timeline.Selected)),
                    "OPEN was not placed at " + tick);
            };
            sound.Text = "41";
            placeOpen(300);
            Check(chart.IsOpen(chart.Lane(timeline.Selected)) && chart.Sound(timeline.Selected) == 41, "First OPEN ignored the entered ID");
            sound.Text = "0x2A";
            placeOpen(450);
            Check(chart.Sound(timeline.Selected) == 42, "OPEN preferred a nearby sample over the entered ID");
            placeOpen(525);
            Check(chart.Sound(timeline.Selected) == 42 && sound.Text == "0x2A", "Consecutive OPEN did not reuse the entered ID");
            sound.Clear();
            placeOpen(375);
            Check(chart.Sound(timeline.Selected) == 41, "Clearing the input did not restore the nearby OPEN sound");
            placeOpen(600);
            Check(chart.Sound(timeline.Selected) == 42, "An automatically displayed ID overrode the nearby OPEN sound");
            sound.Text = "0";
            click("addTool");
            timeline.ClickTimeline(new Point(timeline.LaneCenter(1), timeline.Y(488)), none);
            Check(!chart.IsOpen(chart.Lane(timeline.Selected)) && chart.Sound(timeline.Selected) == 0, "Normal placement ignored the explicit zero ID");

            load(0, true);
            chart = timeline.Chart;
            sound.Text = "52";
            var dmStart = new Point(timeline.LaneCenter(1), timeline.Y(300));
            timeline.BeginPointer(dmStart, none);
            timeline.UpdatePointer(new Point(timeline.LaneCenter(2), dmStart.Y));
            Check(!chart.Events.Any(chart.IsNote), "DM committed before release");
            timeline.FinishPointer(new Point(timeline.LaneCenter(4), dmStart.Y - 20), timestamp += 40);
            int[] expected = Timeline.LaneOrder(chart).Skip(1).Take(4).ToArray();
            var hits = chart.Events.Where(chart.IsNote).ToArray();
            Check(hits.Select(chart.Lane).SequenceEqual(expected) && hits.All(note => note.Tick == 300 && chart.Hold(note) == 0),
                "DM horizontal drag did not put separate hits on one tick in native lane order");
            Check(hits.All(note => chart.Sound(note) == 52), "DM simultaneous placement did not use the entered sound ID on each hit");
            timeline.BeginPointer(dmStart, none, timestamp += 40);
            timeline.FinishPointer(new Point(timeline.LaneCenter(6), timeline.Y(375)), timestamp += 40);
            Check(timeline.Selected.Tick == 375 && chart.Lane(timeline.Selected) == Timeline.LaneOrder(chart)[6] &&
                chart.Events.Count(chart.IsNote) == 4, "Dragging an existing DM note did not move it to the new lane and beat");
            click("undo");
            var vertical = new Point(timeline.LaneCenter(6), timeline.Y(360));
            timeline.BeginPointer(vertical, none);
            timeline.FinishPointer(new Point(vertical.X, vertical.Y - 55), timestamp += 40);
            Check(chart.Events.Count(chart.IsNote) == 4 && timeline.Playhead == head, "DM vertical drag placed notes or moved the playhead");
            timeline.BeginPointer(vertical, none);
            timeline.UpdatePointer(new Point(timeline.LaneCenter(8), vertical.Y));
            timeline.CancelPointer();
            timeline.FinishPointer(vertical, timestamp += 40);
            Check(chart.Events.Count(chart.IsNote) == 4, "Cancelled drag still placed a note");
            click("undo");
            Check(!chart.Events.Any(chart.IsNote), "DM simultaneous hits were not a single undo step");
            click("redo");
            Check(chart.Events.Count(chart.IsNote) == 4, "Redo did not restore all DM simultaneous hits");
            Console.WriteLine("WPF placement and sound IDs, existing note drag, double-click HOLD, triple-click OPEN, and M32/XG2 Wailing PASS");
        }

        static void UiDtx(Editor editor, Window window, Timeline timeline, Action<string> click, BindingFlags fields)
        {
            var dir = Path.Combine(Path.GetTempPath(), "gfdm-dtx-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var soundFolder = Path.Combine(dir, "sounds");
            Directory.CreateDirectory(soundFolder);
            var path = Path.Combine(dir, "play_EXT.dtx");
            var wave = Path.Combine(soundFolder, "test.wav");
            var export = Path.Combine(dir, "g0000.sq3");
            try
            {
                var pcm = new Pcm(Enumerable.Range(0, 9600).Select(i => (short)(14000 * Math.Sin(0.09 * i))).ToArray(), 48000, 1);
                pcm.WriteWave(wave);
                File.WriteAllLines(path, new[] {
                    "#TITLE ドラムテスト", "#BPM 120", "#BPM0A: 240", "#PATH_WAV: sounds", "#WAV01 test.wav", "#WAV0A: test.wav", "#WAV0B skipped.ogg",
                    "#VOLUME01: 50", "#WAVPAN01 -50", "#00008: 000a000000000000", "#00011:0100000001000000",
                    "#00011:0000000100000000", "#00011:01000000 ; overlay", "#00012:0001000000000000", "#00102:0.75", "#00103:0078",
                    "#00111:0001", "#00213:01", "#00024:0000010000000000", "#00028:00010000", "#0002C:00000001", "#00120:01",
                    "#000E8:00000100", "#000A8:00000100", "#0012D:0001", "#00061:000B", "#00101:000A"
                }, Encoding.GetEncoding(932));
                var source = DtxImport.Read(path);
                Check(source.Title == "ドラムテスト" && source.SuggestedDifficulty == 3 && source.Parts.SequenceEqual(new[] { 0, 1, 2 }),
                    "DTX encoding, difficulty hint or instrument discovery");
                var converted = source.Convert(91, 4);
                var dm = converted[0].Sequence.Blocks[1];
                var gf = converted[1].Sequence.Blocks[1];
                var bass = converted[1].Sequence.Blocks[2];
                Check(converted[0].Name == "d0091.sq3" && converted[1].Name == "g0091.sq3" && gf.Label == "MAS-G" && bass.Label == "MAS-B", "DTX SQ3 document grouping");
                var drums = dm.Events.Where(dm.IsNote).ToArray();
                Check(drums.Select(e => e.Tick).SequenceEqual(new uint[] { 0, 75, 150, 188, 188, 450, 675 }) && drums.Count(dm.Auto) == 1,
                    "DTX overlay, mid-beat BPM, hex BPM or continued 3/4 meter was misplaced");
                var sound = drums.Single(dm.Auto);
                Check(dm.Sound(sound) == 11 && source.SkippedSounds == 1 && dm.Volume(drums[0]) == 127 &&
                    converted[0].SoundBanks[0].RawVolume(converted[0].SoundBanks[0].Find(1)) == 90,
                    "DTX skipped audio or volume/base-36 ID changed the chart");
                var gfNotes = gf.Events.Where(gf.IsNote).ToArray();
                var bassNote = bass.Events.Single(bass.IsNote);
                Check(gfNotes.Length == 2 && gfNotes[0].Tick == 112 && gf.Hold(gfNotes[0]) == 150 && gf.Wail(gfNotes[0]) && gf.Lane(gfNotes[0]) == 1 &&
                    gf.IsOpen(gf.Lane(gfNotes[1])) && bass.Lane(bassNote) == 31 && bass.Hold(bassNote) == 262 && bass.Wail(bassNote), "DTX strings lane, HOLD or Wailing mapping");
                var meter = converted[0].Sequence.Blocks[0].Events.Where(e => e.Bytes[4] == 2).ToArray();
                Check(meter.Length == 2 && meter[1].Tick == 338 && meter[1].Bytes[52] == 3 && meter[1].Bytes[53] == 2, "DTX 3/4 meter field");
                var grid = new BeatGrid(converted[0].Sequence, dm);
                Check(grid.Position(75, 8) == 240 && grid.Snap(73, 8) == 75 && Timeline.Subdivisions(grid, 0, 8).ElementAt(3) == 75,
                    "Editing after import must use the fractional-beat tempo anchor");
                var bank = converted[0].SoundBanks[0];
                var tone = bank.Find(1);
                var backing = converted[0].ImportedBacking;
                Check(tone != null && tone.Pan == 32 && bank.Decoder.Decode(tone).Frames == pcm.Frames && backing.Frames == 81600 &&
                    backing.Samples.Take(144000).All(sample => sample == 0) && backing.Samples.Skip(144000).Any(sample => sample != 0),
                    "DTX WAV bank or delayed backing");
                Editor.Export(converted[1], export);
                Check(Sequence.Read(File.ReadAllBytes(export)).Blocks[2].Events.Count(bass.IsNote) == 1, "DTX could not export its imported bass difficulty");

                var docs = (ComboBox)window.FindName("documents");
                foreach (var previous in (Document[])docs.ItemsSource) previous.MarkSaved();
                var import = (Button)window.FindName("importDtx");
                var toolbar = (Panel)import.Parent;
                Check(import.IsEnabled && Equals(import.Content, "从DTX导入") &&
                    toolbar.Children.IndexOf(import) == toolbar.Children.IndexOf((Button)window.FindName("newFile")) + 1,
                    "DTX button must appear immediately after New SQ3");
                SubmitDialog(window, () => typeof(Editor).GetMethod("ConfigureDtx", fields).Invoke(editor, new object[] { source }), "导入 DTX", panel =>
                {
                    panel.Children.OfType<TextBox>().Single().Text = "91";
                    panel.Children.OfType<ComboBox>().Single().SelectedIndex = 4;
                });
                Check(timeline.Chart.Label == "MAS-D" && ((TextBlock)window.FindName("status")).Text.Contains("1 个音频 ID"), "DTX dialog did not apply import settings and warning");
                click("autoplay");
                WaitFor(() => timeline.AutoPlaying && timeline.Playhead > 0.1, "Imported DTX audio did not play");
                var output = (WaveOutput)typeof(Editor).GetField("automaticAudio", fields).GetValue(editor);
                Check(output.Audio.Detail.Contains("已混入伴奏") && output.Audio.Detail.Contains("1 个缺失自动音色"), "Imported DTX mix missed backing or unresolved AUTO diagnostics");
                click("autoplay");
                timeline.Seek(1.52);
                click("play");
                var accompaniment = (WaveOutput)typeof(Editor).GetField("backingAudio", fields).GetValue(editor);
                WaitFor(() => accompaniment.Active && accompaniment.Position > 73000, "DTX accompaniment did not play through WinMM");
                click("play");
                var opened = (Document[])docs.ItemsSource;
                var before = opened.Select(d => d.Sequence.Encode()).ToArray();
                SubmitDialog(window, () => click("editMusicId"), "修改曲号", panel => panel.Children.OfType<TextBox>().Single().Text = "2345");
                for (int i = 0; i < opened.Length; i++)
                {
                    var encoded = opened[i].Sequence.Encode();
                    Check(Sequence.Read(encoded).MusicId == 2345 && opened[i].DisplayName.Contains("2345") && opened[i].Dirty &&
                        encoded.Take(20).SequenceEqual(before[i].Take(20)) && encoded.Skip(24).SequenceEqual(before[i].Skip(24)),
                        "Changing song ID altered the timing or notes");
                }
                click("undo");
                Check(opened.All(d => d.Sequence.MusicId == 91), "Undo did not restore the song ID for both files");
                click("redo");
                Check(opened.All(d => d.Sequence.MusicId == 2345), "Redo did not restore the changed song ID");
                foreach (var imported in (Document[])docs.ItemsSource) imported.MarkSaved();
                Console.WriteLine("DTX drums, GF and bass, variable timing, WAV/VA3, dialog and automatic playback PASS");
            }
            finally { File.Delete(path); File.Delete(wave); File.Delete(export); Directory.Delete(soundFolder); Directory.Delete(dir); }
        }

        static void Ui(string sample, string splitArchive, string denseArchive, string sharedRoot, string screenshot, string notesSample, bool skipMedia)
        {
            var application = new Application();
            var editor = new Editor();
            var fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var window = (Window)typeof(Editor).GetField("window", fields).GetValue(editor);
            var timeline = (Timeline)typeof(Editor).GetField("timeline", fields).GetValue(editor);
            string status = "";
            Action<string> click = name =>
            {
                var button = (Button)window.FindName(name);
                Check(button.IsEnabled, name + " button is disabled");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                status = ((TextBlock)window.FindName("status")).Text;
            };
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Left = -1500;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Show();
            window.UpdateLayout();
            var chart = timeline.Chart;
            Check(timeline.TimeDirection == 1 && timeline.Y(300) > timeline.JudgeY &&
                timeline.TickAt(timeline.JudgeY + 100) > timeline.TickAt(timeline.JudgeY), "GF must scroll up, drag down advances time");
            Check(timeline.LegendTop < timeline.ChartTop && timeline.ChartTop < timeline.JudgeY, "GF legend must be above the editable lanes");
            CheckCentered(timeline);
            ((ComboBox)window.FindName("snap")).SelectedIndex = 6;
            Check(timeline.Snap == 8, "1/32 selection did not enable the subdivision grid");
            int count = chart.Events.Length;
            timeline.Seek(1.75);
            double barY = timeline.Y(600);
            double laneX = timeline.LaneCenter(0);
            timeline.ClickTimeline(new Point(5, barY), System.Windows.Input.ModifierKeys.None);
            timeline.ClickTimeline(new Point(laneX, barY), System.Windows.Input.ModifierKeys.None);
            Check(timeline.Playhead == 1.75, "Clicking a measure line in select mode moved the playhead");
            click("addTool");
            Check(timeline.AddMode, "Add mode");
            Check(!timeline.ClickTimeline(new Point(laneX, timeline.LegendTop + 10), System.Windows.Input.ModifierKeys.None) &&
                chart.Events.Length == count, "GF lane legend is editable");
            timeline.ClickTimeline(new Point(laneX, barY), System.Windows.Input.ModifierKeys.None);
            Check(chart.Events.Length == count + 1 && timeline.Selected.Tick == 600 && timeline.Playhead == 1.75,
                "Putting a note on the measure line moved the playhead or missed the bar");
            click("undo");
            Check(chart.Events.Length == count, "Undo measure-line placement");
            click("addOpen");
            timeline.ClickTimeline(new Point(timeline.LaneCenter(4), barY), System.Windows.Input.ModifierKeys.None);
            Check(chart.IsOpen(chart.Lane(timeline.Selected)) && timeline.Playhead == 1.75, "OPEN must write the released-fret lane");
            var wailBox = (ComboBox)window.FindName("wail");
            wailBox.SelectedIndex = (int)WailDirection.Down;
            click("apply");
            Check(chart.Wailing(timeline.Selected) == WailDirection.Down, "Down Wailing choice was not written");
            wailBox.SelectedIndex = (int)WailDirection.Front;
            click("apply");
            Check(timeline.PreviewWailingFront && chart.Wailing(timeline.Selected) == WailDirection.Down &&
                status.Contains("轨头预览"), "Unsupported front Wailing wrote gameplay data");
            var wailRules = (ComboBox)window.FindName("wailRules");
            wailRules.SelectedIndex = 1;
            wailBox.SelectedIndex = (int)WailDirection.Front;
            click("apply");
            Check(timeline.Selected.Bytes[49] == 1 && chart.Wailing(timeline.Selected) == WailDirection.Front, "XG2 front was not saved");
            wailRules.SelectedIndex = 0;
            Check(chart.Wailing(timeline.Selected) == WailDirection.Up, "Wailing target switch did not reinterpret the original bytes");
            click("undo"); click("undo"); click("undo");
            click("addTool");
            PlaceTap(timeline, chart.End + 1, 4);
            Check(chart.Events.Length == count && ((TextBlock)window.FindName("status")).Text.Contains("超出"),
                "Out-of-range action did not show its error");
            PlaceTap(timeline, 1800, 4);
            Check(chart.Events.Length == count + 1 && timeline.Selected.Tick == 1800, "Add command");
            ((TextBox)window.FindName("sound")).Text = "23";
            click("apply");
            Check(chart.Sound(timeline.Selected) == 23, "Apply command: " + status);
            timeline.Move(timeline.Selected, 2100, 4, false);
            Check(timeline.Selected.Tick == 2100 && timeline.Playhead == 1.75, "Moving a note must preserve the playhead");
            click("duplicate");
            Check(chart.Events.Length == count + 2, "Duplicate command");
            click("delete");
            Check(chart.Events.Length == count + 1, "Delete command");
            click("undo"); click("redo");
            Check(chart.Events.Length == count + 1, "Undo/redo commands");
            while (((Button)window.FindName("undo")).IsEnabled) click("undo");
            Check(chart.Events.Length == count, "Restore demo");
            click("selectTool");
            timeline.Select(chart.Events.First(e => chart.IsNote(e) && chart.Hold(e) > 0));
            timeline.Seek(1.45);
            window.UpdateLayout();
            if (screenshot != null) Capture(window, screenshot);
            typeof(Editor).GetMethod("TogglePlay", fields).Invoke(editor, null);
            var frame = new DispatcherFrame();
            var stop = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            stop.Tick += (s, e) => { stop.Stop(); frame.Continue = false; };
            stop.Start();
            Dispatcher.PushFrame(frame);
            Check(timeline.Playhead > 1.6, "Playback clock did not advance");
            click("play");
            timeline.Seek(0);
            click("autoplay");
            var rendered = (WaveOutput)typeof(Editor).GetField("automaticAudio", fields).GetValue(editor);
            WaitFor(() => timeline.AutoPlaying && timeline.Playhead > 0.3 && timeline.Combo > 0,
                "Autoplay sample clock and combo did not advance");
            Check(rendered.Audio.Samples.Any(x => x != 0) && rendered.Audio.Detail.Contains("89 个合成音色"), "Demo has no synthetic keysounds");
            click("autoplay");
            Check(!timeline.AutoPlaying && rendered.Paused, "Autoplay pause");
            timeline.Seek(2.5);
            click("autoplay");
            WaitFor(() => timeline.Playhead > 2.62, "Autoplay did not resume at the seek point");
            click("autoplay");
            PlaceTap(timeline, 1800, 4);
            Check(rendered.Audio == null, "Edit kept a stale render");
            click("undo");
            if (sample != null)
            {
                var documents = Editor.ReadPath(sample);
                Check(documents.Length >= 2, "IFS track imports");
                var chosen = documents.First(d => d.Name.StartsWith("g", StringComparison.OrdinalIgnoreCase));
                var ready = chosen.Sequence.Blocks.First(b => b.Editable);
                Check(chosen.Backing(ready) != null, "Related BGM not found");
                LoadStandalone(editor, fields, sample);
                Check(timeline.TimeDirection == -1 && timeline.Y(300) < timeline.JudgeY &&
                    timeline.TickAt(timeline.JudgeY - 100) > timeline.TickAt(timeline.JudgeY), "DM must scroll down, drag up advances time");
                Check(timeline.JudgeY == timeline.ChartBottom && timeline.JudgeY == timeline.LegendTop,
                    "DM pad panel must begin at the end of the editable lanes");
                window.UpdateLayout();
                CheckCentered(timeline);
                click("addTool");
                int drumCount = timeline.Chart.Events.Length;
                double drumPlayhead = timeline.Playhead;
                double previousPadRight = 0;
                for (int i = 0; i < 9; i++)
                {
                    var pad = timeline.DrumPadBounds(i);
                    var art = GameSkin.EmbeddedImage("dm", "pad-" + i.ToString("00"));
                    Check(pad.Top > timeline.JudgeY && pad.Bottom < timeline.ActualHeight && pad.Left > previousPadRight,
                        "DM pad missing, overlapping or outside the panel: " + i);
                    Check(Math.Abs(pad.Width / pad.Height - (double)art.PixelWidth / art.PixelHeight) < 0.001,
                        "DM pad is stretched: " + i);
                    Check(!timeline.ClickTimeline(new Point(pad.Left + pad.Width / 2, pad.Top + pad.Height / 2),
                        System.Windows.Input.ModifierKeys.None), "DM pad is editable: " + i);
                    previousPadRight = pad.Right;
                }
                Check(timeline.Chart.Events.Length == drumCount && timeline.Playhead == drumPlayhead,
                    "Clicking the DM pad panel edited the chart or moved the playhead");
                Check(!timeline.ShowAutoNotes, "DM auto lane must be hidden by default");
                var showAuto = (CheckBox)window.FindName("showAuto");
                showAuto.IsChecked = true;
                CheckCentered(timeline);
                timeline.ClickTimeline(new Point(timeline.AutoTrackCenter(), timeline.Y(0)), System.Windows.Input.ModifierKeys.None);
                Check(timeline.Chart.Auto(timeline.Selected) && timeline.Chart.Events.Length == drumCount + 1,
                    "Optional DM auto lane did not write an automatic sample");
                click("undo");
                showAuto.IsChecked = false;
                click("selectTool");
                if (Path.GetFileName(sample).Equals("m0015_seq.ifs", StringComparison.OrdinalIgnoreCase))
                {
                    Check(timeline.Phrases.Length == 6, "Real phrase count");
                    var phrasePanel = (Border)window.FindName("phrasePanel");
                    var phraseRows = (StackPanel)window.FindName("phraseRows");
                    Check(phrasePanel.Visibility == Visibility.Visible && phraseRows.Children.Count == 6, "Phrase panel did not open automatically");
                    double originalWidth = window.Width;
                    window.Width = window.MinWidth;
                    window.UpdateLayout();
                    Check(phrasePanel.ActualWidth >= 165 && timeline.ActualWidth >= 480, "Phrase pane crowded the minimum-size timeline");
                    CheckCentered(timeline);
                    window.Width = originalWidth;
                    window.UpdateLayout();
                    timeline.Seek(19.15);
                    var second = timeline.Phrases[1];
                    Check(second.NativeTick == 5760 && timeline.Y(second.Seconds * timeline.Chart.Rate) < timeline.JudgeY,
                        "DM phrase marker must reach the judge line at its native time");
                    Check(Equals(((Button)phraseRows.Children[0]).Tag, "Current"), "Current Phrase should follow seek");
                    var markerY = timeline.Y(second.Seconds * timeline.Chart.Rate);
                    int badgeX = Enumerable.Range(1, (int)timeline.ActualWidth).FirstOrDefault(x =>
                        timeline.PhraseMarkerAt(new Point(x, markerY)) == second);
                    Check(badgeX != 0, "Phrase start badge must be clickable");
                    timeline.ClickTimeline(new Point(badgeX, markerY), System.Windows.Input.ModifierKeys.None);
                    Check(Math.Abs(timeline.Playhead - 19.2) < 0.0001, "Intentional Phrase badge jump stopped working");
                    click("phrase");
                    Check(phrasePanel.Visibility == Visibility.Collapsed && timeline.Phrases.Length == 6, "Collapse only the navigation");
                    window.UpdateLayout();
                    CheckCentered(timeline);
                    click("phrase");
                    Check(phrasePanel.Visibility == Visibility.Visible, "Reopen navigation");
                    ((Button)phraseRows.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(Math.Abs(timeline.Playhead - 19.2) < 0.0001 && Equals(((Button)phraseRows.Children[1]).Tag, "Current") &&
                        ((Button)window.FindName("phrase")).Content.Equals("Phrase 02 / 06"), "Single-click Phrase jump");
                    click("phrasePrevious");
                    Check(timeline.Playhead == 0 && !((Button)window.FindName("phrasePrevious")).IsEnabled, "Previous phrase from P02");
                    click("phraseNext");
                    Check(Math.Abs(timeline.Playhead - 19.2) < 0.0001, "Next phrase from P01");
                    if (screenshot != null)
                    {
                        Capture(window, Path.Combine(Path.GetDirectoryName(screenshot), Path.GetFileNameWithoutExtension(screenshot) + "-phrase.png"));
                        timeline.Seek(19.22);
                        Capture(window, Path.Combine(Path.GetDirectoryName(screenshot), Path.GetFileNameWithoutExtension(screenshot) + "-dm.png"));
                    }
                    timeline.Seek(0);
                }
                UiSoundId(editor, window, timeline, click, fields);
                if (!skipMedia)
                {
                    click("backing");
                    WaitFor(() => (bool)typeof(Editor).GetField("audioReady", fields).GetValue(editor),
                        "MediaPlayer BGM did not load", 9000);
                    click("play");
                    WaitFor(() => timeline.Playhead > 0.25, "BGM playback did not advance");
                    click("play");
                }
                Check(timeline.Skin != null && timeline.Skin.Note(false, 6) != null, "Original drum skin did not load");
                click("autoplay");
                WaitFor(() => timeline.AutoPlaying && timeline.Playhead > 1.3, "Real IFS autoplay did not advance");
                var speeds = (ComboBox)window.FindName("speed");
                var audioBeforeSpeed = rendered.Audio;
                speeds.SelectedIndex = speeds.Items.IndexOf("×5.0");
                WaitFor(() => timeline.GameScrollCoefficient == 5 && timeline.Playhead > 1.6,
                    "In-play change did not finish the native SPEED transition");
                Check(ReferenceEquals(audioBeforeSpeed, rendered.Audio) && timeline.UseGameSpeed, "SPEED must reuse the original audio");
                var fps = (TextBlock)window.FindName("frameRate");
                WaitFor(() => fps.Text != "— FPS", "Live FPS indicator did not update");
                Console.WriteLine("Actual WPF frames on test display: " + fps.Text);
                double audioSeconds = (double)rendered.Position / rendered.Audio.Rate;
                Check(Math.Abs(timeline.Playhead - audioSeconds) < 0.12,
                    String.Format("Interpolated preview drifted away from actual audio (preview {0:F3}, audio {1:F3} sec)",
                        timeline.Playhead, audioSeconds));
                Check(rendered.Audio.Detail.Contains("原音色") && !rendered.Audio.Detail.Contains("· 0 个原音色"), "No native VA3 keysounds used");
                Check(rendered.Audio.Detail.Contains("已混入伴奏"), "No native BGM used in automatic playback");
                if (Path.GetFileName(sample).Equals("m0015_seq.ifs", StringComparison.OrdinalIgnoreCase))
                {
                    timeline.Seek(19.10);
                    WaitFor(() => Equals(((Button)((StackPanel)window.FindName("phraseRows")).Children[1]).Tag, "Current"),
                        "Automatic playback did not highlight the next Phrase");
                }
                click("autoplay");
                ((ComboBox)window.FindName("documents")).SelectedIndex = 1;
                Check(timeline.TimeDirection == 1 && timeline.Skin.Note(true, 0) != null &&
                    timeline.Skin.Open != null && timeline.Skin.Wail != null, "Original GF skin did not load");
                window.UpdateLayout();
                CheckCentered(timeline);
                string xml = PhraseTable.FindNearby(sample);
                if (xml != null)
                {
                    string loose = Path.Combine(Path.GetTempPath(), "chart-phrase-" + Guid.NewGuid().ToString("N") + ".sq3");
                    try
                    {
                        File.WriteAllBytes(loose, chosen.Sequence.Encode());
                        LoadStandalone(editor, fields, loose);
                        Check(timeline.Phrases.Length == 0 && ((Border)window.FindName("phrasePanel")).Visibility == Visibility.Collapsed,
                            "Detached SQ3 should have no implicit unrelated table");
                        typeof(Editor).GetMethod("LoadPhraseTable", fields).Invoke(editor, new object[] { xml });
                        Check(timeline.Phrases.Length > 0 && ((Border)window.FindName("phrasePanel")).Visibility == Visibility.Visible,
                            "Manual Phrase import should open navigation");
                    }
                    finally { File.Delete(loose); }
                }
                if (Path.GetFileName(sample).Equals("m0015_seq.ifs", StringComparison.OrdinalIgnoreCase))
                    UiIfsAudio(editor, window, timeline, click, fields, sample, documents);
            }
            if (splitArchive != null)
                UiIfsAudio(editor, window, timeline, click, fields, splitArchive, Editor.ReadPath(splitArchive));
            if (sharedRoot != null)
            {
                var catalog = new Catalog(sharedRoot, 4);
                var docs = Editor.ReadClassic(catalog.Songs.First(s => s.Id == "1442"));
                typeof(Editor).GetMethod("SetDocuments", fields).Invoke(editor, new object[] { docs });
                Check(timeline.TimeDirection == -1 && timeline.Skin != null && timeline.Skin.Note(false, 5) != null,
                    "Original classic drum skin");
                timeline.Seek(5);
                click("autoplay");
                WaitFor(() => timeline.AutoPlaying && timeline.Playhead > 5.4, "V4 autoplay did not advance");
                Check(rendered.Audio.Detail.Contains("已混入伴奏") && !rendered.Audio.Detail.Contains("· 0 个原音色"),
                    "V4 autoplay did not mix VA3 and BGM");
                click("autoplay");
                ((ComboBox)window.FindName("documents")).SelectedIndex = 1;
                Check(timeline.Chart.Strings && timeline.Skin.Note(true, 2) != null && timeline.Skin.Open != null,
                    "Original classic guitar skin");
            }
            if (denseArchive != null)
            {
                LoadStandalone(editor, fields, denseArchive);
                MeasureFrameWork(timeline, timeline.Chart);
            }
            UiGestures(editor, window, timeline, click, fields);
            UiDifficulties(editor, window, timeline, click, fields);
            if (notesSample != null)
                UiNotesInfo(editor, window, click, fields, notesSample);
            UiDtx(editor, window, timeline, click, fields);
            window.Close();
            application.Shutdown();
        }

        static void UiIfsAudio(Editor editor, Window window, Timeline timeline, Action<string> click, BindingFlags fields,
            string sample, Document[] documents)
        {
            string folder = Path.GetDirectoryName(sample);
            string stem = Path.GetFileNameWithoutExtension(sample).Split('_')[0];
            string bgm = Path.Combine(folder, stem + "_bgm.ifs");
            var attach = typeof(Editor).GetMethod("AttachIfsAudio", fields);
            var backing = (WaveOutput)typeof(Editor).GetField("backingAudio", fields).GetValue(editor);
            var automatic = (WaveOutput)typeof(Editor).GetField("automaticAudio", fields).GetValue(editor);
            foreach (var original in documents.Where(document => document.Sequence.Modern))
            {
                string loose = Path.Combine(Path.GetTempPath(), "chart-ifs-audio-" + Guid.NewGuid().ToString("N") + ".sq3");
                try
                {
                    byte[] sequence = original.Sequence.Encode();
                    File.WriteAllBytes(loose, sequence);
                    LoadStandalone(editor, fields, loose);
                    var charts = (ComboBox)window.FindName("charts");
                    var first = original.Sequence.Blocks.First(block => block.Editable);
                    if (first.Strings)
                        charts.SelectedItem = charts.Items.OfType<SequenceBlock>().First(block => block.Part == 1);
                    var chart = timeline.Chart;
                    var document = (Document)typeof(Editor).GetField("doc", fields).GetValue(editor);
                    Check(document.Backing(chart) == null && document.Bank(chart) == null && backing.Audio == null,
                        "Detached SQ3 picked up unrelated sound");
                    timeline.Seek(1.5);
                    attach.Invoke(editor, new object[] { first.Strings ? new[] { sample } : new[] { bgm, sample } });
                    var bank = (SoundBank)typeof(Editor).GetMethod("CurrentSoundBank", fields).Invoke(editor, null);
                    string id = stem.Substring(1);
                    Check(bank != null && bank.Name == "spu" + id + (first.Strings ? "g.va3" : "d.va3") &&
                        bank.Decoder.Samples.Any(tone => tone.Valid), "IFS import did not expose the VA3");
                    var asset = document.IfsBacking(chart);
                    Check(asset != null && asset.Name.StartsWith("bgm" + id + (first.Strings ? "d_bk" : "_gbk")) &&
                        backing.Audio != null && backing.Audio.Samples.Any(value => value != 0),
                        "IFS import did not expose the proper instrument backing");
                    Check(ReferenceEquals(chart, timeline.Chart) && timeline.Playhead == 1.5 && !document.Dirty &&
                        document.Sequence.Encode().SequenceEqual(sequence), "IFS audio import altered the chart or playhead");
                    click("backing");
                    click("play");
                    WaitFor(() => backing.Active && timeline.Playhead > 1.75, "Imported IFS BGM playback did not advance");
                    click("play");
                    click("autoplay");
                    WaitFor(() => timeline.AutoPlaying && timeline.Playhead > 2, "Imported IFS autoplay did not advance");
                    Check(automatic.Audio.Detail.Contains("已混入伴奏") && !automatic.Audio.Detail.Contains("· 0 个原音色"),
                        "Imported IFS autoplay did not mix the native VA3 and BGM");
                    click("autoplay");
                    if (first.Strings)
                    {
                        var bass = charts.Items.OfType<SequenceBlock>().FirstOrDefault(block => block.Part == 2);
                        if (bass != null)
                        {
                            charts.SelectedItem = bass;
                            Check(Equals(document.IfsBacking(bass), typeof(Editor).GetField("activeIfsBacking", fields).GetValue(editor)),
                                "Bass chart retained the guitar backing");
                            charts.SelectedItem = chart;
                            Check(backing.Audio != null, "Switching back did not restore the guitar backing");
                        }
                    }
                }
                finally { File.Delete(loose); }
            }
            Console.WriteLine("{0}: standalone SQ3 IFS audio import, VA3, WinMM BGM, and autoplay PASS", stem);
        }

        static void MeasureFrameWork(Timeline timeline, SequenceBlock chart)
        {
            var watch = new System.Diagnostics.Stopwatch();
            var samples = new double[1200];
            timeline.Playhead = 5;
            timeline.Snap = 8;
            timeline.PixelsPerSecond = 75;
            timeline.AutoPlaying = true;
            timeline.DrawFrame();
            for (int i = 0; i < samples.Length; i++)
            {
                timeline.Playhead = 5 + i / 120.0;
                watch.Restart();
                timeline.DrawFrame();
                samples[i] = watch.Elapsed.TotalMilliseconds;
            }
            Array.Sort(samples);
            Console.WriteLine("{0} frames prepared on {1} ({2} notes), p95 {3:0.00} ms", samples.Length,
                chart.Label, chart.Events.Count(chart.IsNote), samples[samples.Length * 95 / 100]);
        }

        static void VerifyNotesInfo()
        {
            const uint id = 91;
            var guitar = Sequence.New(true, 1, id, 120, 8, false);
            var drum = Sequence.New(true, 0, id, 120, 8, false);
            var g = guitar.Blocks.Single(block => block.Editable);
            var d = drum.Blocks.Single(block => block.Editable);
            var gfBeats = new BeatGrid(guitar, g);
            var dmBeats = new BeatGrid(drum, d);
            g.Events = g.InsertNotes(new[] {
                g.Edit(null, 300, 21, false, 0, 127, 64, 75, WailDirection.Up, gfBeats),
                g.Edit(null, 450, 0, false, 1, 127, 64, 0, WailDirection.None, gfBeats),
                g.Edit(null, 525, 2, true, 2, 127, 64, 0, WailDirection.None, gfBeats)
            });
            d.Events = d.InsertNotes(new[] {
                d.Edit(null, 300, 1, false, 0, 127, 0, 0, WailDirection.None, dmBeats),
                d.Edit(null, 300, 8, false, 1, 127, 0, 0, WailDirection.None, dmBeats),
                d.Edit(null, 450, 0, true, 2, 127, 0, 0, WailDirection.None, dmBeats)
            });
            var table = new XDocument(new XElement("seq_xg"));
            var row = new NotesInfo(id, new[] { guitar, drum }).Merge(table).Root.Element("seq_info");
            var strings = row.Element("gf").Element("seq_type0").Element("diff_level1");
            var pads = row.Element("dm").Element("diff_level1");
            Check((int)strings.Element("notes_nr") == 2 && (string)strings.Element("fret") == "1 0 1 0 1 1" &&
                (int)strings.Element("fret").Attribute("__count") == 6, "OPEN, chords, HOLD/Wailing or AUTO distorted GF counts");
            Check((int)pads.Element("notes_nr") == 2 && (string)pads.Element("pad") == "0 1 0 0 0 0 0 0 1" &&
                (int)pads.Element("pad").Attribute("__count") == 9 && row.Descendants("notes_nr").Count() == 15,
                "DM simultaneous hits did not preserve native pad order or empty slots");
            Console.WriteLine("Notes info: chord, OPEN, HOLD, Wailing, AUTO, native drum lanes, and standalone XML PASS");
        }

        static void VerifyEditedNotesInfo(string path)
        {
            string template = PhraseTable.FindNearbyXml(path, NotesInfo.FileName);
            Check(template != null, "Missing sample notes_info.xml");
            var info = new NotesInfo(1725, new[] { Sequence.Read(File.ReadAllBytes(path)) });
            var baseline = XDocument.Load(template);
            var expected = new XDocument(baseline);
            var row = expected.Root.Elements("seq_info").Single(item => (uint)item.Element("music_id") == 1725);
            var master = row.Element("gf").Element("seq_type0").Element("diff_level4");
            Check((int)master.Element("notes_nr") == 0, "Sample MAS-G already exists in the original table");
            master.Element("notes_nr").Value = "378";
            master.Element("fret").Value = "64 96 117 79 37 73";
            string output = Path.Combine(Path.GetTempPath(), "gfdm-notes-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                info.Export(template, output);
                Check(XNode.DeepEquals(expected, XDocument.Load(output)) && XNode.DeepEquals(baseline, XDocument.Load(template)),
                    "Merging 1725 changed fields outside MAS-G, or changed the source table");
            }
            finally { File.Delete(output); }
            Console.WriteLine("1725 notes info: real MAS-G 378 / 64 96 117 79 37 73, all unrelated XML rows identical PASS");
        }

        static void UiNotesInfo(Editor editor, Window window, Action<string> click, BindingFlags fields, string path)
        {
            LoadStandalone(editor, fields, path);
            string preview = null;
            var queued = window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && w.Title == "音符统计 · 1725");
                if (dialog == null) return;
                preview = ((Panel)dialog.Content).Children.OfType<TextBox>().Single().Text;
                dialog.Close();
            }));
            click("exportNotesInfo");
            if (queued.Status != DispatcherOperationStatus.Completed) queued.Abort();
            Check(preview != null && preview.Contains("MAS-G") && preview.Contains("378    64 96 117 79 37 73"),
                "1725 notes info preview did not open or show the pending master statistics");
            Console.WriteLine("1725 WPF notes info preview PASS");
        }

        static void VerifyDtxZip()
        {
            string root = Path.Combine(Path.GetTempPath(), "studio-zip-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string wav = Path.Combine(root, "outside.wav"), zip = Path.Combine(root, "charts.zip");
                new Pcm(new short[] { 2000, -2000, 12000, -12000 }, 48000, 1).WriteWave(wav);
                using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create, Encoding.UTF8))
                {
                    Action<string, string> text = (name, content) =>
                    {
                        using (var writer = new StreamWriter(archive.CreateEntry(name).Open(), Encoding.UTF8)) writer.Write(content);
                    };
                    text("Set/SET.def", "#L1LABEL: BASIC\n#L1FILE:chart.dtx");
                    text("Set/Chart.DTX", "#TITLE ZIP test\n#BPM 120\n#PATH_WAV ../Sounds\n#PREVIEW ../Sounds/PAD.wav\n" +
                        "#WAV01 PAD.wav\n#WAV02 " + wav + "\n#WAV03 ../../outside.wav\n#00001:01\n#00011:01020300\n");
                    archive.CreateEntryFromFile(wav, "sounds/pad.WAV");
                }
                string preview;
                using (var archive = new DtxZip(zip))
                {
                    var chart = archive.Charts.Single();
                    Check(chart.Difficulty == 1, "ZIP SET.def level mapping");
                    var source = archive.Read(chart);
                    var doc = source.Convert(1318, source.SuggestedDifficulty).Single();
                    Check(source.SkippedSounds == 2 && doc.SoundBanks[0].Find(1) != null && doc.SoundBanks[0].Find(2) == null &&
                        doc.SoundBanks[0].Find(3) == null, "ZIP resolver should only read archive files");
                    Check(doc.ImportedBacking != null && doc.ImportedBacking.Samples.Any(s => s != 0), "ZIP BGM output");
                    preview = source.Preview;
                    archive.CloseArchive();
                    Check(File.Exists(preview), "ZIP preview should stay available after closing input");
                }
                Check(!File.Exists(preview), "ZIP temporary media was not removed");
                string multi = Path.Combine(root, "0031.multiple.zip"), other = Path.Combine(root, "other.wav");
                new Pcm(new short[] { -12000, -10000, -8000, -6000 }, 48000, 1).WriteWave(other);
                using (var archive = ZipFile.Open(multi, ZipArchiveMode.Create, Encoding.UTF8))
                {
                    using (var writer = new StreamWriter(archive.CreateEntry("SET.def").Open()))
                        writer.Write("#L1LABEL: MASTER\n#L1FILE: bsc.dtx\n");
                    using (var writer = new StreamWriter(archive.CreateEntry("bsc.dtx").Open()))
                        writer.Write("#BPM 120\n#WAV01 a.wav\n#00011:01\n#00024:01\n");
                    using (var writer = new StreamWriter(archive.CreateEntry("mstr.dtx").Open()))
                        writer.Write("#BPM 120\n#WAV01 b.wav\n#00011:01\n");
                    archive.CreateEntryFromFile(wav, "a.wav");
                    archive.CreateEntryFromFile(other, "b.wav");
                }
                using (var archive = new DtxZip(multi))
                {
                    var doc = archive.Convert(archive.Songs().Single());
                    var sequence = Sequence.Read(doc.Sequence.Encode());
                    var dm = sequence.Blocks.Where(b => b.Editable && b.Part == 0).ToArray();
                    Check(doc.Name == "m0031.sq3" && sequence.MusicId == 31 && dm.Select(b => b.Level).SequenceEqual(new[] { 1, 4 }) &&
                        sequence.Blocks.Any(b => b.Editable && b.Part == 1 && b.Level == 1), "Filename priority or mixed instrument SQ3");
                    var bank = doc.SoundBanks[0];
                    var tones = dm.Select(b => bank.Find(b.Sound(b.Events.Single(b.IsNote)))).ToArray();
                    Check(tones[0].Id != tones[1].Id && bank.Decoder.Decode(tones[0]).Samples[0] > 0 && bank.Decoder.Decode(tones[1]).Samples[0] < 0,
                        "Same source ID with different sounds was not remapped");
                }
                string sets = Path.Combine(root, "sets");
                Directory.CreateDirectory(sets);
                File.WriteAllText(Path.Combine(sets, "SET.def"), "#TITLE First\n#L1LABEL BASIC\n#L1FILE first.dtx\n" +
                    "#TITLE: Second\n#L1LABEL: MASTER\n#L1FILE: second.dtx\n", Encoding.Unicode);
                foreach (string name in new[] { "first.dtx", "second.dtx", "second-master.dtx" })
                    File.WriteAllText(Path.Combine(sets, name), "#TITLE 同曲名\n#BPM 120\n#00011:01", Encoding.GetEncoding(932));
                using (var archive = new DtxZip(sets))
                {
                    var songs = archive.Songs();
                    Check(songs.Length == 3 && songs.Any(g => g.Single().SuggestedDifficulty == 1), "Separate SET songs and UTF-16 difficulty mapping");
                }
                string conflict = Path.Combine(sets, "conflict");
                Directory.CreateDirectory(conflict);
                foreach (string name in new[] { "bsc.dtx", "copy-bsc.dtx" })
                    File.WriteAllText(Path.Combine(conflict, name), "#TITLE 重複\n#BPM 120\n#00011:01", Encoding.GetEncoding(932));
                using (var archive = new DtxZip(conflict))
                {
                    bool collision = false;
                    try { archive.Convert(archive.Songs().Single()); }
                    catch (InvalidDataException error) { collision = error.Message.Contains("重复谱面"); }
                    Check(collision, "Duplicate instrument difficulty allowed");
                }
                string invalid = Path.Combine(root, "invalid.zip");
                using (var archive = ZipFile.Open(invalid, ZipArchiveMode.Create)) archive.CreateEntry("../unexpected.dtx");
                bool rejected = false;
                try { using (var archive = new DtxZip(invalid)) { } }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected, "ZIP with a traversal member should be rejected");
                Console.WriteLine("ZIP/Directory SET.def, song grouping, slot conflicts, audio, path boundaries and cleanup PASS");
            }
            finally { Directory.Delete(root, true); }
        }

        static void VerifyDtxZipUi(string path)
        {
            var app = new Application();
            var editor = new Editor();
            var fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var owner = (Window)typeof(Editor).GetField("window", fields).GetValue(editor);
            owner.ShowActivated = false;
            owner.ShowInTaskbar = false;
            owner.Left = -1500;
            owner.WindowStartupLocation = WindowStartupLocation.Manual;
            owner.Show();
            var open = owner.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                typeof(Editor).GetMethod("OpenDtxPath", fields).Invoke(editor, new object[] { path })));
            WaitFor(() => open.Status == DispatcherOperationStatus.Completed && owner.IsEnabled, "ZIP batch import did not complete", 30000);
            Check(!owner.OwnedWindows.OfType<Window>().Any(w => w.IsVisible), "ZIP should open without a selection dialog");
            var doc = (Document)typeof(Editor).GetField("doc", fields).GetValue(editor);
            var charts = doc.Sequence.Blocks.Where(b => b.Editable).ToArray();
            var audio = ((WaveOutput)typeof(Editor).GetField("backingAudio", fields).GetValue(editor)).Audio;
            Check(((Document[])((ComboBox)owner.FindName("documents")).ItemsSource).Length == 1 && doc.Name == "d1318.sq3" &&
                doc.Sequence.MusicId == 1318 && charts.Select(c => c.Level).SequenceEqual(new[] { 1, 2, 3, 4 }) &&
                charts.Select(c => c.Events.Count(c.IsNote)).SequenceEqual(new[] { 455, 752, 1030, 1360 }) &&
                doc.SoundBanks[0].Decoder.Samples.Count == 15 && audio == doc.ImportedBacking && audio.Samples.Any(s => s != 0),
                "Yggdrasill ZIP should load all four difficulties and audio in one SQ3");
            Check(charts.All(c => c.Events.Where(c.IsNote).Count(e => c.Sound(e) == 0) == 1 &&
                c.Events.Where(c.IsNote).Where(e => c.Sound(e) != 0).All(e => doc.SoundBanks[0].Find(c.Sound(e)) != null)),
                "Each difficulty should keep all referenced keysounds except its undefined WAV1C");
            var options = new PackageOptions();
            CustomCli.Prefill(options, new[] { doc });
            Check(Enumerable.SequenceEqual(CustomPackage.Levels.Skip(1).Select(l => options.Difficulty["drum"][l]), new[] { 380, 560, 720, 910 }),
                "Yggdrasill ZIP difficulty ratings");
            Check(doc.DtxInputs.SelectMany(d => d.AudioFailures).Distinct().SequenceEqual(new[] { "1C · 缺失音频引用" }), "Yggdrasill ZIP missing WAV reference");
            string cover = doc.DtxSource.Cover, preview = doc.DtxSource.Preview;
            Check(File.Exists(cover) && File.Exists(preview), "ZIP package metadata media should remain available");
            Check(!Directory.GetFiles(Path.GetDirectoryName(cover), "*.mp4").Any(), "Unreferenced video should not be unpacked");
            string exported = Path.Combine(Path.GetDirectoryName(cover), "d1318.sq3");
            Editor.Export(doc, exported);
            var reopened = Editor.ReadPath(exported).Single();
            Check(reopened.Sequence.Blocks.Where(b => b.Editable).Select(b => b.Level).SequenceEqual(new[] { 1, 2, 3, 4 }),
                "All four difficulties should be saved together and reopen from SQ3");
            doc.MarkSaved();
            owner.Close();
            app.Shutdown();
            Check(!File.Exists(cover) && !File.Exists(preview), "Editor closing should release the ZIP media");
            Console.WriteLine("WPF ZIP auto import, one SQ3, four difficulties, correct ratings, shared keysounds and 135.95 s backing PASS");
        }

        [STAThread]
        public static void Main(string[] args)
        {
            // Every test Editor uses isolated preferences, independently of the player's language and paths.
            Environment.SetEnvironmentVariable("GFDM_STUDIO_SETTINGS", Path.Combine(Path.GetTempPath(),
                "gfdm-studio-test-settings-" + Guid.NewGuid().ToString("N"), "settings.json"));
            if (args.Length == 2 && args[0] == "--settings")
            {
                CustomUserSettingsTest.Run(Path.Combine(args[1], "core"));
                CustomSettingsUiTest.Run(Path.Combine(args[1], "ui"));
                return;
            }
            // Existing editor behavior fixtures intentionally inspect Chinese labels; do not rely on the product default.
            new CustomUserSettings { Language = "zh-CN" }.Save();
            CustomLocalization.SetLanguage("zh-CN");
            if (args.Length == 2 && args[0] == "--tone-clip")
            {
                CustomToneClipTest.Run(args[1]);
                return;
            }
            if (args.Length == 2 && args[0] == "--tone-clip-ui")
            {
                CustomToneClipUiTest.Run(args[1]);
                return;
            }
            if ((args.Length == 2 || args.Length == 3) && args[0] == "--hook-package")
            {
                CustomHookPackageSaveTest.Run(args[1], args.Length == 3 ? args[2] : null);
                return;
            }
            if (args.Length == 2 && args[0] == "--hook-package-ui")
            {
                CustomHookPackageUiTest.Run(args[1]);
                return;
            }
            if (args.Length == 2 && args[0] == "--native-volume")
            {
                CustomDrumVolumeTest.Run(Path.Combine(args[1], "policy"));
                CustomDtxVolumeMigrationTest.Run(Path.Combine(args[1], "migration"));
                CustomDtxVolumeTest.Run(Path.Combine(args[1], "import"));
                CustomLegacyBankVolumeTest.Run(Path.Combine(args[1], "legacy-bank"));
                CustomVolumeStatisticsTest.Run();
                var volumeApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                try
                {
                    CustomVolumeStatisticsUiTest.Run(Path.Combine(args[1], "statistics"));
                    CustomTrackVolumeTest.Run(Path.Combine(args[1], "tracks"));
                }
                finally { volumeApp.Shutdown(); }
                return;
            }
            if (args.Length == 2 && args[0] == "--volume-migration")
            {
                CustomDtxVolumeMigrationTest.Run(args[1]);
                return;
            }
            if (args.Length == 2 && args[0] == "--volume-statistics")
            {
                CustomVolumeStatisticsTest.Run();
                CustomVolumeStatisticsUiTest.Run(args[1]);
                return;
            }
            if (args.Length == 2 && args[0] == "--drum-volume")
            {
                CustomDrumVolumeTest.Run(args[1]);
                return;
            }
            if (args.Length == 2 && args[0] == "--track-volume")
            {
                CustomTrackVolumeTest.Run(args[1]);
                return;
            }
            if (args.Length == 2 && args[0] == "--append-project")
            {
                CustomAppendTest.Run(args[1]);
                return;
            }
            if (args.Length == 4 && args[0] == "--split-dtx")
            {
                CustomSplitImportTest.Run(args[1], args[2], args[3]);
                return;
            }
            if (args.Length == 2 && args[0] == "--edit-project")
            {
                ProjectTest.EditProject(args[1]);
                return;
            }
            if (args.Length == 4 && args[0] == "--native-layout")
            {
                ProjectTest.NativeLayout(args[1], args[2], args[3]);
                return;
            }
            if (args.Length == 4 && args[0] == "--game-xml")
            {
                ProjectTest.GameXml(args[1], args[2], args[3]);
                return;
            }
            if (args.Length > 0 && args[0] == "--dtx-zip")
            {
                VerifyDtxZip();
                if (args.Length > 1) VerifyDtxZipUi(args[1]);
                return;
            }
            if (args.Length == 5 && args[0] == "--studio-project")
            {
                ProjectTest.Run(args[1], args[2], args[3], args[4]);
                return;
            }
            if (args.Contains("--studio-ui") || (args.Length == 2 && args[0] == "--studio-project-ui"))
            {
                bool projectUi = args[0] == "--studio-project-ui";
                var app = new Application();
                var editor = new Editor();
                var owner = (Window)typeof(Editor).GetField("window", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(editor);
                owner.ShowActivated = false;
                owner.ShowInTaskbar = false;
                owner.Left = -1500;
                owner.WindowStartupLocation = WindowStartupLocation.Manual;
                owner.Show();
                if (projectUi)
                {
                    typeof(Editor).GetMethod("OpenProject", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(editor, new object[] { args[1] });
                    var charts = ((ComboBox)owner.FindName("charts")).ItemsSource.Cast<SequenceBlock>();
                    Check(((Button)owner.FindName("saveFile")).Content.Equals("保存项目") && charts.Count() == 4 &&
                        ((TextBlock)owner.FindName("documentLine")).Text.Contains("20000"), "Project did not load in the WPF editor");
                }
                bool visible = false;
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    var tool = owner.OwnedWindows.OfType<Window>().Single();
                    visible = ((StackPanel)tool.Content).Children.OfType<Button>().Any(b => (string)b.Content ==
                        (projectUi ? "导出 Hook 曲包…" : "生成当前歌曲的 M32-007 曲包"));
                    tool.Close();
                }));
                ((Button)owner.FindName(projectUi ? "project" : "customs")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                owner.Close();
                app.Shutdown();
                Check(visible, "The Studio tools menu did not open");
                Console.WriteLine(projectUi ? "Portable WPF editor, four project charts and Hook export menu PASS" : "Portable WPF editor and Customs tools dialog PASS");
                return;
            }
            Fixtures();
            Console.WriteLine("7 templates, demo, malformed input, SQ3 hold and beat fields PASS");
            VerifyAudioEncoding();
            VerifyDefaultDrums();
            VerifyNotesInfo();
            var drumDraft = Sequence.Read(Sequence.New(true, 0, 42, 120, 8, false, null).Encode());
            Check(drumDraft.Blocks.Length == 1 && drumDraft.DifficultyParts().SequenceEqual(new[] { 0 }) && !drumDraft.Blocks[0].Editable &&
                drumDraft.AddDifficulty(0, 4, null, false).Blocks.Last().Label == "MAS-D", "An empty drum SQ3 could not reopen and add a chart");
            string archive = null, splitArchive = null, denseArchive = null, sharedRoot = null, screenshot = null, notesSample = null;
            int files = 0;
            foreach (string path in args.Where(arg => arg != "--skip-media"))
            {
                if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) { screenshot = path; continue; }
                if (path.EndsWith(".dtx", StringComparison.OrdinalIgnoreCase))
                {
                    var imported = DtxImport.Read(path);
                    var document = imported.Convert(91, 3)[0];
                    var chart = document.Sequence.Blocks.First(block => block.Editable);
                    var bank = document.SoundBanks[chart.Strings ? 1 : 0];
                    Check(imported.AudioFailures.All(failure => failure.EndsWith("缺失音频引用")) && bank != null && bank.Decoder.Samples.Count > 0 &&
                        document.ImportedBacking != null && document.ImportedBacking.Samples.Any(v => v != 0),
                        "Real DTX did not load all audio: " + String.Join("; ", imported.AudioFailures));
                    var mixed = ChartPreview.RenderWithBacking(chart, chart.Events, document.ImportedBacking, bank.Bytes, null, CancellationToken.None);
                    Check(mixed.Samples.Any(v => v != 0) && !mixed.Detail.Contains("· 0 个原音色触发"), "Real DTX did not render audio");
                    Console.WriteLine("DTX {0}: {1} notes, {2} voices, {3:F2}s backing, {4} unresolved audio PASS", imported.Title,
                        chart.Events.Count(chart.IsNote), bank.Decoder.Samples.Count, (double)document.ImportedBacking.Frames / document.ImportedBacking.Rate, imported.SkippedSounds);
                    continue;
                }
                if (path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
                {
                    var decoded = DtxAudioDecoder.Read(path);
                    Check(decoded.Frames > 0 && decoded.Samples.Any(v => v != 0), "MP3 decode is silent");
                    Console.WriteLine("Embedded MP3 decoder PASS");
                    continue;
                }
                if (path.EndsWith(".ifs", StringComparison.OrdinalIgnoreCase))
                {
                    if (Path.GetFileName(path).Equals("m1433_seq-p0.ifs", StringComparison.OrdinalIgnoreCase)) splitArchive = path;
                    else if (archive == null) archive = path;
                    if (Path.GetFileName(path).Equals("m3009_seq.ifs", StringComparison.OrdinalIgnoreCase)) denseArchive = path;
                    var skin = GameSkin.TryLoadModern(path);
                    Check(skin != null && Enumerable.Range(0, 5).All(i => skin.Note(true, i) != null && skin.Header(true, i) != null) &&
                        Enumerable.Range(0, 9).All(i => skin.Note(false, i) != null && skin.Header(false, i) != null), "Modern native skin");
                    foreach (var d in Editor.ReadPath(path))
                    {
                        if (d.Sequence.MusicId == 15)
                            Check(d.Phrases.Select(p => p.Milliseconds).SequenceEqual(new[] { 0, 19200, 35200, 48000, 54400, 70400 }),
                                "Phrase 0015 original addresses");
                        if (d.Sequence.MusicId == 3009)
                            Check(d.Phrases.Length == 10 && d.Phrases[1].Milliseconds == 11803 && d.Phrases[1].NativeTick == 3540,
                                "Phrase 3009 original addresses");
                        if (d.Sequence.MusicId == 1433)
                            Check(d.Phrases.Length == 8 && d.Phrases[1].Milliseconds == 6897, "Split IFS phrase lookup");
                        if (d.Sequence.MusicId == 3004)
                            Check(d.Phrases.Length == 8 && d.Phrases[1].Milliseconds == 11873, "M32-006 phrase lookup");
                        var portions = d.Source.Split(new[] { "  ›  " }, StringSplitOptions.None);
                        var real = GitadoraAudio.Ifs.Members(Path.Combine(Path.GetDirectoryName(path), portions[0]))
                            .Single(member => member.Name == portions[1]);
                        byte[] input = real.Read();
                        if (d.Sequence.MusicId == 15 || d.Sequence.MusicId == 3009) VerifyBank(d);
                        if (d.Sequence.MusicId == 15 || d.Sequence.MusicId == 3009) DifficultyBlocks(Sequence.Read(input));
                        Check(input.SequenceEqual(d.Sequence.Encode()), "IFS source bytes differ");
                        RoundTrip(input);
                        files++;
                    }
                }
                else if (Directory.Exists(path))
                {
                    sharedRoot = path;
                    foreach (int version in Catalog.Versions(path))
                    {
                        var catalog = new Catalog(path, version);
                        var song = catalog.Songs.First(s => s.Id == (version == 8 ? "1814" : "1442"));
                        var documents = Editor.ReadClassic(song);
                        Check(documents.Length == 2, "Shared did not find both files");
                        var skin = GameSkin.TryLoadClassic(catalog);
                        Check(skin != null && skin.Open != null && Enumerable.Range(0, 3).All(i => skin.Note(true, i) != null) &&
                            Enumerable.Range(0, 6).All(i => skin.Note(false, i) != null), "Classic native skin");
                        foreach (var doc in documents)
                        {
                            if (version == 4) VerifyBank(doc);
                            byte[] input = File.ReadAllBytes(doc.Source);
                            Check(input.SequenceEqual(doc.Sequence.Encode()), "Shared source bytes differ");
                            RoundTrip(input);
                            files++;
                        }
                    }
                }
                else
                {
                    if (Path.GetFileName(path).Equals("g1725-edited.sq3", StringComparison.OrdinalIgnoreCase))
                    {
                        VerifyEditedNotesInfo(path);
                        notesSample = path;
                    }
                    RoundTrip(File.ReadAllBytes(path));
                    files++;
                }
            }
            Console.WriteLine("{0} real files round-trip and all editable blocks insert/modify/delete PASS", files);
            var temp = Path.Combine(Path.GetTempPath(), "gfdm-editor-test-" + Guid.NewGuid().ToString("N") + ".sq3");
            var sequence = Sequence.New(true, 1, 91, 120, 16, false);
            var source = new Document { Sequence = sequence, Source = temp };
            try
            {
                bool protectedInput = false;
                try { Editor.Export(source, temp); }
                catch (InvalidDataException) { protectedInput = true; }
                Check(protectedInput && !File.Exists(temp), "Source protection failed");
                source.Source = null;
                Editor.Export(source, temp);
                Editor.Export(source, temp);
                Check(sequence.Encode().SequenceEqual(File.ReadAllBytes(temp)), "Export did not reopen identically");
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            Console.WriteLine("Atomic export, reopen, and source protection PASS");
            bool skipMedia = args.Contains("--skip-media");
            Ui(archive, splitArchive, denseArchive, sharedRoot, screenshot, notesSample, skipMedia);
            if (skipMedia) Console.WriteLine("External MediaPlayer BGM check skipped. WinMM automatic native BGM still checked.");
            Console.WriteLine("WPF direction, 1/32 grid, editor commands, keysound playback, seek, and render invalidation PASS");
        }
    }
}
