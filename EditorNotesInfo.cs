using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        void ExportNotesInfo()
        {
            if (project != null) { EditProjectXml(CustomProjectXml.NotesFile); return; }
            var open = (Document[])Box("documents").ItemsSource;
            var info = new NotesInfo(doc.Sequence.MusicId, open.Select(document => document.Sequence));
            string nearby = PhraseTable.FindNearbyXml(doc.ArchivePath ?? doc.Source, NotesInfo.FileName);
            string template = null;
            var dialog = new Window { Owner = window, Title = "音符统计 · " + info.MusicId.ToString("0000"),
                SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var panel = new StackPanel { Margin = new Thickness(18), Width = 410 };
            panel.Children.Add(new TextBlock { Text = "弦乐按 R G B Y P OPEN 统计，鼓按游戏轨道编号统计。",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            string[] rows = info.Difficulties.Select(difficulty => String.Format(CultureInfo.InvariantCulture, "{0,-8} {1,6}    {2}",
                difficulty.Chart.Label, difficulty.Total, String.Join(" ", difficulty.Lanes))).ToArray();
            panel.Children.Add(new TextBox { IsReadOnly = true, FontFamily = CustomLocalization.UiFont,
                Padding = new Thickness(8), Text = "难度      总音符    各轨数量" + Environment.NewLine + String.Join(Environment.NewLine, rows) });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            var single = SoundButton("导出单曲 XML…");
            var merge = SoundButton("合并到现有 XML…");
            var cancel = SoundButton("取消");
            cancel.IsCancel = true;
            buttons.Children.Add(single);
            buttons.Children.Add(merge);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            single.Click += (s, e) => dialog.DialogResult = true;
            merge.Click += (s, e) =>
            {
                var picker = new OpenFileDialog { Title = "选择原有的 notes_info.xml", Filter = "音符统计表|*.xml",
                    FileName = nearby ?? NotesInfo.FileName };
                if (CustomLocalization.ShowFileDialog(picker, dialog) != true) return;
                template = picker.FileName;
                dialog.DialogResult = true;
            };
            if (CustomLocalization.ShowWindow(dialog) != true) return;
            var save = new SaveFileDialog { Title = template == null ? "导出单曲音符统计" : "另存合并后的音符统计表",
                Filter = "音符统计表|*.xml", FileName = NotesInfo.FileName, InitialDirectory = lastExport ?? "",
                DefaultExt = ".xml", AddExtension = true, OverwritePrompt = true };
            if (CustomLocalization.ShowFileDialog(save, window) != true) return;
            info.Export(template, save.FileName);
            Status("已导出曲号 " + info.MusicId.ToString("0000") + " 的 " + info.Difficulties.Length + " 张难度统计。");
        }
    }
}
