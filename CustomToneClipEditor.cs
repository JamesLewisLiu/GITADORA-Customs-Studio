using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using GfdmAudio;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        bool? ChooseToneClipMode(Window owner, string path)
        {
            var dialog = CustomDialog("选择音色制作方式", 436);
            dialog.Owner = owner;
            dialog.Background = window.Background;
            dialog.Foreground = window.Foreground;
            dialog.FontSize = window.FontSize;
            dialog.Resources.MergedDictionaries.Add(window.Resources);
            var panel = (StackPanel)dialog.Content;
            panel.Children.Add(CustomLocalization.PreserveData(new TextBlock { Text = Path.GetFileName(path),
                FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 14) }));
            bool? selected = null;
            Action<bool, string, string> option = (whole, title, description) =>
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
                var button = SoundButton(title);
                button.Name = whole ? "toneWholeFile" : "toneSliceFile";
                button.Width = 154;
                button.MinHeight = 44;
                button.Margin = new Thickness(0, 0, 14, 0);
                button.Click += (s, e) => { selected = whole; dialog.DialogResult = true; };
                row.Children.Add(button);
                row.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = (System.Windows.Media.Brush)window.Resources["Muted"] });
                panel.Children.Add(row);
            };
            option(true, "整段音频", "使用整个文件，直接设置音色 ID 和音量。");
            option(false, "切片选取", "在波形上选取片段，可连续制作多个音色。");
            var cancel = SoundButton("取消");
            cancel.Name = "toneModeCancel";
            cancel.HorizontalAlignment = HorizontalAlignment.Right;
            cancel.Margin = new Thickness(0, 3, 0, 0);
            cancel.IsCancel = true;
            cancel.Click += (s, e) => dialog.DialogResult = false;
            panel.Children.Add(cancel);
            return CustomLocalization.ShowWindow(dialog) == true ? selected : null;
        }

        int? EditToneClip(Window owner, string path, SoundBank defaults, Pcm audio, bool wholeFile)
        {
            var bank = CurrentSoundBank();
            bool gameEdit = project != null && project.Settings.EditMode &&
                (project.HookPackage == null || project.HookPackage.OriginalGameResources);
            if (bank == null && gameEdit && doc.Sequence.Blocks.Any(block => block.Editable && block.Strings == chart.Strings &&
                block.Events.Any(note => block.IsNote(note) && block.Sound(note) > 0 && block.Sound(note) < 0xfff0)))
                throw new InvalidDataException("请先打开原曲 VA3，以保留已有音色。");
            var clip = new ToneClipDialog(this, owner, path, defaults, bank, audio, wholeFile);
            return clip.Show(next =>
            {
                SoundBankChanged();
                doc.SoundBanks[BankIndex] = next;
                if (gameEdit)
                {
                    if (project.Settings.EditSoundBanks == null || project.Settings.EditSoundBanks.Length < 2)
                        Array.Resize(ref project.Settings.EditSoundBanks, 2);
                    project.Settings.EditSoundBanks[BankIndex] = true;
                }
            });
        }

        sealed class ToneClipDialog
        {
            static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
            static readonly Encoding Names = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            readonly Window dialog;
            readonly Editor editor;
            readonly Pcm source;
            readonly SoundBank defaults;
            readonly string sourceName;
            readonly bool wholeFile;
            SoundBank bank;
            readonly CustomToneWaveform waveform;
            readonly TextBox id, volume, name, start, length;
            readonly TextBlock time, duration, end, problem;
            readonly Button preview, stop, add, save;
            readonly CheckBox keepSampling;
            readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            bool editing, changingFields;
            int level = 127, pendingId, selectionStart, selectionLength;
            int? savedId;

            internal ToneClipDialog(Editor editor, Window owner, string path, SoundBank defaults, SoundBank bank, Pcm source, bool wholeFile)
            {
                this.editor = editor;
                this.source = source;
                this.wholeFile = wholeFile;
                sourceName = Path.GetFileNameWithoutExtension(path);
                this.bank = bank;
                this.defaults = defaults;
                using (var stream = typeof(Editor).Assembly.GetManifestResourceStream("toneclip.xaml"))
                    dialog = (Window)XamlReader.Load(stream);
                dialog.Owner = owner;
                dialog.Resources.MergedDictionaries.Add(editor.window.Resources);
                var file = CustomLocalization.PreserveData(Find<TextBlock>("toneFile"));
                file.Text = Path.GetFileName(path);
                var format = Find<TextBlock>("toneFormat");
                format.Text = Time(source.Frames) + "    ·    " + source.Rate + " Hz    ·    " +
                    CustomLocalization.T(source.Channels == 1 ? "单声道" : "双声道");
                waveform = new CustomToneWaveform(source) { Name = "toneWaveform" };
                AutomationProperties.SetName(waveform, "音频波形");
                Find<Border>("toneWaveHost").Child = waveform;
                dialog.RegisterName(waveform.Name, waveform);
                time = Find<TextBlock>("toneTime");
                duration = Find<TextBlock>("toneDuration");
                end = Find<TextBlock>("toneEnd");
                problem = Find<TextBlock>("toneProblem");
                id = Field("toneId", "音色 ID");
                volume = Field("toneVolume", "音量（0–127）");
                name = Field("toneName", "音色名称");
                start = Field("toneStart", "起点（秒）");
                length = Field("toneLength", "长度（秒）");
                preview = Find<Button>("tonePreview");
                stop = Find<Button>("toneStop");
                add = Find<Button>("toneAdd");
                save = Find<Button>("toneSave");
                keepSampling = Find<CheckBox>("toneContinue");
                if (wholeFile)
                {
                    waveform.SetRange(0, source.Frames);
                    waveform.IsHitTestVisible = waveform.Focusable = false;
                    start.IsReadOnly = length.IsReadOnly = true;
                    preview.Content = "试听";
                    foreach (var control in new[] { "toneAll", "toneZoom", "toneFit", "toneHint", "toneContinue" })
                        Find<FrameworkElement>(control).Visibility = Visibility.Collapsed;
                }
                foreach (var field in new[] { start, length, id, volume, name })
                    field.TextChanged += (s, e) => { if (editing && !changingFields) Validate(); };
                waveform.RangeChanged += UpdateRange;
                Find<Button>("toneFit").Click += (s, e) => waveform.Fit();
                Find<Button>("toneZoom").Click += (s, e) => waveform.ZoomSelection();
                Find<Button>("toneAll").Click += (s, e) =>
                {
                    waveform.SetRange(0, source.Frames);
                    UpdateRange();
                };
                preview.Click += (s, e) => Play();
                stop.Click += (s, e) => Stop();
                add.Click += (s, e) => SetEditing(true);
                Find<Button>("toneClose").Click += (s, e) => dialog.DialogResult = false;
                Find<Button>("toneCancel").Click += (s, e) => CancelSettings();
                timer.Tick += (s, e) =>
                {
                    if (!editor.soundAudio.Active || editor.soundAudio.Finished) { Stop(); return; }
                    int frame = waveform.StartFrame + editor.soundAudio.Position;
                    waveform.PlaybackFrame = frame;
                    time.Text = Time(frame);
                };
                dialog.PreviewKeyDown += (s, e) =>
                {
                    if (e.Key == Key.Escape)
                    {
                        e.Handled = true;
                        if (editing) CancelSettings();
                        else dialog.DialogResult = false;
                    }
                    if (e.Key == Key.Space && !(Keyboard.FocusedElement is TextBox) && !e.IsRepeat)
                    {
                        e.Handled = true;
                        if (timer.IsEnabled) Stop();
                        else if (preview.IsEnabled) Play();
                    }
                };
                dialog.Closed += (s, e) => Stop();
                SetEditing(wholeFile);
            }

            internal int? Show(Action<SoundBank> commit)
            {
                save.Click += (s, e) => Save(commit);
                CustomLocalization.ShowWindow(dialog);
                return savedId;
            }
            T Find<T>(string key) where T : FrameworkElement { return (T)dialog.FindName(key); }

            TextBox Field(string key, string caption)
            {
                var field = Find<TextBox>(key);
                AutomationProperties.SetName(field, caption);
                return field;
            }

            static bool ValidName(string value)
            {
                try { return !value.Any(Char.IsControl) && Names.GetByteCount(value) <= 31; }
                catch (EncoderFallbackException) { return false; }
            }

            string Time(int frames)
            {
                long ms = (long)Math.Round(frames * 1000.0 / source.Rate);
                return String.Format(Invariant, "{0:00}:{1:00}.{2:000}", ms / 60000, ms / 1000 % 60, ms % 1000);
            }

            string Seconds(int frames)
            { return ((double)frames / source.Rate).ToString("0.000###", Invariant); }

            bool Frames(string text, out int frames)
            {
                frames = 0;
                decimal seconds;
                if (!Decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, Invariant, out seconds) ||
                    seconds < 0 || seconds > source.Frames / (decimal)source.Rate + 0.000001m) return false;
                frames = (int)Math.Round(seconds * source.Rate, MidpointRounding.AwayFromZero);
                return frames <= source.Frames;
            }

            void SetEditing(bool value)
            {
                if (value)
                {
                    int freeId = CustomToneClip.NextId(bank, defaults);
                    if (freeId == 0)
                    {
                        if (wholeFile) throw new InvalidDataException("音色库没有可用的 ID。");
                        problem.Text = "音色库没有可用的 ID。";
                        return;
                    }
                    selectionStart = waveform.StartFrame;
                    selectionLength = waveform.FrameCount;
                    id.Text = freeId.ToString(Invariant);
                    string suggested = savedId.HasValue ? sourceName + " " + id.Text : sourceName;
                    name.Text = ValidName(suggested) ? suggested : "Tone " + id.Text;
                    volume.Text = "127";
                }
                editing = value;
                Find<FrameworkElement>("toneSelection").Visibility = Find<FrameworkElement>("toneSelectButtons").Visibility =
                    value ? Visibility.Collapsed : Visibility.Visible;
                Find<FrameworkElement>("toneSettings").Visibility = Find<FrameworkElement>("toneEditButtons").Visibility =
                    value ? Visibility.Visible : Visibility.Collapsed;
                UpdateRange();
                if (editing) { id.Focus(); id.SelectAll(); }
                else waveform.Focus();
            }

            void CancelSettings()
            {
                if (wholeFile) { dialog.DialogResult = false; return; }
                waveform.SetRange(selectionStart, selectionLength);
                SetEditing(false);
            }

            void UpdateRange()
            {
                // Only the settings view needs editable seconds. The waveform already
                // provides a valid frame range, so do not parse it back on every drag.
                if (editing)
                {
                    changingFields = true;
                    start.Text = Seconds(waveform.StartFrame);
                    length.Text = Seconds(waveform.FrameCount);
                    changingFields = false;
                }
                Validate(false);
            }

            void ShowTime()
            {
                time.Text = Time(waveform.StartFrame);
                duration.Text = Time(waveform.FrameCount);
                end.Text = Time(waveform.StartFrame + waveform.FrameCount);
            }

            void Validate(bool readTimes = true)
            {
                Stop();
                save.IsEnabled = preview.IsEnabled = false;
                problem.Text = "";
                if (!editing) { preview.IsEnabled = true; return; }
                if (readTimes)
                {
                    int first, count;
                    if (!Frames(start.Text, out first) || !Frames(length.Text, out count) || count < 1 || first > source.Frames - count)
                    {
                        problem.Text = "请选择音频范围内一段非空的音色。";
                        return;
                    }
                    if (first != waveform.StartFrame || count != waveform.FrameCount)
                    {
                        waveform.SetRange(first, count);
                        ShowTime();
                    }
                }
                if (!Int32.TryParse(volume.Text, out level) || level < 0 || level > 127)
                {
                    problem.Text = "音色音量必须为 0–127。";
                    return;
                }
                preview.IsEnabled = true;
                uint number;
                // The bank is fixed while editing this clip. Recheck only changed IDs
                // here; Add still verifies the final ID before appending a record.
                if (!SoundBank.TryId(id.Text, out number) || number == 0 || number > CustomToneClip.MaximumId ||
                    (number != pendingId && !CustomToneClip.Available(bank, defaults, (int)number)))
                {
                    problem.Text = "音色 ID 必须为 1–65519，且不能与已有音色或系统鼓音重复。";
                    return;
                }
                if (!ValidName(name.Text.Trim()))
                {
                    problem.Text = "音色名称须能用 CP932 编码，最多 31 字节。";
                    return;
                }
                pendingId = (int)number;
                save.IsEnabled = true;
            }

            Pcm Selection()
            {
                if (waveform.StartFrame == 0 && waveform.FrameCount == source.Frames) return source;
                return CustomToneClip.Slice(source, waveform.StartFrame, waveform.FrameCount);
            }

            void Save(Action<SoundBank> commit)
            {
                Validate();
                if (!save.IsEnabled) return;
                try
                {
                    var next = CustomToneClip.Add(bank, defaults, editor.chart.Modern, editor.chart.Strings, pendingId, level, name.Text, Selection());
                    commit(next);
                    bank = next;
                    savedId = pendingId;
                    pendingId = 0;
                    if (keepSampling.IsChecked != true) { dialog.DialogResult = true; return; }
                    int nextStart = waveform.StartFrame + waveform.FrameCount;
                    if (nextStart < source.Frames) waveform.SetRange(nextStart, waveform.FrameCount);
                    SetEditing(false);
                    Find<TextBlock>("toneAdded").Text = "已添加音色 ID " + savedId.Value + "。";
                }
                catch (InvalidDataException error) { problem.Text = error.Message; }
            }

            void Play()
            {
                Stop();
                try
                {
                    editor.soundAudio.Load(CustomToneClip.Preview(Selection(), editing ? level : 127, editor.chart.Modern, bank));
                    editor.soundAudio.Start(0, false);
                    waveform.PlaybackFrame = waveform.StartFrame;
                    stop.IsEnabled = true;
                    timer.Start();
                }
                catch (Exception error)
                {
                    if (!(error is InvalidDataException || error is InvalidOperationException)) throw;
                    Stop();
                    problem.Text = error.Message;
                }
            }

            void Stop()
            {
                timer.Stop();
                if (stop.IsEnabled || editor.soundAudio.Audio != null) editor.StopSound();
                stop.IsEnabled = false;
                waveform.PlaybackFrame = -1;
                ShowTime();
            }
        }
    }
}
