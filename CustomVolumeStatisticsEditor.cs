using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        sealed class VolumeStatisticsLine
        {
            public CustomVolumeStatistics.Row Source { get; set; }
            public string Part { get; set; }
            public string Lane { get; set; }
            public string Number { get; set; }
            public string Name { get; set; }
            public int ToneCount { get; set; }
            public int Notes { get; set; }
            public int Volume { get; set; }
            public string BankVolume { get; set; }
            public string BankEffectiveLevel { get; set; }
            public string BankAmplitude { get; set; }
            public string ExportVolumes { get; set; }
            public int ExportLimitedNotes { get; set; }
            public int InvalidNotes { get; set; }
            public string ExportState { get { return CustomLocalization.T(InvalidNotes == 0 ? "可导出" : "不可导出"); } }
            public string Detail { get; set; }
        }

        void ShowVolumeStatistics()
        {
            if (doc == null || chart == null) return;
            var dialog = new Window { Owner = window, Title = "音色音量统计", Width = Math.Min(1160, SystemParameters.WorkArea.Width - 40),
                Height = Math.Min(650, SystemParameters.WorkArea.Height - 40), MinWidth = 820, MinHeight = 420,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var layout = new DockPanel { Margin = new Thickness(14) };
            dialog.Content = layout;
            var header = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);
            var controls = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            header.Children.Add(controls);
            controls.Children.Add(new TextBlock { Text = "统计范围", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            var scope = new ComboBox { Name = "volumeStatisticsScope", Width = 218, Margin = new Thickness(0, 0, 16, 0),
                ItemsSource = new[] { "当前难度（" + chart.Label + "）", "当前乐器全部难度", "当前文件全部乐器" }, SelectedIndex = 0 };
            AutomationProperties.SetName(scope, "音色音量统计范围");
            controls.Children.Add(scope);
            var automatic = new CheckBox { Name = "volumeStatisticsAuto", Content = "包括 AUTO 自动音色", IsChecked = true,
                VerticalAlignment = VerticalAlignment.Center };
            controls.Children.Add(automatic);
            var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            header.Children.Add(searchRow);
            searchRow.Children.Add(new TextBlock { Text = "筛选 ID、名称或轨道", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            var search = new TextBox { Name = "volumeStatisticsSearch", Padding = new Thickness(5),
                ToolTip = "音色 ID 支持十进制或 0x 十六进制；也可输入音色名、DM / GF / Bass 或轨道名。" };
            AutomationProperties.SetName(search, "筛选音色音量统计");
            searchRow.Children.Add(search);
            var summary = new TextBlock { Name = "volumeStatisticsSummary", Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
            header.Children.Add(summary);

            var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);
            var policy = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
            footer.Children.Add(policy);
            footer.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = "按不同的音符音量值逐行统计，出现次数为范围内使用该值的音符数。Hook 音量按“值 × 次数”列出。SQ3 原生音量范围为 0–127，异常原值仍显示；超出127的原生音符不能导出。VA3 是音色基础音量，原生基础档与基础幅度包含旧库兼容映射。可排序或 Ctrl+C 复制。" });
            var close = SoundButton("关闭");
            close.IsCancel = true;
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.Margin = new Thickness(0, 8, 0, 0);
            close.Click += (s, e) => dialog.Close();
            footer.Children.Add(close);

            var tabs = new TabControl { Name = "volumeStatisticsTabs" };
            var tracks = VolumeStatisticsGrid("volumeStatisticsTracks", false);
            var tones = VolumeStatisticsGrid("volumeStatisticsTones", true);
            tabs.Items.Add(new TabItem { Header = "轨道汇总", Content = tracks });
            tabs.Items.Add(new TabItem { Header = "音色明细", Content = tones });
            tabs.SelectedIndex = 0;
            layout.Children.Add(tabs);
            CustomVolumeStatistics.Row[] rows = new CustomVolumeStatistics.Row[0];
            SequenceBlock[] blocks = new SequenceBlock[0];
            Func<CustomVolumeStatistics.Row, string> partName = row => VolumeStatisticsPart(row.Part);
            Func<CustomVolumeStatistics.Row, string> laneName = row => row.Lane == CustomTrackVolume.Automatic ? "AUTO" :
                CustomTrackVolume.LaneLabel(blocks.First(block => block.Part == row.Part), row.Lane);
            Action filter = () =>
            {
                string query = search.Text.Trim();
                uint soundId;
                bool numeric = SoundBank.TryId(query, out soundId);
                var visible = rows.Where(row => (automatic.IsChecked == true || row.Lane != CustomTrackVolume.Automatic) &&
                    (query.Length == 0 || (numeric ? row.SoundId == soundId :
                        (partName(row) + " " + laneName(row) + " " + row.ToneName).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))).ToArray();
                tones.ItemsSource = visible.Select(row => new VolumeStatisticsLine {
                    Source = row, Part = partName(row), Lane = laneName(row), Number = row.SoundId + " / 0x" + row.SoundId.ToString("X4"),
                    Name = row.ToneName, ToneCount = 1, Notes = row.Notes, Volume = row.Volume,
                    BankVolume = row.BankVolume.HasValue ? row.BankVolume.Value.ToString(CultureInfo.InvariantCulture) : "—",
                    BankEffectiveLevel = row.BankEffectiveLevel.HasValue ? row.BankEffectiveLevel.Value.ToString(CultureInfo.InvariantCulture) : "—",
                    BankAmplitude = row.BankAmplitude.HasValue ? (100 * row.BankAmplitude.Value).ToString("0.##", CultureInfo.InvariantCulture) + "%" : "—",
                    ExportVolumes = VolumeStatisticsExports(row.ExportVolumes),
                    ExportLimitedNotes = row.ExportLimitedNotes, InvalidNotes = row.InvalidNotes,
                    Detail = "该音量值出现 " + row.Notes + " 次；旧DTX迁移覆盖 " + row.ExportAdjustedNotes + " 个音符；原生非法 " + row.InvalidNotes + " 个。" +
                        (String.IsNullOrEmpty(row.BankIssue) ? "" : Environment.NewLine + row.BankIssue)
                }).ToArray();
                var groups = visible.GroupBy(row => new { row.Part, row.Lane, row.Volume }).OrderBy(group => group.Key.Part)
                    .ThenBy(group => group.Key.Lane == CustomVolumeStatistics.AutoLane ? Int32.MaxValue : group.Key.Lane)
                    .ThenBy(group => group.Key.Volume).ToArray();
                tracks.ItemsSource = groups.Select(group => new VolumeStatisticsLine {
                    Part = partName(group.First()), Lane = laneName(group.First()), Volume = group.Key.Volume,
                    ToneCount = group.Select(row => row.SoundId).Distinct().Count(), Notes = group.Sum(row => row.Notes),
                    ExportVolumes = VolumeStatisticsExports(group.SelectMany(row => row.ExportVolumes)),
                    ExportLimitedNotes = group.Sum(row => row.ExportLimitedNotes),
                    InvalidNotes = group.Sum(row => row.InvalidNotes),
                    Detail = "旧DTX迁移覆盖 " + group.Sum(row => row.ExportAdjustedNotes) + " 个音符；同一 ID 在不同轨道分别统计。"
                }).ToArray();
                summary.Text = visible.Length == 0 ? "当前范围及筛选条件下没有音符。" :
                    blocks.Length + " 张难度 · " + visible.Select(row => new { row.Part, row.Lane }).Distinct().Count() + " 个轨道 · " +
                    visible.Select(row => new { row.Part, row.Lane, row.SoundId }).Distinct().Count() + " 组轨道音色 · " +
                    visible.Select(row => row.Volume).Distinct().Count() + " 种音量 · " + visible.Sum(row => row.Notes) +
                    " 个音符 · 零音量 " + visible.Sum(row => row.MutedNotes) + " · 旧DTX限幅 " + visible.Sum(row => row.ExportLimitedNotes) +
                    " · 超出127 " + visible.Sum(row => row.InvalidNotes) +
                    " · 音色库提示 " + visible.Where(row => !String.IsNullOrEmpty(row.BankIssue))
                        .Select(row => new { row.Part, row.Lane, row.SoundId }).Distinct().Count() + " 组";
                int converted = visible.Sum(row => row.ExportAdjustedNotes);
                policy.Text = converted == 0 ? "Hook 列使用当前原生音量；新版 DTX 已按官方曲线转换，导出不再按轨道固定增减。" :
                    converted + " 个旧版 DTX 音符将在导出时按平方根迁移一次（含 AUTO、吉他和贝斯）；大于127的旧线性值按原生上限127处理。";
                if (visible.Any(row => row.InvalidNotes != 0)) policy.Text += Environment.NewLine + "检测到超出127的原生音符；修正后才能导出。";
            };
            Action reload = () =>
            {
                blocks = (scope.SelectedIndex == 0 ? new[] { chart } : doc.Sequence.Blocks.Where(block => block.Editable &&
                    (scope.SelectedIndex == 2 || block.Part == chart.Part))).ToArray();
                rows = CustomVolumeStatistics.Build(doc, blocks, project);
                filter();
            };
            scope.SelectionChanged += (s, e) => reload();
            automatic.Checked += (s, e) => filter();
            automatic.Unchecked += (s, e) => filter();
            search.TextChanged += (s, e) => filter();
            reload();
            CustomLocalization.ShowWindow(dialog);
        }

        static string VolumeStatisticsPart(int part)
        {
            return part == 0 ? "DM" : part == 1 ? "GF" : part == 2 ? "Bass" : "GF Open";
        }

        static string VolumeStatisticsExports(System.Collections.Generic.IEnumerable<CustomVolumeStatistics.VolumeCount> values)
        {
            return String.Join("；", values.GroupBy(value => value.Volume).OrderBy(group => group.Key)
                .Select(group => group.Key.ToString(CultureInfo.InvariantCulture) + " × " + group.Sum(value => value.Count).ToString(CultureInfo.InvariantCulture)));
        }

        static DataGrid VolumeStatisticsGrid(string name, bool details)
        {
            var grid = new DataGrid { Name = name, IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
                CanUserDeleteRows = false, CanUserReorderColumns = true, CanUserResizeRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column, RowHeaderWidth = 0,
                SelectionMode = DataGridSelectionMode.Extended, ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, MinRowHeight = 26 };
            var style = new Style(typeof(DataGridRow));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, CustomLocalization.DisplayBinding("Detail")));
            grid.RowStyle = style;
            Action<string, string, double> column = (caption, path, width) => grid.Columns.Add(new DataGridTextColumn {
                Header = caption, Binding = new Binding(path),
                Width = new DataGridLength(width), MinWidth = 48
            });
            column("乐器", "Part", 55);
            column("轨道", "Lane", 118);
            if (details)
            {
                column("音色 ID", "Number", 126);
                column("音色名称", "Name", 165);
            }
            else column("音色数", "ToneCount", 65);
            column("音量值", "Volume", 76);
            column("出现次数", "Notes", 86);
            column("Hook 音量（值 × 次数）", "ExportVolumes", 190);
            column("超出127", "InvalidNotes", 80);
            if (details)
            {
                column("VA3 原值", "BankVolume", 76);
                column("原生基础档", "BankEffectiveLevel", 89);
                column("基础幅度", "BankAmplitude", 82);
            }
            column("旧DTX限幅数", "ExportLimitedNotes", 96);
            column("导出状态", "ExportState", 80);
            return grid;
        }
    }
}
