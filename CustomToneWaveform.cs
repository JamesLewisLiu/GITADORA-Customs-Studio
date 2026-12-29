using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GfdmAudio;

namespace GfdmChartEditor
{
    // All positions are PCM frames. The right selection boundary is exclusive.
    sealed class CustomToneWaveform : FrameworkElement
    {
        enum Drag { None, Select, Start, End, Pan }
        const int BucketSize = 128, GroupSize = 32, OverviewSize = BucketSize * GroupSize;
        const double Inset = 13, Top = 31, HandleRadius = 6;
        static readonly Brush Background = Solid(0x101821), Ruler = Solid(0x192431), Text = Solid(0xBDCCDA),
            Wave = Solid(0x60CBBC), Highlight = Solid(0xB0FFEE), Selection = Solid(0x224848),
            Accent = Solid(0x71E3CF), Amber = Solid(0xFFD379);
        static readonly Pen Border = Line(0x364653), Grid = Line(0x253440), Axis = Line(0x415465),
            Edge = Line(0x71E3CF, 1.5), Hover = Line(0xA9BBC9), Playhead = Line(0xFFD379, 1.8),
            SampleLine = Line(0x60CBBC, 1.5), SelectedLine = Line(0xB0FFEE, 1.5);
        readonly Pcm audio;
        readonly short[] lows, highs;
        readonly int overviewOffset;
        readonly Dictionary<string, RulerLabel> labels = new Dictionary<string, RulerLabel>();
        int viewStart, viewFrames, playbackFrame = -1;
        int anchorFrame, panStart;
        double anchorX, hoverX = -1;
        Drag drag;
        bool moved;
        DrawingGroup backdrop;
        StreamGeometry envelope;
        GeometryGroup samples;
        Typeface labelFont;
        double labelDpi;

        internal int StartFrame { get; private set; }
        internal int FrameCount { get; private set; }
        internal event Action RangeChanged;
        internal int PlaybackFrame
        {
            get { return playbackFrame; }
            set
            {
                int next = Math.Max(-1, Math.Min(audio.Frames, value));
                if (next == playbackFrame) return;
                playbackFrame = next;
                InvalidateVisual();
            }
        }

        internal CustomToneWaveform(Pcm audio)
        {
            if (audio == null || audio.Rate <= 0 || (audio.Channels != 1 && audio.Channels != 2) || audio.Frames < 1)
                throw new ArgumentException("A nonempty mono or stereo audio source is required.", "audio");
            this.audio = audio;
            MinHeight = 140;
            Focusable = true;
            ClipToBounds = true;
            Cursor = Cursors.Cross;
            viewFrames = audio.Frames;
            FrameCount = Math.Min(audio.Frames, audio.Rate);
            int buckets = 1 + (audio.Frames - 1) / BucketSize;
            overviewOffset = buckets * audio.Channels;
            lows = new short[overviewOffset + (audio.Frames / OverviewSize) * audio.Channels];
            highs = new short[lows.Length];
            for (int block = 0; block < buckets; block++)
            {
                int start = block * BucketSize;
                int end = start + Math.Min(BucketSize, audio.Frames - start);
                for (int channel = 0; channel < audio.Channels; channel++)
                {
                    int slot = block * audio.Channels + channel;
                    short low = Int16.MaxValue, high = Int16.MinValue;
                    ReadSamples(start, end, channel, ref low, ref high);
                    lows[slot] = low;
                    highs[slot] = high;
                }
            }
            // A second level adds at most 1/32 to the peak cache. Full-song pans
            // can then skip large spans without rescanning every fine bucket.
            for (int group = 0; group < audio.Frames / OverviewSize; group++)
            {
                int first = group * GroupSize * audio.Channels;
                int end = first + GroupSize * audio.Channels;
                for (int channel = 0; channel < audio.Channels; channel++)
                {
                    short low = Int16.MaxValue, high = Int16.MinValue;
                    for (int i = first + channel; i < end; i += audio.Channels)
                    {
                        if (lows[i] < low) low = lows[i];
                        if (highs[i] > high) high = highs[i];
                    }
                    int slot = overviewOffset + group * audio.Channels + channel;
                    lows[slot] = low;
                    highs[slot] = high;
                }
            }
        }

        double WidthInPixels { get { return Math.Max(1, ActualWidth - 2 * Inset); } }
        double Bottom { get { return ActualHeight - Inset; } }
        double Ratio(double x) { return Math.Max(0, Math.Min(1, (x - Inset) / WidthInPixels)); }
        internal double XForFrame(int frame) { return Inset + (frame - viewStart) * WidthInPixels / viewFrames; }
        internal int FrameAt(double x) { return viewStart + (int)Math.Round(Ratio(x) * viewFrames); }

        internal void SetRange(int startFrame, int frameCount)
        {
            if (StartFrame == startFrame && FrameCount == frameCount) return;
            SetSelection(startFrame, frameCount, false);
            RevealSelection();
        }

        void SetSelection(int start, int count, bool notify)
        {
            start = Math.Max(0, Math.Min(audio.Frames - 1, start));
            count = Math.Max(1, Math.Min(audio.Frames - start, count));
            if (start == StartFrame && count == FrameCount) return;
            StartFrame = start;
            FrameCount = count;
            InvalidateVisual();
            if (notify && RangeChanged != null) RangeChanged();
        }

        void RevealSelection()
        {
            if (StartFrame >= viewStart && StartFrame + FrameCount <= viewStart + viewFrames) return;
            int length = Math.Max(viewFrames, FrameCount);
            SetView(StartFrame - (length - FrameCount) / 2, length);
        }

        internal void Fit() { SetView(0, audio.Frames); }

        internal void ZoomSelection()
        {
            int margin = Math.Max(4, FrameCount / 8);
            SetView(StartFrame - margin, Math.Min(audio.Frames, FrameCount + 2 * margin));
        }

        void SetView(double start, int frames)
        {
            int from = (int)Math.Round(Math.Max(0, Math.Min(audio.Frames - frames, start)));
            if (from == viewStart && frames == viewFrames) return;
            viewStart = from;
            viewFrames = frames;
            backdrop = null;
            InvalidateVisual();
        }

        internal void ZoomAt(double x, int wheelDelta)
        {
            double factor = Math.Pow(1.6, -wheelDelta / 120.0);
            int length = (int)Math.Round(Math.Min(audio.Frames, Math.Max(8, viewFrames * factor)));
            SetView(viewStart + Ratio(x) * (viewFrames - length), length);
        }

        Drag Hit(double x)
        {
            double left = Math.Abs(x - XForFrame(StartFrame));
            double right = Math.Abs(x - XForFrame(StartFrame + FrameCount));
            if (Math.Min(left, right) > HandleRadius) return Drag.Select;
            return left < right ? Drag.Start : Drag.End;
        }

        internal void BeginSelection(double x)
        { BeginDrag(x, Hit(x)); }

        void BeginDrag(double x, Drag mode)
        {
            drag = mode;
            anchorX = x;
            anchorFrame = FrameAt(x);
            moved = false;
            if (drag == Drag.Select) SetSelection(anchorFrame, FrameCount, true);
            else anchorFrame = drag == Drag.Start ? StartFrame + FrameCount : StartFrame;
        }

        internal void DragSelection(double x)
        {
            if (drag == Drag.None) return;
            if (drag == Drag.Pan)
            {
                SetView(panStart + (anchorX - x) * viewFrames / WidthInPixels, viewFrames);
                return;
            }
            if (!moved && Math.Abs(x - anchorX) < 1) return;
            moved = true;
            int frame = FrameAt(x);
            if (drag == Drag.Start) frame = Math.Min(anchorFrame - 1, frame);
            if (drag == Drag.End) frame = Math.Max(anchorFrame + 1, frame);
            SetSelection(Math.Min(frame, anchorFrame), Math.Abs(frame - anchorFrame), true);
        }

        internal void EndSelection()
        {
            if (!moved && (drag == Drag.Start || drag == Drag.End))
                SetSelection(FrameAt(anchorX), FrameCount, true);
            drag = Drag.None;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (drag != Drag.None || (e.ChangedButton != MouseButton.Middle && e.ChangedButton != MouseButton.Left)) return;
            Focus();
            if (!CaptureMouse()) return;
            Point position = e.GetPosition(this);
            double x = position.X;
            if (e.ChangedButton == MouseButton.Middle)
            {
                drag = Drag.Pan;
                anchorX = x;
                panStart = viewStart;
                Cursor = Cursors.ScrollWE;
            }
            // The ruler always starts a new selection, including at an existing boundary.
            else if (position.Y < Top - HandleRadius) BeginDrag(x, Drag.Select);
            else BeginSelection(x);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point position = e.GetPosition(this);
            double x = position.X;
            if (IsMouseCaptured) DragSelection(x);
            else
            {
                hoverX = x;
                Cursor = position.Y < Top - HandleRadius || Hit(x) == Drag.Select ? Cursors.Cross : Cursors.SizeWE;
                InvalidateVisual();
            }
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (!IsMouseCaptured || e.ChangedButton != (drag == Drag.Pan ? MouseButton.Middle : MouseButton.Left)) return;
            DragSelection(e.GetPosition(this).X);
            EndSelection();
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            drag = Drag.None;
            hoverX = -1;
            Cursor = Cursors.Cross;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            hoverX = -1;
            InvalidateVisual();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (drag == Drag.None) ZoomAt(e.GetPosition(this).X, e.Delta);
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key != Key.Left && e.Key != Key.Right) return;
            int delta = e.Key == Key.Left ? -1 : 1;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) SetSelection(StartFrame, FrameCount + delta, true);
            else SetSelection(Math.Min(audio.Frames - FrameCount, StartFrame + delta), FrameCount, true);
            RevealSelection();
            e.Handled = true;
        }

        void ReadSamples(int start, int end, int channel, ref short low, ref short high)
        {
            int stride = audio.Channels;
            var values = audio.Samples;
            int limit = end * stride;
            for (int i = start * stride + channel; i < limit; i += stride)
            {
                short value = values[i];
                if (value < low) low = value;
                if (value > high) high = value;
            }
        }

        // Use raw frames at the two bucket boundaries so zooming never smears a transient into its neighbour.
        void Peaks(int start, int end, int channel, out short low, out short high)
        {
            low = Int16.MaxValue;
            high = Int16.MinValue;
            int aligned = Math.Min(end, start + (BucketSize - start % BucketSize) % BucketSize);
            ReadSamples(start, aligned, channel, ref low, ref high);
            int position = aligned;
            while (position <= end - BucketSize)
            {
                bool overview = position % OverviewSize == 0 && position <= end - OverviewSize;
                int index = (overview ? overviewOffset + position / OverviewSize * audio.Channels :
                    position / BucketSize * audio.Channels) + channel;
                if (lows[index] < low) low = lows[index];
                if (highs[index] > high) high = highs[index];
                position += overview ? OverviewSize : BucketSize;
            }
            ReadSamples(position, end, channel, ref low, ref high);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            backdrop = null;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (ActualWidth <= Inset * 2 || Bottom <= Top) return;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (labelFont != CustomLocalization.UiTypeface || labelDpi != dpi)
            {
                labels.Clear();
                backdrop = null;
                labelFont = CustomLocalization.UiTypeface;
                labelDpi = dpi;
            }
            if (backdrop == null) BuildBackdrop();
            dc.DrawDrawing(backdrop);
            double left = XForFrame(StartFrame), right = XForFrame(StartFrame + FrameCount);
            double visibleLeft = Math.Max(Inset, left), visibleRight = Math.Min(Inset + WidthInPixels, right);
            if (visibleRight > visibleLeft)
            {
                var selected = new Rect(visibleLeft, Top, Math.Max(1, visibleRight - visibleLeft), Bottom - Top);
                dc.DrawRectangle(Selection, null, selected);
                dc.PushClip(new RectangleGeometry(selected));
                DrawWave(dc, true);
                dc.Pop();
            }
            if (IsHitTestVisible)
            {
                DrawHandle(dc, left, Top);
                DrawHandle(dc, right, Bottom);
            }
            if (drag == Drag.None && hoverX >= Inset && hoverX <= Inset + WidthInPixels)
                dc.DrawLine(Hover, new Point(hoverX, Top), new Point(hoverX, Bottom));
            if (playbackFrame >= viewStart && playbackFrame <= viewStart + viewFrames)
            {
                double x = XForFrame(playbackFrame);
                dc.DrawLine(Playhead, new Point(x, Top), new Point(x, Bottom));
                dc.DrawEllipse(Amber, null, new Point(x, Top - 2), 3.5, 3.5);
            }
        }

        void DrawHandle(DrawingContext dc, double x, double y)
        {
            if (x < Inset || x > Inset + WidthInPixels) return;
            dc.DrawLine(Edge, new Point(x, Top), new Point(x, Bottom));
            dc.DrawRoundedRectangle(Accent, null, new Rect(x - 4, y - 4, 8, 8), 2, 2);
        }

        void DrawWave(DrawingContext dc, bool selected)
        {
            var brush = selected ? Highlight : Wave;
            if (samples == null) dc.DrawGeometry(brush, null, envelope);
            else
            {
                dc.DrawGeometry(null, selected ? SelectedLine : SampleLine, envelope);
                dc.DrawGeometry(brush, null, samples);
            }
        }

        void DrawSamples(StreamGeometryContext geometry, int channel, double y, double scale)
        {
            double width = WidthInPixels / viewFrames;
            for (int frame = 0; frame < viewFrames; frame++)
            {
                double value = audio.Samples[(viewStart + frame) * audio.Channels + channel];
                var point = new Point(Inset + (frame + 0.5) * width, y - value * scale);
                if (frame == 0) geometry.BeginFigure(new Point(Inset, point.Y), false, false);
                geometry.LineTo(point, true, false);
                if (width >= 7) samples.Children.Add(new EllipseGeometry(point, 2.5, 2.5));
                if (frame == viewFrames - 1) geometry.LineTo(new Point(Inset + WidthInPixels, point.Y), true, false);
            }
        }

        void BuildBackdrop()
        {
            backdrop = new DrawingGroup();
            envelope = new StreamGeometry();
            samples = viewFrames <= WidthInPixels ? new GeometryGroup() : null;
            using (var dc = backdrop.Open())
            using (var geometry = envelope.Open())
            {
                dc.DrawRoundedRectangle(Background, Border, new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1), 7, 7);
                dc.DrawRoundedRectangle(Ruler, null, new Rect(1, 1, ActualWidth - 2, Top - 2), 6, 6);
                DrawRuler(dc);
                double width = WidthInPixels;
                int pixels = (int)Math.Ceiling(width);
                double height = (Bottom - Top) / audio.Channels;
                var bottomEdge = samples == null ? new Point[pixels] : null;
                for (int channel = 0; channel < audio.Channels; channel++)
                {
                    double y = Top + (channel + 0.5) * height;
                    dc.DrawLine(Axis, new Point(Inset, y), new Point(WidthInPixels + Inset, y));
                    if (audio.Channels == 2)
                    {
                        var text = Label(channel == 0 ? "L" : "R");
                        text.Draw(dc, 3, y - text.Height * 0.5);
                    }
                    double scale = (height * 0.45 - 1) / 32768;
                    if (samples != null)
                    {
                        DrawSamples(geometry, channel, y, scale);
                        continue;
                    }
                    for (int i = 0; i < pixels; i++)
                    {
                        int start = viewStart + (int)((long)i * viewFrames / pixels);
                        int end = viewStart + (int)((long)(i + 1) * viewFrames / pixels);
                        short low, high;
                        Peaks(start, Math.Max(start + 1, end), channel, out low, out high);
                        double x = Inset + (i + 0.5) * width / pixels;
                        var top = new Point(x, y - high * scale - 0.55);
                        if (i == 0) geometry.BeginFigure(top, true, true);
                        else geometry.LineTo(top, true, false);
                        bottomEdge[i] = new Point(x, y - low * scale + 0.55);
                    }
                    for (int i = pixels - 1; i >= 0; i--) geometry.LineTo(bottomEdge[i], true, false);
                }
                DrawWave(dc, false);
            }
            envelope.Freeze();
            if (samples != null) samples.Freeze();
            backdrop.Freeze();
        }

        void DrawRuler(DrawingContext dc)
        {
            double from = (double)viewStart / audio.Rate;
            double span = (double)viewFrames / audio.Rate;
            int precision = span >= 1 ? 3 : Math.Min(6, 3 + (int)Math.Ceiling(-Math.Log10(span)));
            var first = Label(Timestamp(from, precision));
            var last = Label(Timestamp(from + span, precision));
            first.Draw(dc, Inset, 5);
            double lastLeft = Inset + WidthInPixels - last.Width;
            if (lastLeft > Inset + first.Width + 8) last.Draw(dc, lastLeft, 5);
            double minimum = span * (Math.Max(first.Width, last.Width) + 24) / WidthInPixels;
            double step = Math.Pow(10, Math.Floor(Math.Log10(minimum)));
            if (step < minimum) step *= 2;
            if (step < minimum) step *= 2.5;
            if (step < minimum) step *= 2;
            double minor = step / 5;
            long firstTick = (long)Math.Ceiling(from / minor);
            long lastTick = (long)Math.Floor((from + span) / minor);
            for (long tick = firstTick; tick <= lastTick; tick++)
            {
                bool major = tick % 5 == 0;
                double x = Inset + WidthInPixels * (tick * minor - from) / span;
                dc.DrawLine(Axis, new Point(x, Top - (major ? 7 : 4)), new Point(x, Top));
                if (!major) continue;
                dc.DrawLine(Grid, new Point(x, Top), new Point(x, Bottom));
                var text = Label(Timestamp(tick * minor, precision));
                double left = x - text.Width / 2;
                if (left > Inset + first.Width + 8 && left + text.Width + 8 < lastLeft)
                    text.Draw(dc, left, 5);
            }
        }

        static string Timestamp(double seconds, int precision)
        {
            double rounded = Math.Round(seconds, precision);
            int minutes = (int)(rounded / 60);
            return minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                (rounded - minutes * 60).ToString("00." + new string('0', precision), CultureInfo.InvariantCulture);
        }

        sealed class RulerLabel
        {
            internal readonly double Width, Height;
            readonly DrawingGroup drawing = new DrawingGroup();

            internal RulerLabel(FormattedText text)
            {
                Width = text.Width;
                Height = text.Height;
                using (var context = drawing.Open()) context.DrawText(text, new Point());
                drawing.Freeze();
            }

            internal void Draw(DrawingContext dc, double x, double y)
            {
                dc.PushTransform(new TranslateTransform(x, y));
                dc.DrawDrawing(drawing);
                dc.Pop();
            }
        }

        RulerLabel Label(string text)
        {
            RulerLabel label;
            if (labels.TryGetValue(text, out label)) return label;
            if (labels.Count >= 64) labels.Clear();
            label = new RulerLabel(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, labelFont, 11, Text, labelDpi));
            labels.Add(text, label);
            return label;
        }

        static Brush Solid(int rgb)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            return brush;
        }

        static Pen Line(int rgb, double size = 1)
        {
            var pen = new Pen(Solid(rgb), size);
            pen.Freeze();
            return pen;
        }
    }
}
