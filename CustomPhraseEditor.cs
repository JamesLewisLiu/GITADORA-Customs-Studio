using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GfdmChartEditor
{
    sealed class PhraseProgressBar : FrameworkElement
    {
        const double Inset = 16, BarTop = 25, BarHeight = 32, HitRadius = 7;
        const int MaximumSections = 16;
        static readonly Brush TrackBrush = ColorBrush(23, 33, 47);
        static readonly Brush TrackBorder = ColorBrush(70, 87, 110);
        static readonly Brush MarkerBrush = ColorBrush(255, 211, 121);
        static readonly Brush TextBrush = ColorBrush(210, 224, 242);
        static readonly Brush SelectedSegmentBrush = ColorBrush(87, 75, 49);
        static readonly Brush[] SegmentBrushes = { ColorBrush(35, 62, 73), ColorBrush(44, 49, 77), ColorBrush(42, 61, 65) };
        static Typeface Font { get { return CustomLocalization.UiTypeface; } }
        readonly List<ProjectPhrase> points;
        readonly int duration, lastAllowed, cursor;
        double? dragX;
        int dragOrigin;
        internal event Action<bool> Changed;
        internal ProjectPhrase Selected { get; private set; }
        internal int Count { get { return points.Count; } }
        internal int SelectedIndex { get { return points.IndexOf(Selected); } }

        internal PhraseProgressBar(ProjectPhrase[] original, int durationMs, int playheadMs)
        {
            points = original.Select(Clone).ToList();
            duration = Math.Max(1, Math.Max(durationMs, points.Count == 0 ? 0 : points.Last().Milliseconds));
            // An older project may already have a marker exactly at the chart end.
            lastAllowed = Math.Max(duration - 1, points.Count == 0 ? 0 : points.Last().Milliseconds);
            cursor = Math.Max(0, Math.Min(duration, playheadMs));
            Selected = points.FirstOrDefault();
            Height = 88;
            Focusable = true;
            AutomationProperties.SetName(this, "Phrase 分段进度条");
        }

        static Brush ColorBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        static ProjectPhrase Clone(ProjectPhrase point)
        { return new ProjectPhrase { Milliseconds = point.Milliseconds, Type = point.Type }; }

        internal ProjectPhrase[] CopyPoints() { return points.Select(Clone).ToArray(); }

        double TrackWidth { get { return Math.Max(1, ActualWidth - Inset * 2); } }
        internal double XForTime(int time) { return Inset + TrackWidth * time / duration; }
        double MillisecondsPerPixel { get { return duration / TrackWidth; } }

        void Notify(bool edited)
        {
            InvalidateVisual();
            if (Changed != null) Changed(edited);
        }

        internal void SelectPoint(int index)
        {
            if (index < 0 || index >= points.Count || Selected == points[index]) return;
            Selected = points[index];
            Notify(false);
        }

        internal bool PlaceOrSelect(double x)
        {
            var nearest = points.OrderBy(p => Math.Abs(x - XForTime(p.Milliseconds))).FirstOrDefault();
            if (nearest != null && Math.Abs(x - XForTime(nearest.Milliseconds)) <= HitRadius)
            {
                SelectPoint(points.IndexOf(nearest));
                return true;
            }
            if (points.Count >= MaximumSections) return false;
            int time = (int)Math.Round(Math.Max(0, Math.Min(lastAllowed, (x - Inset) * MillisecondsPerPixel)));
            int existing = points.FindIndex(p => p.Milliseconds == time);
            if (existing >= 0) { SelectPoint(existing); return true; }
            int type = Enumerable.Range(1, 15).FirstOrDefault(i => points.All(p => p.Type != i));
            Selected = new ProjectPhrase { Milliseconds = time, Type = type == 0 ? 1 : type };
            int next = points.FindIndex(p => p.Milliseconds > time);
            points.Insert(next < 0 ? points.Count : next, Selected);
            Notify(true);
            return true;
        }

        internal void BeginDrag(double x)
        {
            if (Selected == null) return;
            dragX = x;
            dragOrigin = Selected.Milliseconds;
        }

        internal void DragTo(double x)
        {
            if (!dragX.HasValue) return;
            var bounds = TimeBounds();
            double value = dragOrigin + (x - dragX.Value) * MillisecondsPerPixel;
            SetTime((int)Math.Round(Math.Max(bounds.Item1, Math.Min(bounds.Item2, value))));
        }

        internal void EndDrag() { dragX = null; }

        Tuple<int, int> TimeBounds()
        {
            int index = SelectedIndex;
            return Tuple.Create(index <= 0 ? 0 : points[index - 1].Milliseconds + 1,
                index + 1 >= points.Count ? lastAllowed : points[index + 1].Milliseconds - 1);
        }

        internal bool SetTime(int value)
        {
            if (Selected == null) return false;
            var bounds = TimeBounds();
            if (value < bounds.Item1 || value > bounds.Item2) return false;
            if (Selected.Milliseconds != value)
            {
                Selected.Milliseconds = value;
                Notify(true);
            }
            return true;
        }

        internal void SetType(int value)
        {
            if (Selected == null || Selected.Type == value || value < 0 || value > Byte.MaxValue) return;
            Selected.Type = value;
            Notify(true);
        }

        internal void RemovePoint()
        {
            if (Selected == null || points.Count <= 1) return;
            int index = SelectedIndex;
            points.RemoveAt(index);
            Selected = points[Math.Min(index, points.Count - 1)];
            Notify(true);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            double x = e.GetPosition(this).X;
            if (PlaceOrSelect(x))
            {
                BeginDrag(x);
                CaptureMouse();
            }
            Focus();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var x = e.GetPosition(this).X;
            if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) DragTo(x);
            Cursor = IsMouseCaptured ? Cursors.SizeWE : points.Any(p => Math.Abs(x - XForTime(p.Milliseconds)) <= HitRadius) ? Cursors.SizeWE : Cursors.Cross;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!IsMouseCaptured) return;
            DragTo(e.GetPosition(this).X);
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            EndDrag();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key != Key.Delete) return;
            RemovePoint();
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            dc.DrawRoundedRectangle(TrackBrush, new Pen(TrackBorder, 1), new Rect(Inset, BarTop, TrackWidth, BarHeight), 4, 4);
            for (int i = 0; i < points.Count; i++)
            {
                var point = points[i];
                bool active = point == Selected;
                double x = XForTime(point.Milliseconds);
                double next = i + 1 < points.Count ? XForTime(points[i + 1].Milliseconds) : Inset + TrackWidth;
                dc.DrawRectangle(active ? SelectedSegmentBrush : SegmentBrushes[point.Type % SegmentBrushes.Length], null,
                    new Rect(x, BarTop + 1, Math.Max(0, next - x), BarHeight - 2));
                if (next - x >= 38)
                {
                    string number = "P" + (i + 1).ToString("00"), title = number + " · " + CustomPhraseTypes.Name(point.Type);
                    DrawLabel(dc, Label(title, TextBrush, 12).Width + 16 <= next - x ? title : number, x + 8, BarTop + 7, TextBrush, 12);
                }
            }
            double cursorX = XForTime(cursor);
            dc.DrawLine(new Pen(TextBrush, 1) { DashStyle = DashStyles.Dot }, new Point(cursorX, BarTop), new Point(cursorX, BarTop + BarHeight));
            foreach (var point in points.Where(p => p != Selected)) DrawMarker(dc, point, false);
            if (Selected != null) DrawMarker(dc, Selected, true);
            for (int i = 0; i <= 4; i++)
            {
                int ms = (int)(duration * (long)i / 4);
                double x = XForTime(ms);
                dc.DrawLine(new Pen(TrackBorder, 1), new Point(x, BarTop + BarHeight + 3), new Point(x, BarTop + BarHeight + 7));
                string label = Timeline.TimeText(ms / 1000.0, i == 4);
                var text = Label(label, TextBrush, 11);
                dc.DrawText(text, new Point(Math.Max(Inset, Math.Min(Inset + TrackWidth - text.Width, x - text.Width / 2)), BarTop + BarHeight + 10));
            }
        }

        void DrawMarker(DrawingContext dc, ProjectPhrase point, bool active)
        {
            double x = XForTime(point.Milliseconds);
            var pen = new Pen(MarkerBrush, active ? 2 : 1);
            dc.DrawLine(pen, new Point(x, BarTop - 5), new Point(x, BarTop + BarHeight));
            dc.DrawEllipse(active ? MarkerBrush : TrackBrush, pen, new Point(x, BarTop - 8), 5, 5);
        }

        FormattedText Label(string value, Brush brush, double size)
        {
            return new FormattedText(CustomLocalization.T(value), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Font, size, brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        void DrawLabel(DrawingContext dc, string value, double x, double y, Brush brush, double size)
        { dc.DrawText(Label(value, brush, size), new Point(x, y)); }
    }

    sealed partial class Editor
    {
        void EditProjectPhrases()
        {
            if (project == null) return;
            if (playing) Pause();
            int duration = (int)Math.Min(Int32.MaxValue, Math.Ceiling(doc.Sequence.Blocks.Where(b => b.Rate > 0)
                .Max(b => 1000.0 * b.End / b.Rate)));
            var dialog = CustomDialog("编辑 Phrase", 680);
            var panel = (StackPanel)dialog.Content;
            var track = new PhraseProgressBar(project.Settings.Phrases, duration, (int)Math.Min(Int32.MaxValue, playhead * 1000));
            panel.Children.Add(new TextBlock { Text = "点击空白处放置分隔点，拖动分隔点调整段首。白线表示当前播放头。", Margin = new Thickness(0, 0, 0, 6) });
            panel.Children.Add(track);
            var fields = new Grid { Margin = new Thickness(0, 1, 0, 0) };
            panel.Children.Add(fields);
            var points = new ComboBox();
            var time = new TextBox { ToolTip = "输入精确毫秒，按 Enter 或点击设定时间。" };
            var type = new ComboBox { IsEditable = true, IsTextSearchEnabled = false, SelectedValuePath = "Value",
                ToolTip = "选择段落名称，或输入 0–255 的类型编号。已有的未知编号会保留。" };
            var setTime = SoundButton("设定时间");
            var remove = SoundButton("删除分隔点");
            AddPhraseField(fields, "段落", points, 180);
            AddPhraseField(fields, "段首（毫秒）", time, 115);
            AddPhraseField(fields, "类型（编号 / 名称）", type, 143);
            AddPhraseField(fields, null, setTime, 110);
            AddPhraseField(fields, null, remove, 132);
            var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 9) };
            panel.Children.Add(hint);
            var confirm = new CheckBox { Content = "已确认 Phrase 段落", IsChecked = project.Settings.PhraseConfirmed };
            panel.Children.Add(confirm);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = SoundButton("取消");
            cancel.IsCancel = true;
            var save = SoundButton("应用并保存");
            save.IsDefault = true;
            actions.Children.Add(cancel);
            actions.Children.Add(save);
            panel.Children.Add(actions);
            bool binding = false;
            ProjectPhrase shownPoint = null;
            int? shownTime = null;
            int? shownType = null;
            Action<bool> refresh = edited =>
            {
                binding = true;
                if (edited) confirm.IsChecked = false;
                points.ItemsSource = track.CopyPoints().Select((p, index) => "P" + (index + 1).ToString("00") + "   " +
                    Timeline.TimeText(p.Milliseconds / 1000.0, true) + "   ·   " + CustomPhraseTypes.Display(p.Type)).ToArray();
                points.SelectedIndex = track.SelectedIndex;
                var selected = track.Selected;
                bool pointChanged = selected != shownPoint;
                int? milliseconds = selected == null ? (int?)null : selected.Milliseconds;
                if (pointChanged || milliseconds != shownTime)
                {
                    time.Text = milliseconds.HasValue ? milliseconds.Value.ToString(CultureInfo.InvariantCulture) : "";
                    shownPoint = selected;
                    shownTime = milliseconds;
                }
                int? value = selected == null ? (int?)null : selected.Type;
                if (pointChanged || value != shownType || type.Items.Count == 0)
                {
                    type.ItemsSource = CustomPhraseTypes.Choices(value);
                    type.SelectedValue = value;
                    type.Text = value.HasValue ? CustomPhraseTypes.Display(value.Value) : "";
                    shownType = value;
                }
                time.IsEnabled = type.IsEnabled = setTime.IsEnabled = selected != null;
                remove.IsEnabled = track.Count > 1;
                hint.Text = track.Count + " / 16 段   ·   类型可重复。选择名称或输入 0–255 的类型编号。";
                binding = false;
            };
            Func<bool> applyTime = () =>
            {
                int value;
                if (track.Selected != null && Int32.TryParse(time.Text, out value) && track.SetTime(value)) return true;
                hint.Text = "段首需要是毫秒整数，并位于前后分隔点之间。";
                time.Focus();
                time.SelectAll();
                return false;
            };
            Func<bool> applyType = () =>
            {
                int value;
                if (track.Selected != null && CustomPhraseTypes.TryParse(type.Text, out value))
                {
                    track.SetType(value);
                    return true;
                }
                hint.Text = "请选择段落名称，或输入 0–255 的类型编号。";
                type.Focus();
                return false;
            };
            track.Changed += refresh;
            points.SelectionChanged += (s, e) => { if (!binding) track.SelectPoint(points.SelectedIndex); };
            type.SelectionChanged += (s, e) =>
            {
                var selectedType = e.AddedItems.OfType<PhraseTypeChoice>().FirstOrDefault();
                if (!binding && selectedType != null) track.SetType(selectedType.Value);
            };
            type.KeyDown += (s, e) => { if (e.Key == Key.Enter) { applyType(); e.Handled = true; } };
            setTime.Click += (s, e) => applyTime();
            time.KeyDown += (s, e) => { if (e.Key == Key.Enter) { applyTime(); e.Handled = true; } };
            remove.Click += (s, e) => track.RemovePoint();
            cancel.Click += (s, e) => dialog.DialogResult = false;
            save.Click += (s, e) =>
            {
                bool confirmed = confirm.IsChecked == true;
                if (!applyTime() || !applyType()) return;
                confirm.IsChecked = confirmed;
                dialog.DialogResult = true;
            };
            refresh(false);
            if (CustomLocalization.ShowWindow(dialog) != true) return;
            var segments = track.CopyPoints();
            CustomProject.ValidatePhrases(segments);
            project.Settings.Phrases = segments;
            project.Settings.PhraseConfirmed = confirm.IsChecked == true;
            doc.Phrases = CustomProject.ToPhrases(project.Settings);
            doc.PhrasePath = doc.PhraseError = null;
            RefreshPhrasePanel();
            RenderPlayhead();
            SaveProject();
        }

        static void AddPhraseField(Grid fields, string label, Control control, double width)
        {
            int column = fields.ColumnDefinitions.Count;
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            var panel = new StackPanel { Margin = new Thickness(0, 0, column == 4 ? 0 : 8, 0), VerticalAlignment = VerticalAlignment.Bottom };
            if (label != null)
            {
                panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 3) });
                AutomationProperties.SetName(control, label);
            }
            panel.Children.Add(control);
            Grid.SetColumn(panel, column);
            fields.Children.Add(panel);
        }
    }
}
