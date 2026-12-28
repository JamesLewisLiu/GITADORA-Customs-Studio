using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Xml;
using System.Xml.Linq;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        string editGameMdbPath;

        void OpenEditProject(Document[] documents, string source)
        {
            if (documents.Length == 0) throw new InvalidDataException("文件中没有可编辑谱面。");
            uint id = documents[0].Sequence.MusicId;
            if (documents.Any(document => document.Sequence.MusicId != id))
                throw new InvalidDataException("请打开同一曲目的 SQ 或 SEQ IFS。");
            string mdbPath;
            var song = FindEditGameSong(userSettings == null ? null : userSettings.DefaultEditMdbPath,
                source, id, editGameMdbPath, out mdbPath);
            if (song == null) song = ChooseEditGameMdb(id, out mdbPath);
            if (song == null) return;
            string title = (string)song.Element("title_name");
            string destination = AvailableProjectDirectory(Environment.CurrentDirectory,
                (String.IsNullOrWhiteSpace(title) ? id.ToString("0000") : title) + "-EDIT");
            var opened = CustomEditProject.Create(destination, documents, source, mdbPath, song);
            editGameMdbPath = mdbPath;
            UseProject(opened);
            Status("已创建 EDIT 项目 · " + opened.Settings.Title + " · " + opened.Root);
        }

        internal static XElement FindEditGameSong(string configured, string source, uint id, string cached, out string mdbPath)
        {
            var song = TryEditGameSong(configured, id, out mdbPath);
            if (song != null) return song;
            try { song = CustomGameMetadata.FindSong(source, id, out mdbPath); }
            catch (Exception error)
            {
                if (!OptionalMdbError(error)) throw;
                mdbPath = null;
            }
            return song ?? TryEditGameSong(cached, id, out mdbPath);
        }

        static XElement TryEditGameSong(string path, uint id, out string selected)
        {
            selected = null;
            if (String.IsNullOrWhiteSpace(path)) return null;
            try
            {
                string resolved = Path.GetFullPath(path.Trim().Trim('"'));
                if (!File.Exists(resolved)) return null;
                var song = CustomGameMetadata.ReadSong(resolved, id);
                if (song != null) selected = resolved;
                return song;
            }
            catch (Exception error) { if (!OptionalMdbError(error)) throw; return null; }
        }

        static bool OptionalMdbError(Exception error)
        {
            return error is InvalidDataException || error is IOException || error is UnauthorizedAccessException || error is ArgumentException ||
                error is NotSupportedException || error is XmlException || error is InvalidOperationException ||
                error is FormatException || error is OverflowException;
        }

        XElement ChooseEditGameMdb(uint id, out string selectedPath)
        {
            var dialog = CustomDialog("选择 EDIT 原曲 MDB", 540);
            var panel = (StackPanel)dialog.Content;
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = "请选择游戏原曲的 MDB，读取曲号 " + id.ToString("0000") + " 的曲名、等级、初出版本和资源引用。" });
            var path = FileField(panel, "原始 MDB 地址（可输入或粘贴）", "游戏 MDB|*.xml;*.ifs|所有文件|*.*",
                userSettings != null && !String.IsNullOrWhiteSpace(userSettings.DefaultEditMdbPath) ? userSettings.DefaultEditMdbPath : editGameMdbPath ?? "");
            var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            panel.Children.Add(problem);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            var open = SoundButton("读取并创建项目");
            var cancel = SoundButton("取消");
            open.IsDefault = true;
            cancel.IsCancel = true;
            buttons.Children.Add(open);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            XElement row = null;
            string resolved = null;
            open.Click += (s, e) =>
            {
                try
                {
                    resolved = Path.GetFullPath(path.Text.Trim().Trim('"'));
                    row = CustomGameMetadata.ReadSong(resolved, id);
                    if (row == null) throw new InvalidDataException("MDB 中找不到曲号 " + id.ToString("0000") + "。");
                    dialog.DialogResult = true;
                }
                catch (Exception error)
                {
                    if (!OptionalMdbError(error)) throw;
                    problem.Text = error.Message;
                }
            };
            cancel.Click += (s, e) => dialog.DialogResult = false;
            dialog.Loaded += (s, e) => { path.Focus(); path.SelectAll(); };
            bool accepted = CustomLocalization.ShowWindow(dialog) == true;
            selectedPath = accepted ? resolved : null;
            return accepted ? row : null;
        }
    }
}
