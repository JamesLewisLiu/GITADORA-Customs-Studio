using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using Microsoft.Win32;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        void EditProjectXml(string file)
        {
            var dialog = CustomDialog("编辑 " + file, 680);
            var panel = (StackPanel)dialog.Content;
            bool hook = project.HookPackage != null;
            string explanation = file == CustomProjectXml.MdbFile ? (hook ?
                "可修正曲名、作者、等级、BPM、视频和其他曲库字段。曲号与谱面可用状态由曲包维护。" :
                "曲名、作者和等级与项目设置联动。曲号、BPM、乐器标志和视频字段由项目生成。") :
                file == CustomProjectXml.NotesFile ? "可以保存手工统计。Hook 导出要求总数和分轨计数与谱面一致。" :
                "address 为段首毫秒值，type 为类型编号。保存后会更新可拖动的 Phrase 进度条。";
            panel.Children.Add(new TextBlock { Text = explanation, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            var editor = new TextBox { FontFamily = CustomLocalization.UiFont, Text = CustomProjectXml.Get(project, file).ToString(),
                Height = 390, AcceptsReturn = true, AcceptsTab = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(editor, file + " 编辑器");
            panel.Children.Add(editor);
            var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 5) };
            panel.Children.Add(problem);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var load = SoundButton("载入 XML…");
            var reset = SoundButton(file == CustomProjectXml.NotesFile ? "按谱面重新统计" : "恢复项目当前值");
            var cancel = SoundButton("取消");
            var save = SoundButton(hook ? "保存 Hook 曲包" : "保存到项目");
            cancel.IsCancel = true;
            save.IsDefault = true;
            foreach (var button in new[] { load, reset, cancel, save }) buttons.Children.Add(button);
            panel.Children.Add(buttons);
            Action<Action> attempt = work =>
            {
                try { work(); problem.Text = ""; }
                catch (Exception e)
                {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is XmlException || e is InvalidDataException ||
                        e is ArgumentException || e is FormatException || e is OverflowException || e is InvalidOperationException)) throw;
                    problem.Text = e.Message;
                }
            };
            load.Click += (s, e) =>
            {
                var picker = new OpenFileDialog { Title = "载入 " + file, Filter = "XML|*.xml", FileName = file };
                if (CustomLocalization.ShowFileDialog(picker, dialog) == true)
                    attempt(() => editor.Text = CustomProjectXml.ReadFile(project, file, picker.FileName).ToString());
            };
            reset.Click += (s, e) => attempt(() => editor.Text = CustomProjectXml.Get(project, file, file == CustomProjectXml.NotesFile).ToString());
            cancel.Click += (s, e) => dialog.DialogResult = false;
            save.Click += (s, e) => attempt(() =>
            {
                CustomProjectXml.Apply(project, file, editor.Text);
                SaveProject();
                dialog.DialogResult = true;
            });
            if (CustomLocalization.ShowWindow(dialog) != true) return;
            if (file == CustomProjectXml.PhraseFile)
            {
                doc.PhrasePath = doc.PhraseError = null;
                RefreshPhrasePanel();
                RenderPlayhead();
            }
            if (!hook) Status("已保存 " + file + " 到项目。");
        }
    }
}
