using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Xml;
using Microsoft.Win32;
using GitadoraAudio;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        sealed class SettingsLanguageChoice
        {
            public string Code { get; set; }
            public string Label { get; set; }
            public override string ToString() { return Label; }
        }

        void ShowSettings()
        {
            var current = userSettings ?? new CustomUserSettings();
            var dialog = CustomDialog(CustomLocalization.T("设置"), 570);
            var panel = (StackPanel)dialog.Content;
            var choices = new[] {
                new SettingsLanguageChoice { Code = "ja-JP", Label = "日本語" },
                new SettingsLanguageChoice { Code = "en-US", Label = "English" },
                new SettingsLanguageChoice { Code = "ko-KR", Label = "한국어" },
                new SettingsLanguageChoice { Code = "zh-CN", Label = "简体中文" },
                new SettingsLanguageChoice { Code = "zh-TW", Label = "繁體中文" }
            };
            var language = new ComboBox { Name = "settingsLanguage", DisplayMemberPath = "Label", ItemsSource = choices,
                SelectedItem = choices.FirstOrDefault(choice => choice.Code == current.Language) ?? choices.First(choice => choice.Code == CustomUserSettings.DefaultLanguage) };
            AddField(panel, CustomLocalization.T("界面语言"), language);
            panel.Children.Add(new TextBlock { Text = CustomLocalization.T("保存后立即切换界面语言。"),
                Margin = new Thickness(0, 5, 0, 8), TextWrapping = TextWrapping.Wrap });

            TextBox mdb = null;
            mdb = SettingsPathField(panel, "settingsMdb", "EDIT 默认 MDB", current.DefaultEditMdbPath,
                () =>
                {
                    var picker = new OpenFileDialog { Title = CustomLocalization.T("选择默认 EDIT 原曲 MDB"),
                        Filter = CustomLocalization.T("游戏 MDB|*.xml;*.bin;*.ifs|所有文件|*.*"), CheckFileExists = true,
                        InitialDirectory = CustomFolderPicker.InitialDirectory(mdb.Text), FileName = "mdb_gw_delta.xml" };
                    return CustomLocalization.ShowFileDialog(picker, dialog) == true ? picker.FileName : null;
                });
            panel.Children.Add(new TextBlock { Text = CustomLocalization.T("打开游戏自带 SQ / IFS 创建 EDIT 项目时，优先从该 MDB 读取原曲信息；留空时自动查找或手动选择。"),
                Margin = new Thickness(0, 5, 0, 8), TextWrapping = TextWrapping.Wrap });

            TextBox hook = null;
            hook = SettingsPathField(panel, "settingsHookRoot", "Hook 包默认导出根目录", current.HookExportRoot,
                () => CustomFolderPicker.Choose(dialog, CustomLocalization.T("选择 Hook 包默认导出根目录"), hook.Text));
            panel.Children.Add(new TextBlock { Text = CustomLocalization.T("曲包仍生成在所选根目录的 customs/<曲号>/ 下。留空时从当前工作目录开始选择。"),
                Margin = new Thickness(0, 5, 0, 8), TextWrapping = TextWrapping.Wrap });

            var problem = new TextBlock { Name = "settingsProblem", Text = CustomLocalization.T(current.LoadWarning ?? ""),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) };
            panel.Children.Add(problem);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0) };
            var save = SoundButton(CustomLocalization.T("保存设置"));
            var cancel = SoundButton(CustomLocalization.T("取消"));
            save.Name = "settingsSave";
            cancel.Name = "settingsCancel";
            save.IsDefault = true;
            cancel.IsCancel = true;
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            CustomUserSettings applied = null;
            save.Click += (s, e) =>
            {
                try
                {
                    string mdbPath = SettingsFullPath(mdb.Text);
                    string hookPath = SettingsFullPath(hook.Text);
                    if (mdbPath.Length != 0) ValidateSettingsMdb(mdbPath);
                    if (hookPath.Length != 0 && File.Exists(hookPath))
                        throw new IOException(CustomLocalization.T("Hook 导出根目录不能是文件。"));
                    var next = current.Clone();
                    next.Language = ((SettingsLanguageChoice)language.SelectedItem).Code;
                    next.DefaultEditMdbPath = mdbPath;
                    next.HookExportRoot = hookPath;
                    next.Save();
                    applied = next;
                    dialog.DialogResult = true;
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is ArgumentException ||
                        error is NotSupportedException || error is XmlException || error is InvalidOperationException ||
                        error is FormatException || error is OverflowException)) throw;
                    problem.Text = CustomLocalization.T(error.Message);
                }
            };
            cancel.Click += (s, e) => dialog.DialogResult = false;
            if (CustomLocalization.ShowWindow(dialog) != true || applied == null) return;
            userSettings = applied;
            ApplyUserLanguage();
            Status(CustomLocalization.T("设置已保存。"));
        }

        TextBox SettingsPathField(Panel panel, string name, string label, string initial, Func<string> browse)
        {
            panel.Children.Add(new TextBlock { Text = CustomLocalization.T(label), Margin = new Thickness(0, 7, 0, 4) });
            var row = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            var select = SoundButton(CustomLocalization.T("浏览…"));
            var clear = SoundButton(CustomLocalization.T("清除"));
            buttons.Children.Add(select);
            buttons.Children.Add(clear);
            var path = new TextBox { Name = name, Text = initial ?? "", MinWidth = 220 };
            row.Children.Add(path);
            panel.Children.Add(row);
            select.Click += (s, e) =>
            {
                try
                {
                    string chosen = browse();
                    if (chosen != null) path.Text = chosen;
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is NotSupportedException)) throw;
                    CustomLocalization.Message(Window.GetWindow(path), CustomLocalization.T(error.Message), CustomLocalization.T("设置"),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            clear.Click += (s, e) => { path.Clear(); path.Focus(); };
            return path;
        }

        static string SettingsFullPath(string value)
        {
            string path = (value ?? "").Trim().Trim('"').Trim();
            return path.Length == 0 ? "" : Path.GetFullPath(path);
        }

        static void ValidateSettingsMdb(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException(CustomLocalization.T("默认 MDB 文件不存在。"), path);
            if (Path.GetExtension(path).Equals(".ifs", StringComparison.OrdinalIgnoreCase))
            {
                var member = Ifs.Members(path).FirstOrDefault(asset =>
                    Path.GetFileName(asset.Name).Equals("mdb_gw_delta.xml", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(asset.Name).Equals("mdb.xml", StringComparison.OrdinalIgnoreCase));
                if (member == null) throw new InvalidDataException(CustomLocalization.T("IFS 中没有可读取的 MDB。"));
                using (var stream = new MemoryStream(member.Read())) ValidateSettingsMdbStream(path, stream);
            }
            else using (var stream = File.OpenRead(path)) ValidateSettingsMdbStream(path, stream);
        }

        static void ValidateSettingsMdbStream(string path, Stream stream)
        {
            var document = new GameXmlFile(Path.GetFileName(path), path, stream);
            if (document.Kind != CustomProjectXml.MdbFile)
                throw new InvalidDataException(CustomLocalization.T("请选择游戏 MDB，不能使用 Notes 或 Phrase XML。"));
        }
    }
}
