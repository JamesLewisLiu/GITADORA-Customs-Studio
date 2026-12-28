using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using Classic = GfdmAudio;
using Modern = GitadoraAudio;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        sealed class Tone
        {
            public SoundBank Bank;
            public Classic.Sample Sample;
            public uint Id;
            public bool ReadOnly;
            public string Number { get { return Id + " / 0x" + Id.ToString("X4"); } }
            public string Name { get { return Sample.Name; } }
            public string Format { get { return Sample.Rate + " Hz · " + (Sample.Channels == 1 ? "单声道" : "双声道"); } }
            public string Duration { get { return (2.0 * Sample.Size / (Sample.Channels * Sample.Rate)).ToString("0.000") + " 秒"; } }
            public string Source { get { return ReadOnly ? "系统鼓音" : Id == Sample.Id ? "曲目" : "别名 → " + Sample.Id; } }
        }

        readonly Classic.WaveOutput soundAudio = new Classic.WaveOutput();
        SoundBank embeddedDrums;
        bool showingNoteSound, soundIdEntered;
        int BankIndex { get { return chart.Strings ? 1 : 0; } }

        void ShowNoteSound(Event note)
        {
            var field = Field("sound");
            uint id;
            if (soundIdEntered && note != null && SoundBank.TryId(field.Text, out id) && id == chart.Sound(note)) return;
            showingNoteSound = true;
            soundIdEntered = false;
            field.Text = note == null ? "" : chart.Sound(note).ToString(CultureInfo.InvariantCulture);
            showingNoteSound = false;
        }

        uint SoundId()
        {
            uint id;
            if (!SoundBank.TryId(Field("sound").Text, out id) || (!chart.Modern && id > UInt16.MaxValue))
                throw new InvalidDataException("请输入有效的音色 ID（十进制或 0x 开头的十六进制）。");
            return id;
        }

        SoundBank CurrentSoundBank()
        {
            int index = BankIndex;
            var bank = doc.SoundBanks[index];
            if (bank != null) return bank;
            var read = doc.Bank == null ? null : doc.Bank(chart);
            if (read == null) return null;
            string path = doc.LooseBankPath == null ? null : doc.LooseBankPath(chart);
            string name = "spu" + doc.Sequence.MusicId.ToString("0000") + (chart.Strings ? "g.va3" : "d.va3");
            return doc.SoundBanks[index] = new SoundBank(read(), chart.Modern, name, path);
        }

        SoundBank DefaultDrumBank()
        {
            if (chart.Strings || doc.DrumDefaults == null) return null;
            return doc.DefaultDrums ?? (doc.DefaultDrums = new SoundBank(doc.DrumDefaults(), chart.Modern, "dmxg_dflt.va3"));
        }

        static Tone FindTone(SoundBank bank, uint id, bool readOnly = false)
        {
            var sample = bank == null ? null : bank.Find(id);
            return sample == null ? null : new Tone { Bank = bank, Sample = sample, Id = id, ReadOnly = readOnly };
        }

        void PreviewSoundId()
        {
            StopSound();
            uint id = SoundId();
            var tone = FindTone(CurrentSoundBank(), id) ?? FindTone(DefaultDrumBank(), id, true);
            if (tone == null && !chart.Strings && selection != null && !chart.Auto(selection))
            {
                int laneId = DrumSounds.Id(chart.Lane(selection));
                if (laneId >= 0 && DrumSounds.Bank != null)
                {
                    if (embeddedDrums == null) embeddedDrums = new SoundBank(DrumSounds.Bank, true, "dmxg_dflt.va3");
                    var fallback = FindTone(embeddedDrums, (uint)laneId, true);
                    if (fallback != null)
                    {
                        PlaySound(fallback);
                        Status("正在试听该轨道的原版默认鼓音 · " + fallback.Name);
                        return;
                    }
                }
            }
            if (tone == null)
                throw new InvalidDataException("音色库中未找到 ID " + id + "。可在「音色库」打开对应 VA3。");
            PlaySound(tone);
            Status("正在试听音色 " + tone.Id + (String.IsNullOrEmpty(tone.Name) ? "" : " · " + tone.Name));
        }

        void PlaySound(Tone tone)
        {
            var decoded = tone.Bank.Decoder.Decode(tone.Sample);
            soundAudio.Load(decoded);
            soundAudio.Start(0, false);
        }

        void StopSound() { soundAudio.Load(null); }

        static IEnumerable<Tone> SoundRows(SoundBank bank, bool readOnly)
        {
            if (bank == null) return Enumerable.Empty<Tone>();
            return bank.Decoder.Samples.Where(s => s.Valid).Select(s => (uint)s.Id)
                .Concat(new uint[] { 0xfff0, 0xfff1, 0xfff2 }).Distinct()
                .Select(id => FindTone(bank, id, readOnly)).Where(tone => tone != null);
        }

        void OpenSoundBank()
        {
            var dialog = new Window { Owner = window, Title = "VA3 音色库", Width = 920, Height = 560,
                MinWidth = 700, MinHeight = 410, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var layout = new DockPanel { Margin = new Thickness(14) };
            if (project != null && project.Settings.EditMode && (project.HookPackage == null || project.HookPackage.OriginalGameResources))
            {
                var usage = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
                    Text = "EDIT 新增音色后，保存时会写入对应乐器的音色库。" };
                DockPanel.SetDock(usage, Dock.Top);
                layout.Children.Add(usage);
            }
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);
            var open = SoundButton("打开 VA3…");
            var export = SoundButton("另存 VA3…");
            var create = SoundButton("从音频制作音色…");
            create.Name = "createTone";
            DockPanel.SetDock(create, Dock.Right);
            DockPanel.SetDock(open, Dock.Right);
            DockPanel.SetDock(export, Dock.Right);
            header.Children.Add(create);
            header.Children.Add(open);
            header.Children.Add(export);
            var library = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            header.Children.Add(library);

            var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(searchRow, Dock.Top);
            layout.Children.Add(searchRow);
            searchRow.Children.Add(new TextBlock { Text = "搜索 ID 或名称", VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0) });
            var search = new TextBox { Padding = new Thickness(5) };
            AutomationProperties.SetName(search, "搜索音色 ID 或名称");
            searchRow.Children.Add(search);

            var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);
            var actions = new WrapPanel();
            footer.Children.Add(actions);
            Button preview = SoundButton("试听"), stop = SoundButton("停止"), use = SoundButton("填入音符 ID"),
                replace = SoundButton("用 WAV 替换…"), wave = SoundButton("导出 WAV…");
            foreach (var button in new[] { preview, stop, use, replace, wave }) actions.Children.Add(button);
            var mix = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            footer.Children.Add(mix);
            var volume = SoundNumber(mix, "库内音量");
            var pan = SoundNumber(mix, "声像");
            var apply = SoundButton("应用音量与声像");
            mix.Children.Add(apply);
            var status = new TextBlock { Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap };
            footer.Children.Add(status);

            var view = new GridView();
            foreach (var column in new[] {
                new GridViewColumn { Header = "ID（十进制 / 十六进制）", Width = 166, DisplayMemberBinding = new Binding("Number") },
                new GridViewColumn { Header = "名称", Width = 227, DisplayMemberBinding = new Binding("Name") },
                new GridViewColumn { Header = "格式", Width = 146, DisplayMemberBinding = new Binding("Format") },
                new GridViewColumn { Header = "时长", Width = 92, DisplayMemberBinding = new Binding("Duration") },
                new GridViewColumn { Header = "来源", Width = 113, DisplayMemberBinding = new Binding("Source") }
            }) view.Columns.Add(column);
            var list = new ListView { View = view };
            layout.Children.Add(list);
            dialog.Content = layout;

            SoundBank bank = null, defaults = null;
            Tone[] rows = new Tone[0];
            Action<Action> run = action =>
            {
                try { action(); }
                catch (Exception error)
                {
                    if (!(error is IOException || error is InvalidDataException || error is InvalidOperationException ||
                        error is OverflowException || error is ArgumentException || error is UnauthorizedAccessException)) throw;
                    status.Text = error.Message;
                }
            };
            Action<uint?> filter = id =>
            {
                string query = search.Text.Trim();
                uint number;
                bool exactId = SoundBank.TryId(query, out number);
                var visible = rows.Where(tone => query.Length == 0 || (exactId && tone.Id == number) ||
                    tone.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                list.ItemsSource = visible;
                var selected = id.HasValue ? visible.FirstOrDefault(tone => tone.Id == id.Value) : null;
                list.SelectedItem = selected ?? visible.FirstOrDefault();
                if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
            };
            Action<uint?> reload = id =>
            {
                rows = SoundRows(bank, false).Concat(SoundRows(defaults, true).Where(t => bank == null || bank.Find(t.Id) == null))
                    .OrderBy(t => t.Id).ToArray();
                int localCount = rows.Count(t => !t.ReadOnly);
                library.Text = bank == null ? "未载入曲目 VA3" : bank.Name + " · " + localCount + " 个可用 ID" + (bank.Dirty ? "  *" : "");
                export.IsEnabled = bank != null;
                filter(id);
            };
            list.SelectionChanged += (s, e) =>
            {
                var tone = list.SelectedItem as Tone;
                preview.IsEnabled = wave.IsEnabled = tone != null;
                use.IsEnabled = tone != null;
                apply.IsEnabled = replace.IsEnabled = volume.IsEnabled = pan.IsEnabled = tone != null && !tone.ReadOnly;
                volume.Text = tone == null ? "" : tone.Bank.RawVolume(tone.Sample).ToString();
                pan.Text = tone == null ? "" : tone.Bank.RawPan(tone.Sample).ToString();
            };
            search.TextChanged += (s, e) => filter(null);
            Action playSelected = () =>
            {
                var tone = list.SelectedItem as Tone;
                if (tone == null) return;
                PlaySound(tone);
                status.Text = "正在试听 ID " + tone.Id;
            };
            list.MouseDoubleClick += (s, e) => run(playSelected);
            preview.Click += (s, e) => run(playSelected);
            stop.Click += (s, e) => run(StopSound);
            use.Click += (s, e) =>
            {
                var tone = (Tone)list.SelectedItem;
                Field("sound").Text = tone.Id.ToString(CultureInfo.InvariantCulture);
                soundIdEntered = true;
                Status(selection == null ? "新放置的音符将使用音色 ID " + tone.Id + "。" :
                    "已填入音色 ID " + tone.Id + "，点击「应用」写入当前音符。");
                dialog.Close();
            };
            apply.Click += (s, e) => run(() =>
            {
                var tone = (Tone)list.SelectedItem;
                int gain, balance;
                if (!Int32.TryParse(volume.Text, out gain) || !Int32.TryParse(pan.Text, out balance))
                    throw new InvalidDataException("请输入数值。声像 0 为左，64 为中，127 为右。");
                if (tone.Bank.SetMix(tone.Sample, gain, balance))
                {
                    SoundBankChanged();
                    reload(tone.Id);
                    status.Text = "已修改音量与声像。";
                }
            });
            replace.Click += (s, e) => run(() =>
            {
                var tone = (Tone)list.SelectedItem;
                var file = new OpenFileDialog { Filter = "16 位 PCM WAV|*.wav" };
                if (CustomLocalization.ShowFileDialog(file, dialog) != true) return;
                tone.Bank.Replace(tone.Sample, ReadPcmWave(file.FileName));
                SoundBankChanged();
                reload(tone.Id);
                status.Text = "已替换音色 ID " + tone.Id + "。使用「另存 VA3」导出修改。";
            });
            wave.Click += (s, e) => run(() =>
            {
                var tone = (Tone)list.SelectedItem;
                var save = new SaveFileDialog { Filter = "PCM WAV|*.wav", DefaultExt = ".wav",
                    FileName = Classic.Pcm.WaveFileName(tone.Id + "_" + tone.Name, null, 0) };
                if (CustomLocalization.ShowFileDialog(save, dialog) == true)
                {
                    tone.Bank.Decoder.Decode(tone.Sample).WriteWave(save.FileName);
                    status.Text = "已导出 " + Path.GetFileName(save.FileName);
                }
            });
            export.Click += (s, e) => run(() =>
            {
                string filename = doc.ImportedDtx && bank.Source == null
                    ? "spu" + doc.Sequence.MusicId.ToString("0000") + (chart.Strings ? "g.va3" : "d.va3")
                    : Path.GetFileNameWithoutExtension(bank.Name) + "-edited.va3";
                var save = new SaveFileDialog { Filter = "VA3 音色库|*.va3", DefaultExt = ".va3", FileName = filename };
                if (CustomLocalization.ShowFileDialog(save, dialog) == true)
                {
                    bank.Export(save.FileName);
                    var selected = list.SelectedItem as Tone;
                    reload(selected == null ? (uint?)null : selected.Id);
                    status.Text = "已导出 " + Path.GetFileName(save.FileName);
                }
            });
            open.Click += (s, e) => run(() =>
            {
                var file = new OpenFileDialog { Filter = "VA3 音色库|*.va3" };
                if (CustomLocalization.ShowFileDialog(file, dialog) != true) return;
                var next = new SoundBank(Modern.Asset.Loose(file.FileName).Read(), chart.Modern, Path.GetFileName(file.FileName), file.FileName);
                if (!next.Decoder.Samples.Any(sample => sample.Valid)) throw new InvalidDataException("音色库没有可用音色。");
                if (bank != null && bank.Dirty && CustomLocalization.Message(dialog, "当前 VA3 有未导出的修改。放弃修改并打开另一个 VA3？",
                    "未导出的音色库", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                bank = doc.SoundBanks[BankIndex] = next;
                SoundBankChanged();
                var selected = list.SelectedItem as Tone;
                reload(selected == null ? (uint?)null : selected.Id);
                status.Text = "已载入 " + bank.Name;
            });
            create.Click += async (s, e) =>
            {
                var picker = new OpenFileDialog { Title = CustomLocalization.T("从音频制作音色"),
                    Filter = "音频|*.wav;*.ogg;*.mp3;*.bin;*.xa", CheckFileExists = true };
                if (CustomLocalization.ShowFileDialog(picker, dialog) != true) return;
                string file = picker.FileName;
                bool? wholeFile = ChooseToneClipMode(dialog, file);
                if (!wholeFile.HasValue) return;
                layout.IsEnabled = false;
                status.Text = "正在读取音频…";
                try
                {
                    StopSound();
                    Pause();
                    if (new FileInfo(file).Length > 128L * 1024 * 1024)
                        throw new InvalidDataException("音频文件超过 128 MiB。");
                    var audio = await Task.Run(() => CustomAudio.Read(file));
                    if (!dialog.IsVisible) return;
                    status.Text = "";
                    int? created = EditToneClip(dialog, file, defaults, audio, wholeFile.Value);
                    if (!created.HasValue) return;
                    bank = doc.SoundBanks[BankIndex];
                    search.Clear();
                    reload((uint)created.Value);
                    status.Text = project == null ? "已添加音色 " + created.Value + "，可另存 VA3。" :
                        "已添加音色 " + created.Value + "，按 Ctrl+S 保存到项目或曲包。";
                }
                catch (Exception error)
                {
                    if (dialog.IsVisible) status.Text = "制作音色失败：" + CustomLocalization.T(error.Message);
                }
                finally { layout.IsEnabled = true; }
            };
            dialog.PreviewKeyDown += (s, e) =>
            {
                if (project == null || !layout.IsEnabled || e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control) return;
                e.Handled = true;
                run(() =>
                {
                    SaveProject();
                    status.Text = Element<TextBlock>("status").Text;
                });
            };
            dialog.Closed += (s, e) => StopSound();
            uint current;
            uint? initial = SoundBank.TryId(Field("sound").Text, out current) ? (uint?)current : null;
            run(() => bank = CurrentSoundBank());
            run(() => defaults = DefaultDrumBank());
            reload(initial);
            if (list.SelectedItem == null) preview.IsEnabled = use.IsEnabled = replace.IsEnabled = wave.IsEnabled = apply.IsEnabled =
                volume.IsEnabled = pan.IsEnabled = false;
            CustomLocalization.ShowWindow(dialog);
        }

        void SoundBankChanged()
        {
            StopSound();
            InvalidatePreview();
        }

        static Button SoundButton(string label)
        {
            return new Button { Content = label, Margin = new Thickness(0, 0, 6, 3), Padding = new Thickness(7, 3, 7, 3) };
        }

        static TextBox SoundNumber(Panel parent, string label)
        {
            parent.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            var box = new TextBox { Width = 45, Padding = new Thickness(3), Margin = new Thickness(0, 0, 8, 3) };
            AutomationProperties.SetName(box, label);
            parent.Children.Add(box);
            return box;
        }
    }
}
