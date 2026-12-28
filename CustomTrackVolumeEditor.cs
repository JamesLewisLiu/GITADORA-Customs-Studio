using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace GfdmChartEditor
{
    static class CustomTrackVolume
    {
        internal const int AllPlayable = -1, Automatic = -2;

        internal static bool Matches(SequenceBlock block, Event note, int lane)
        {
            return block.IsNote(note) && (lane == Automatic ? block.Auto(note) : !block.Auto(note) &&
                (lane == AllPlayable || block.Lane(note) == lane));
        }

        internal static byte Value(byte original, bool percentage, int value, int maximum = 127)
        {
            if (value < 0 || value > (percentage ? 400 : maximum)) throw new ArgumentOutOfRangeException("value");
            return (byte)Math.Min(maximum, percentage ? Math.Round(original * value / 100.0, MidpointRounding.AwayFromZero) : value);
        }

        internal static Event[] Change(SequenceBlock block, int lane, bool percentage, int value)
        { return Transform(block, lane, original => Value(original, percentage, value, block.Modern ? 127 : 255)); }

        internal static byte Offset(byte original, int delta, int maximum = 127)
        {
            if (maximum < 0 || maximum > Byte.MaxValue) throw new ArgumentOutOfRangeException("maximum");
            if (delta == 0) return original;
            return (byte)Math.Max(0L, Math.Min((long)maximum, (long)original + delta));
        }

        internal static Event[] ChangeOffset(SequenceBlock block, int lane, int delta)
        { return Transform(block, lane, original => Offset(original, delta, block.Modern ? 127 : 255)); }

        static Event[] Transform(SequenceBlock block, int lane, Func<byte, byte> transform)
        {
            return block.Events.Select(note =>
            {
                if (!Matches(block, note, lane)) return note;
                byte volume = transform(block.Volume(note));
                if (block.Volume(note) == volume) return note;
                var bytes = (byte[])note.Bytes.Clone();
                bytes[block.Modern ? 45 : 12] = volume;
                return new Event(bytes);
            }).ToArray();
        }

        internal static string LaneLabel(SequenceBlock chart, int lane)
        {
            if (chart.Strings) return Timeline.LaneName(chart, lane);
            switch (lane)
            {
                case 0: return "HH（HiHat）";
                case 2: return "BD（右 Pedal）";
                case 5: return "RC（右 Cymbal）";
                case 6: return "LC（左 Cymbal）";
                case 8: return "LP（左 Pedal）";
                default: return Timeline.LaneName(chart, lane);
            }
        }
    }

    sealed partial class Editor
    {
        void EditTrackVolumes()
        {
            if (chart == null) return;
            var dialog = CustomDialog("整轨道音量", 465);
            var panel = (StackPanel)dialog.Content;
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                "批量调整轨道上的音符触发音量。共享音色在其他轨道仍使用各自的音符音量。" +
                (chart.Strings ? Environment.NewLine + "弦乐按按键组合精确匹配，OPEN 单独处理。" : "") });
            var lanes = new[] { new LaneChoice { Number = CustomTrackVolume.AllPlayable, Label = "全部演奏轨道" } }
                .Concat(LaneOptions().Select(lane => new LaneChoice { Number = lane, Label = CustomTrackVolume.LaneLabel(chart, lane) }))
                .Concat(new[] { new LaneChoice { Number = CustomTrackVolume.Automatic, Label = "AUTO（自动音色）" } }).ToArray();
            int selectedLane = selection != null ? chart.Auto(selection) ? CustomTrackVolume.Automatic : chart.Lane(selection) : chart.Strings ? chart.OpenLane : 0;
            if (selection != null && !lanes.Any(lane => lane.Number == selectedLane))
                lanes = lanes.Concat(new[] { new LaneChoice { Number = selectedLane, Label = CustomTrackVolume.LaneLabel(chart, selectedLane) } }).ToArray();
            var laneBox = new ComboBox { Name = "trackVolumeLane", ItemsSource = lanes,
                SelectedItem = lanes.FirstOrDefault(lane => lane.Number == selectedLane) ?? lanes[0] };
            var scope = new ComboBox { Name = "trackVolumeScope", ItemsSource = new[] { "当前难度（" + chart.Label + "）", "当前乐器全部难度" }, SelectedIndex = 0 };
            int maximum = chart.Modern ? 127 : 255;
            var mode = new ComboBox { Name = "trackVolumeMode", ItemsSource = new[] { chart.Modern ? "设置原生音量级（0–127）" : "设置固定音量（0–255）",
                "按当前音量级的百分比（0–400%）", "整体增减（输入增减值）" }, SelectedIndex = 0 };
            var value = new TextBox { Name = "trackVolumeValue", Text = (selection == null ? 127 : chart.Volume(selection)).ToString(CultureInfo.InvariantCulture) };
            AddField(panel, "轨道", laneBox);
            AddField(panel, "修改范围", scope);
            AddField(panel, "调整方式", mode);
            var valueCaption = new TextBlock { Text = "数值（0 表示静音）", Margin = new Thickness(0, 6, 0, 3) };
            panel.Children.Add(valueCaption);
            panel.Children.Add(value);
            var preview = new TextBlock { Name = "trackVolumePreview", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 9) };
            panel.Children.Add(preview);
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = chart.Modern ?
                "SQ3 原生音量级为 0–127，实际幅度按平方曲线变化。百分比修改音量级，达到 127 后不再增大；音色基础音量可在音色库修改。" :
                "SQ2 按当前音量级计算并限制在 0–255。", Opacity = 0.75 });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var apply = SoundButton("应用");
            var add = SoundButton("加");
            var subtract = SoundButton("减");
            var cancel = SoundButton("取消调整");
            apply.Name = "trackVolumeApply";
            add.Name = "trackVolumeAdd";
            subtract.Name = "trackVolumeSubtract";
            cancel.Name = "trackVolumeCancel";
            apply.IsDefault = true;
            cancel.IsCancel = true;
            buttons.Children.Add(apply);
            buttons.Children.Add(add);
            buttons.Children.Add(subtract);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Func<SequenceBlock[]> targets = () => scope.SelectedIndex == 1
                ? doc.Sequence.Blocks.Where(block => block.Editable && block.Part == chart.Part).ToArray() : new[] { chart };
            Func<int?> amount = () =>
            {
                int number;
                return Int32.TryParse(value.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) &&
                    number >= 0 && number <= (mode.SelectedIndex == 2 ? Int32.MaxValue : mode.SelectedIndex == 1 ? 400 : maximum) ? (int?)number : null;
            };
            Action refresh = () =>
            {
                bool offset = mode.SelectedIndex == 2;
                apply.Visibility = offset ? Visibility.Collapsed : Visibility.Visible;
                add.Visibility = subtract.Visibility = offset ? Visibility.Visible : Visibility.Collapsed;
                apply.IsDefault = !offset;
                cancel.IsDefault = offset;
                valueCaption.Text = offset ? "增减数值（输入非负整数，按钮决定方向）" : "数值（0 表示静音）";
                apply.IsEnabled = add.IsEnabled = subtract.IsEnabled = false;
                var lane = laneBox.SelectedItem as LaneChoice;
                var number = amount();
                if (lane == null || !number.HasValue)
                {
                    preview.Text = offset ? "请输入有效的非负整数，用“加”或“减”选择方向。" : mode.SelectedIndex == 1 ? "请输入 0–400 的百分比整数。" :
                        chart.Modern ? "请输入 0–127 的音量整数。" : "请输入 0–255 的音量整数。";
                    return;
                }
                var blocks = targets();
                var notes = blocks.SelectMany(block => block.Events.Where(note => CustomTrackVolume.Matches(block, note, lane.Number))
                    .Select(note => block.Volume(note))).ToArray();
                if (notes.Length == 0) { preview.Text = "该范围内没有匹配的音符。"; return; }
                if (offset)
                {
                    int delta = number.Value;
                    var raised = notes.Select(original => CustomTrackVolume.Offset(original, delta, maximum)).ToArray();
                    var lowered = notes.Select(original => CustomTrackVolume.Offset(original, -delta, maximum)).ToArray();
                    int addChanges = notes.Zip(raised, (before, after) => before != after).Count(different => different);
                    int subtractChanges = notes.Zip(lowered, (before, after) => before != after).Count(different => different);
                    add.IsEnabled = delta != 0 && addChanges != 0;
                    subtract.IsEnabled = delta != 0 && subtractChanges != 0;
                    preview.Text = blocks.Length + " 个难度 · " + notes.Length + " 个匹配音符 · 当前音量 " + notes.Min() + "–" + notes.Max() +
                        Environment.NewLine + "加 " + delta + "：" + raised.Min() + "–" + raised.Max() + " · 将修改 " + addChanges + " 个 · 受上限限制 " +
                        notes.Count(original => (long)original + delta > maximum) + " 个" +
                        Environment.NewLine + "减 " + delta + "：" + lowered.Min() + "–" + lowered.Max() + " · 将修改 " + subtractChanges + " 个 · 受下限限制 " +
                        notes.Count(original => (long)original - delta < 0) + " 个";
                    if (delta == 0) preview.Text += Environment.NewLine + "数值为 0，不会改变音量。";
                    return;
                }
                var next = notes.Select(original => CustomTrackVolume.Value(original, mode.SelectedIndex == 1, number.Value, maximum)).ToArray();
                int changed = notes.Zip(next, (before, after) => before != after).Count(different => different);
                apply.IsEnabled = changed != 0;
                preview.Text = blocks.Length + " 个难度 · " + notes.Length + " 个匹配音符 · 将修改 " + changed + " 个" +
                    Environment.NewLine + "音量 " + notes.Min() + "–" + notes.Max() + " → " + next.Min() + "–" + next.Max();
            };
            laneBox.SelectionChanged += (s, e) => refresh();
            scope.SelectionChanged += (s, e) => refresh();
            mode.SelectionChanged += (s, e) => { value.Text = mode.SelectedIndex == 0 ? (selection == null ? 127 : chart.Volume(selection)).ToString(CultureInfo.InvariantCulture) : "100"; refresh(); };
            value.TextChanged += (s, e) => refresh();
            apply.Click += (s, e) => { refresh(); if (apply.IsEnabled) dialog.DialogResult = true; };
            int direction = 0;
            add.Click += (s, e) => { refresh(); if (add.IsEnabled) { direction = 1; dialog.DialogResult = true; } };
            subtract.Click += (s, e) => { refresh(); if (subtract.IsEnabled) { direction = -1; dialog.DialogResult = true; } };
            cancel.Click += (s, e) => dialog.DialogResult = false;
            refresh();
            dialog.Loaded += (s, e) => { value.Focus(); value.SelectAll(); };
            if (CustomLocalization.ShowWindow(dialog) != true) return;
            var chosen = (LaneChoice)laneBox.SelectedItem;
            int setting = amount().Value;
            var changes = targets().Select(block => new { Block = block, Before = block.Events,
                After = mode.SelectedIndex == 2 ? CustomTrackVolume.ChangeOffset(block, chosen.Number, direction * setting) :
                    CustomTrackVolume.Change(block, chosen.Number, mode.SelectedIndex == 1, setting) })
                .Where(change => change.Before.Where((note, i) => !Object.ReferenceEquals(note, change.After[i])).Any()).ToArray();
            if (changes.Length == 0) return;
            var beforeSelection = selection;
            var current = changes.FirstOrDefault(change => change.Block == chart);
            int selectedIndex = current == null || selection == null ? -1 : Array.IndexOf(current.Before, selection);
            var edit = new Edit { Owner = doc, Chart = chart, OldNote = beforeSelection,
                NewNote = selectedIndex < 0 ? beforeSelection : current.After[selectedIndex],
                VolumeCharts = changes.Select(change => change.Block).ToArray(), BeforeVolumes = changes.Select(change => change.Before).ToArray(),
                AfterVolumes = changes.Select(change => change.After).ToArray() };
            timeline.CancelPointer();
            InvalidatePreview();
            ApplyTrackVolumeEdit(edit, true);
            Remember(edit);
            Refresh();
            Status("已调整 " + chosen.Label + " 的音符音量，可一次撤销全部修改。");
        }

        void ApplyTrackVolumeEdit(Edit edit, bool forward)
        {
            for (int i = 0; i < edit.VolumeCharts.Length; i++) edit.VolumeCharts[i].Events = forward ? edit.AfterVolumes[i] : edit.BeforeVolumes[i];
            if (doc != edit.Owner) Box("documents").SelectedItem = edit.Owner;
            if (chart != edit.Chart) Box("charts").SelectedItem = edit.Chart;
            Select(forward ? edit.NewNote : edit.OldNote);
            Refresh();
        }
    }
}
