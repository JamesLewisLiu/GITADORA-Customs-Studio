using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        bool? ChooseDtxImportMode()
        {
            var dialog = CustomDialog("从 DTX 导入", 460);
            var panel = (StackPanel)dialog.Content;
            bool canAppend = project != null && project.HookPackage == null;
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
                Text = canAppend ? "当前项目：" + project.Settings.Title + " · 曲号 " + project.Settings.TargetId +
                    Environment.NewLine + "为这首歌补充其他乐器或难度时，选择追加导入。" +
                    (project.Settings.EditMode ? Environment.NewLine + "EDIT 会沿用已有游戏资源，并保存这次实际新增的音色或伴奏。" : "") :
                    "请选择 DTX 的导入方式。" });
            var create = new RadioButton { Content = "新建项目导入", IsChecked = !canAppend, GroupName = "dtxMode", Margin = new Thickness(0, 3, 0, 7) };
            var append = new RadioButton { Content = "追加到当前项目", IsChecked = canAppend, IsEnabled = canAppend, GroupName = "dtxMode",
                Margin = new Thickness(0, 3, 0, 7) };
            panel.Children.Add(create);
            panel.Children.Add(append);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0) };
            var next = SoundButton("继续");
            var cancel = SoundButton("取消");
            next.IsDefault = true;
            cancel.IsCancel = true;
            next.Click += (s, e) => dialog.DialogResult = true;
            cancel.Click += (s, e) => dialog.DialogResult = false;
            buttons.Children.Add(next);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            return CustomLocalization.ShowWindow(dialog) == true ? (bool?)(canAppend && append.IsChecked == true) : null;
        }

        static string DtxImportSummary(DtxImport[] inputs)
        {
            return String.Join(" / ", inputs.SelectMany(input => input.Parts.Select(part => new { Part = part, Level = input.SuggestedDifficulty }))
                .Distinct().GroupBy(slot => slot.Part).OrderBy(group => group.Key)
                .Select(group => CustomLocalization.T(InstrumentNames[group.Key]) + " " + group.Count() + CustomLocalization.T(" 档")));
        }

        static string DtxSlotLabel(int part, int level)
        {
            return SequenceBlock.DifficultyNames[level] + " · " + CustomLocalization.T(InstrumentNames[part]);
        }

        bool? ConfirmDtxAppend(DtxImport[] inputs)
        {
            var present = project.Document.Sequence.Blocks.Where(block => block.Editable)
                .Select(block => DtxSlotLabel(block.Part, block.Level)).ToArray();
            var conflicts = inputs.SelectMany(input => input.Parts.Select(part => DtxSlotLabel(part, input.SuggestedDifficulty)))
                .Distinct().Where(present.Contains).ToArray();
            if (conflicts.Length == 0) return false;
            var dialog = CustomDialog("追加 DTX 难度冲突", 480);
            var panel = (StackPanel)dialog.Content;
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "导入来源：" + inputs[0].Title + " · " + DtxImportSummary(inputs) +
                Environment.NewLine + "当前项目已有以下难度：" + Environment.NewLine + String.Join("、", conflicts) +
                Environment.NewLine + Environment.NewLine + "跳过已有：保留这些难度的当前编辑，追加其他难度。" +
                Environment.NewLine + "替换已有：用这次 DTX 替换列出的难度，并追加其他难度。" });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            panel.Children.Add(buttons);
            bool replace = false;
            var skip = SoundButton("跳过已有");
            var overwrite = SoundButton("替换已有");
            var cancel = SoundButton("取消");
            skip.IsDefault = true;
            cancel.IsCancel = true;
            skip.Click += (s, e) => { replace = false; dialog.DialogResult = true; };
            overwrite.Click += (s, e) => { replace = true; dialog.DialogResult = true; };
            cancel.Click += (s, e) => dialog.DialogResult = false;
            foreach (var button in new[] { skip, overwrite, cancel }) buttons.Children.Add(button);
            return CustomLocalization.ShowWindow(dialog) == true ? (bool?)replace : null;
        }

        void AppendDtxProject(string input)
        {
            var current = project;
            if (current == null) throw new InvalidDataException("请先新建或打开项目后追加导入。");
            using (var archive = new DtxZip(input))
            {
                var songs = archive.Songs();
                int song = SelectDtxSong(songs);
                if (song < 0) return;
                bool? replace = ConfirmDtxAppend(songs[song]);
                if (!replace.HasValue) return;
                RunCustomWork("正在追加 DTX 谱面…", () =>
                {
                    using (var source = new DtxZip(input))
                    {
                        var appended = CustomProject.Append(current, source, song, replace.Value);
                        if (Object.ReferenceEquals(appended, current))
                            return Tuple.Create("已跳过已有难度，当前项目保持原编辑。", current.Root);
                        window.Dispatcher.Invoke(() => UseProject(appended));
                        return Tuple.Create("已追加导入 · " + appended.Settings.Title, appended.Root);
                    }
                });
            }
        }
    }
}
