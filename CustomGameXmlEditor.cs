using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using Microsoft.Win32;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        static bool IsGameXmlPath(string path)
        {
            string extension = Path.GetExtension(path);
            return extension.Equals(".xml", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(GameXmlProject.Extension, StringComparison.OrdinalIgnoreCase);
        }

        void OpenGameXmlPath(string path)
        {
            if (Path.GetExtension(path).Equals(GameXmlProject.Extension, StringComparison.OrdinalIgnoreCase))
            {
                ShowGameXml(GameXmlProject.OpenProject(path), path);
                return;
            }
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (CustomProjectXml.Files.All(file => File.Exists(Path.Combine(folder, file))) &&
                File.Exists(Path.Combine(folder, CustomProject.FileName))) OpenProject(folder);
            else if (CustomProjectXml.Files.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) &&
                CustomProjectXml.Files.All(file => File.Exists(Path.Combine(folder, file))))
            {
                if (ConfirmClose() && !TryOpenHookPackage(path)) ShowGameXml(GameXmlProject.OpenFiles(new[] { path }), null);
            }
            else ShowGameXml(GameXmlProject.OpenFiles(new[] { path }), null);
        }

        void ShowGameXml(GameXmlProject files, string projectPath)
        {
            var dialog = CustomDialog("GITADORA 游戏 XML 工作台", 545);
            var panel = (StackPanel)dialog.Content;
            bool dirty = false;
            var selector = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, MaxDropDownHeight = 320,
                ItemsSource = files.Files.SelectMany(f => f.Ids).Distinct().OrderBy(id => id).ToArray(), SelectedItem = files.Selection };
            AddField(panel, "曲号（可直接输入）", selector);
            var documentRows = new StackPanel { Margin = new Thickness(0, 8, 0, 6) };
            panel.Children.Add(documentRows);
            Func<int> selected = () =>
            {
                int id;
                if (!Int32.TryParse(selector.Text, out id) || !files.Files.Any(f => f.Ids.Contains(id)))
                    throw new InvalidDataException("请输入已载入 XML 的曲号。");
                files.Selection = id;
                return id;
            };
            foreach (var file in files.Files)
            {
                var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
                var edit = SoundButton("编辑…");
                var export = SoundButton("另存 XML…");
                DockPanel.SetDock(export, Dock.Right);
                DockPanel.SetDock(edit, Dock.Right);
                row.Children.Add(export);
                row.Children.Add(edit);
                row.Children.Add(new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
                    Text = file.Name + Environment.NewLine + (file.IsTable ? "原版整表格式" : "自制单曲格式") + (file.Binary ? " · 二进制 XML" : " · 文本 XML") });
                documentRows.Children.Add(row);
                edit.Click += (s, e) => GameXmlAttempt(dialog, () => { if (EditGameXmlRow(dialog, file, selected())) dirty = true; });
                export.Click += (s, e) => GameXmlAttempt(dialog, () =>
                {
                    var picker = new SaveFileDialog { Filter = "XML|*.xml", FileName = file.Name, OverwritePrompt = true,
                        InitialDirectory = file.Source == null ? "" : Path.GetDirectoryName(file.Source) };
                    if (CustomLocalization.ShowFileDialog(picker, dialog) == true) WriteFileAtomically(picker.FileName, file.Bytes());
                });
            }
            var save = SoundButton("保存 XML 项目…");
            var exportAll = SoundButton("导出全部 XML…");
            var footer = new StackPanel { Orientation = Orientation.Horizontal };
            footer.Children.Add(save);
            footer.Children.Add(exportAll);
            panel.Children.Add(footer);
            Action saveProject = () =>
            {
                selected();
                if (projectPath == null)
                {
                    var picker = new SaveFileDialog { Filter = "游戏 XML 项目|*.gdx-xml", FileName = "曲号-" + files.Selection,
                        AddExtension = true, DefaultExt = GameXmlProject.Extension, OverwritePrompt = true };
                    if (CustomLocalization.ShowFileDialog(picker, dialog) != true) return;
                    files.Save(picker.FileName);
                    projectPath = picker.FileName;
                }
                else files.Save(projectPath);
                dirty = false;
                dialog.Title = "GITADORA 游戏 XML 工作台 — " + Path.GetFileName(projectPath);
            };
            save.Click += (s, e) => GameXmlAttempt(dialog, saveProject);
            exportAll.Click += (s, e) => GameXmlAttempt(dialog, () =>
            {
                var folder = ChooseFolder("选择导出目录，目录内需没有同名 XML", dialog);
                if (folder == null) return;
                var output = files.Files.Select(f => Tuple.Create(Path.Combine(folder, f.Name), f)).ToArray();
                if (output.Any(f => File.Exists(f.Item1) || Directory.Exists(f.Item1))) throw new IOException("导出目录已有同名 XML，可用另存逐个确认替换。");
                foreach (var target in output) WriteFileAtomically(target.Item1, target.Item2.Bytes());
            });
            dialog.Closing += (s, e) =>
            {
                if (!dirty) return;
                var choice = CustomLocalization.Message(dialog, "是否把改动保存到 XML 项目？", "保存 XML 项目", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Yes) GameXmlAttempt(dialog, saveProject);
                e.Cancel = choice == MessageBoxResult.Cancel || (choice == MessageBoxResult.Yes && dirty);
            };
            CustomLocalization.ShowWindow(dialog);
        }

        bool EditGameXmlRow(Window owner, GameXmlFile file, int id)
        {
            var current = file.Row(id);
            if (current == null) throw new InvalidDataException(file.Name + " 中没有曲号 " + id + "。");
            var dialog = CustomDialog(file.Name + " · " + id, 720);
            dialog.Owner = owner;
            var panel = (StackPanel)dialog.Content;
            var text = new TextBox { FontFamily = CustomLocalization.UiFont, Height = 450, Text = current.ToString(),
                AcceptsReturn = true, AcceptsTab = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            panel.Children.Add(text);
            var apply = SoundButton("应用修改");
            panel.Children.Add(apply);
            bool changed = false;
            apply.Click += (s, e) => GameXmlAttempt(dialog, () => { changed = file.Apply(id, text.Text); dialog.DialogResult = true; });
            CustomLocalization.ShowWindow(dialog);
            return changed;
        }

        static void GameXmlAttempt(Window owner, Action work)
        {
            try { work(); }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is ArgumentException ||
                    e is XmlException || e is FormatException || e is OverflowException || e is InvalidOperationException)) throw;
                CustomLocalization.Message(owner, e.Message, "游戏 XML 工作台", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
