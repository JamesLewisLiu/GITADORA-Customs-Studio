using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GfdmChartEditor
{
    struct NotePlacement
    {
        public uint Tick, Hold;
        public int[] Lanes;
        public bool Automatic, Merge;
    }

    sealed class Timeline : FrameworkElement
    {
        enum DragAxis { None, Horizontal, Vertical }
        struct VisibleNote
        {
            public Event Event;
            public uint Tick, Hold;
            public int Lane;
            public bool Automatic;
        }

        const double Ruler = 72, Edge = 19, Accessory = 46, DrumAccessoryGap = 9,
            JudgeInset = 61, PastLaneHeight = 20, LegendGap = 4, DrumPadPanelPixels = 104;
        static Typeface Font { get { return CustomLocalization.UiTypeface; } }
        static readonly Brush Back = Solid(0x101620), Rail = Solid(0x182333), Text = Solid(0xC5D1DF),
            Dim = Solid(0x8C9EB4), White = Solid(0xF8FCFF), Open = Solid(0xE4D7F8), Auto = Solid(0xA8B5CB);
        static readonly Pen Divider = Line(0x405169), MeasureLine = Line(0xF9DD43, 1.4), Beat = Line(0x546B87),
            HalfBeat = Line(0x435975), Minor = Line(0x304158), HitLine = Line(0x71E3CF, 2);
        static readonly Brush PhraseGold = Solid(0xFFD379), PhraseLabel = Solid(0x473925);
        static readonly Pen PhraseLine = Line(0x967247), CurrentPhraseLine = Line(0xFFD379, 1.5);
        static readonly Brush PhraseEven = Tint(PhraseGold, 0.035), PhraseOdd = Tint(PhraseGold, 0.065),
            PhraseCurrent = Tint(PhraseGold, 0.11);
        static readonly string[] DrumNames = { "HH", "SN", "BD", "HT", "LT", "RC", "LC", "FT", "LP" };
        static readonly string[] FretNames = { "R", "G", "B", "Y", "P" };
        static readonly int[] ClassicFretOrder = { 0, 1, 2 }, ModernFretOrder = { 0, 1, 2, 3, 4 };
        static readonly int[] ClassicDrumOrder = { 0, 1, 2, 3, 4, 5 };
        static readonly int[] ModernDrumOrder = { 6, 0, 8, 1, 3, 2, 4, 7, 5 };
        static readonly int[] NoColumns = new int[0];
        static readonly int[][] DrumColumns = Enumerable.Range(0, ModernDrumOrder.Length).Select(index => new[] { index }).ToArray();
        static readonly int[][] FretColumns = Enumerable.Range(0, 1 << ModernFretOrder.Length)
            .Select(mask => ModernFretOrder.Where(index => (mask & (1 << index)) != 0).ToArray()).ToArray();
        static readonly int[] ClassicDrumWidths = { 36, 36, 56, 36, 36, 44 };
        static readonly int[] ModernDrumWidths = { 107, 77, 77, 85, 79, 98, 74, 77, 108 };
        static Brush[] Palette(params int[] rgb) { return rgb.Select(Solid).ToArray(); }
        static readonly Brush[] Frets = Palette(0xF23C51, 0x31CD63, 0x328CFF, 0xFFD83C, 0xF372B8);
        static readonly Brush[] Drums = Palette(0x37BAF5, 0xFEED39, 0xC79BEF, 0x62CF77, 0xE64F65, 0x51C6EA, 0xF1759E, 0xFB9A54, 0xED83AB);
        static readonly Brush[] ClassicDrums = Palette(0x5CE1F5, 0xFFE620, 0xCFB2E6, 0x52C45E, 0xE84B52, 0x47A5E7);
        static readonly Brush GuitarBed = Solid(0x08090B), GuitarAlt = Solid(0x0D0E11);
        static readonly Pen GuitarLaneLine = Line(0x555962), GuitarLaneCenter = Line(0x24272C, 0.7);
        static readonly BitmapSource FretHead = GameSkin.EmbeddedImage("gf", "fret-head"),
            LaneBody = GameSkin.EmbeddedImage("gf", "lane-body"), WailLabel = GameSkin.EmbeddedImage("gf", "wail-label"),
            NativeJudge = GameSkin.EmbeddedImage("gf", "judge-up"), NativeJudgeArrow = GameSkin.EmbeddedImage("gf", "wail-up"),
            NativeCaps = GameSkin.EmbeddedImage("gf", "lane-frame"), NativeRails = GameSkin.EmbeddedImage("gf", "lane-outer-frame");
        static readonly BitmapSource[] GuitarJudges = { null, NativeJudge, GameSkin.EmbeddedImage("gf", "judge-down"),
            GameSkin.EmbeddedImage("gf", "judge-front") };
        static readonly BitmapSource[] GuitarArrows = { null, NativeJudgeArrow, GameSkin.EmbeddedImage("gf", "judge-arrow-down"),
            GameSkin.EmbeddedImage("gf", "judge-arrow-front") };
        static readonly ImageSource[] WailNotes = { null, GameSkin.EmbeddedImage("gf", "wail-note-up"),
            GameSkin.EmbeddedImage("gf", "wail-note-down"), GameSkin.EmbeddedImage("gf", "wail-note-front") };
        static readonly ImageSource FrameLeft = FrameSlice(NativeRails, 0, 0, 9, 1080),
            FrameRight = FrameSlice(NativeRails, 351, 0, 9, 1080),
            FrameTop = FrameSlice(NativeCaps, 0, 0, 360, 76),
            FrameBottom = FrameSlice(NativeCaps, 0, 1004, 360, 76),
            FretIcons = FrameSlice(FretHead, 0, 0, 288, 48);
        static readonly BitmapSource DrumBody = GameSkin.EmbeddedImage("dm", "lane-body"),
            DrumFrame = GameSkin.EmbeddedImage("dm", "lane-outer-frame"), DrumJudge = GameSkin.EmbeddedImage("dm", "judge");
        static readonly ImageSource DrumFrameLeft = FrameSlice(DrumFrame, 0, 0, 16, 1082),
            DrumFrameRight = FrameSlice(DrumFrame, 766, 0, 16, 1082);
        static readonly BitmapSource[] DrumPads = Enumerable.Range(0, 9)
            .Select(index => GameSkin.EmbeddedImage("dm", "pad-" + index.ToString("00"))).ToArray();
        // Pad origins measured against the reference at the board's 782-pixel width.
        static readonly Point[] DrumPadOrigins = {
            new Point(2, 4), new Point(110, 6), new Point(185, 11), new Point(261, 17), new Point(348, 21),
            new Point(430, 10), new Point(528, 28), new Point(603, 18), new Point(693, 4)
        };

        public SequenceBlock Chart;
        public BeatGrid Beats;
        public PhraseSection[] Phrases = PhraseTable.Empty;
        public GameSkin Skin;
        public Event Selected;
        public double PixelsPerSecond = 300, Playhead;
        public double GameSpeed = 1;
        public double GameScrollCoefficient = 1;
        public bool UseGameSpeed;
        public int Snap, Combo;
        public bool AddMode, PlaceOpen, ShowAutoNotes, AutoPlaying, PreviewWailingFront;
        public Action<Event> Select;
        public Action<Event, uint, int, bool> Move;
        public Action<Event, uint> ResizeHold;
        public Action<NotePlacement> Place;
        public Action<Event> MakeOpen;
        public Action<Event> CycleWailing;
        public Action<double> Seek;
        Event dragging;
        Event pressedWail, clickedNote;
        int placementColumn = -1, placementLastColumn;
        DragAxis placementAxis;
        uint placementTick, placementEnd;
        bool placementMerge;
        int clickCount, lastClickTime;
        Point down;
        double panAnchor;
        bool panning, moved, holdArmed, resizingHold;
        uint targetTick, targetHold;
        int targetLane;
        bool targetAuto;
        readonly DrawingVisual graphics = new DrawingVisual();
        readonly Dictionary<Tuple<string, double, Brush, bool>, DrawingGroup> labels =
            new Dictionary<Tuple<string, double, Brush, bool>, DrawingGroup>();
        Typeface labelFont;
        CultureInfo labelCulture;
        double labelDpi;
        Event[] indexedEvents;
        VisibleNote[] indexedNotes = new VisibleNote[0];
        ulong[] lastHoldEnd = new ulong[0];

        public Timeline()
        {
            Focusable = true; ClipToBounds = true;
            AddVisualChild(graphics);
        }
        protected override int VisualChildrenCount { get { return 1; } }
        protected override Visual GetVisualChild(int index)
        {
            if (index != 0) throw new ArgumentOutOfRangeException("index");
            return graphics;
        }
        // Increasing time extends towards the bottom for GF and the top for DM.
        internal int TimeDirection { get { return Chart != null && Chart.Strings ? 1 : -1; } }
        internal double JudgeY
        {
            get { return TimeDirection > 0 ? Edge + JudgeInset : ActualHeight - Edge - (NativeDrums ? DrumPadPanelHeight : JudgeInset); }
        }
        internal double ChartTop { get { return TimeDirection > 0 ? JudgeY - PastLaneHeight : Edge; } }
        internal double ChartBottom { get { return TimeDirection > 0 ? ActualHeight - Edge : NativeDrums ? JudgeY : JudgeY + PastLaneHeight; } }
        internal double LegendTop { get { return TimeDirection > 0 ? Edge : NativeDrums ? JudgeY : ChartBottom + LegendGap; } }
        double LaneHeight { get { return Math.Max(1, TimeDirection > 0 ? ChartBottom - JudgeY : JudgeY - ChartTop); } }
        internal double ScrollPixelsPerSecond
        {
            get { return UseGameSpeed ? ScrollSpeed.PixelsPerSecond(Math.Max(1, ActualHeight), GameScrollCoefficient, Chart.Modern, Chart.Strings) : PixelsPerSecond; }
        }
        internal double ViewSeconds { get { return LaneHeight / ScrollPixelsPerSecond; } }
        internal double Y(double tick) { return JudgeY + TimeDirection * (tick / Chart.Rate - Playhead) * ScrollPixelsPerSecond; }
        internal double TickAt(double y) { return (Playhead + TimeDirection * (y - JudgeY) / ScrollPixelsPerSecond) * Chart.Rate; }
        internal static int[] LaneOrder(SequenceBlock chart)
        {
            return chart.Strings ? (chart.Modern ? ModernFretOrder : ClassicFretOrder)
                : chart.Modern ? ModernDrumOrder : ClassicDrumOrder;
        }
        internal static IEnumerable<double> Subdivisions(BeatGrid beats, int i, int snap)
        {
            for (int n = 1; n < snap; n++) yield return beats.TickInSpan(i, (double)n / snap);
        }
        bool NativeGuitar { get { return Chart.Strings && Chart.Modern && LaneBody != null; } }
        bool NativeDrums { get { return Chart != null && !Chart.Strings && Chart.Modern && DrumBody != null; } }
        double DrumPadScale { get { return BodyWidth(DrumPads.Length) / DrumBody.PixelWidth; } }
        double DrumPadPanelHeight { get { return DrumPadPanelPixels * DrumPadScale; } }
        const double NativeFretWidth = 294, NativeSideRatio = 66 / NativeFretWidth;
        double BodyWidth(int count)
        {
            double reserve = (Chart.Strings && !NativeGuitar ? Accessory : 0) + AutoWidth + 2 * Ruler;
            double available = (ActualWidth - reserve) / (NativeGuitar ? 1 + NativeSideRatio : 1);
            return Math.Max(count * 16, Math.Min(Chart.Strings ? count * 44.0 : count * 54.0, available));
        }
        double SideWidth(double body) { return !Chart.Strings ? 0 : NativeGuitar ? body * NativeSideRatio : Accessory; }
        double AutoWidth { get { return ShowAutoNotes ? DrumAccessoryGap + Accessory : 0; } }
        double AutoX(double rail, double body) { return rail + SideWidth(body) + DrumAccessoryGap; }
        double[] ColumnEdges(int count, double width)
        {
            int[] weights = Chart.Strings ? null : Chart.Modern ? ModernDrumWidths : ClassicDrumWidths;
            double total = weights == null ? count : weights.Sum();
            var edges = new double[count + 1];
            edges[0] = Left(width);
            for (int i = 0; i < count; i++) edges[i + 1] = edges[i] + width * (weights == null ? 1 : weights[i]) / total;
            return edges;
        }

        internal double LaneCenter(int index)
        {
            int count = LaneOrder(Chart).Length;
            return Center(ColumnEdges(count, BodyWidth(count)), index);
        }
        internal double AutoTrackCenter()
        {
            double body = BodyWidth(LaneOrder(Chart).Length);
            return AutoX(Left(body) + body, body) + Accessory / 2;
        }

        public static string LaneName(SequenceBlock chart, int lane)
        {
            if (!chart.Strings) return lane >= 0 && lane < (chart.Modern ? 9 : 6) ? DrumNames[lane] : "0x" + lane.ToString("X2");
            if (chart.IsOpen(lane)) return "OPEN（全松键）";
            if (lane <= 0 || lane > (chart.Modern ? 31 : 7)) return "0x" + lane.ToString("X2");
            return String.Join(" + ", FretNames.Where((name, i) => (lane & (1 << i)) != 0));
        }

        int[] Columns(int lane, int[] order)
        {
            if (Chart.Strings) return FretColumns[lane & ((1 << order.Length) - 1)];
            int index = Array.IndexOf(order, lane);
            return index < 0 ? NoColumns : DrumColumns[index];
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            DrawFrame();
        }

        internal void DrawFrame()
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (labelFont != Font || labelDpi != dpi || labelCulture != CultureInfo.CurrentUICulture)
            {
                labels.Clear();
                labelFont = Font;
                labelCulture = CultureInfo.CurrentUICulture;
                labelDpi = dpi;
            }
            using (var dc = graphics.RenderOpen()) Paint(dc);
        }

        void IndexNotes()
        {
            if (indexedEvents == Chart.Events) return;
            indexedEvents = Chart.Events;
            indexedNotes = indexedEvents.Where(Chart.IsNote).Select(e => new VisibleNote
            {
                Event = e, Tick = e.Tick, Hold = Chart.Hold(e), Lane = Chart.Lane(e), Automatic = Chart.Auto(e)
            }).OrderBy(e => e.Tick).ToArray();
            lastHoldEnd = new ulong[indexedNotes.Length];
            ulong end = 0;
            for (int i = 0; i < indexedNotes.Length; i++)
            {
                end = Math.Max(end, (ulong)indexedNotes[i].Tick + indexedNotes[i].Hold);
                lastHoldEnd[i] = end;
            }
        }

        int FirstVisible(double lowerTick)
        {
            int low = 0, high = indexedNotes.Length;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (lastHoldEnd[mid] < lowerTick) low = mid + 1; else high = mid;
            }
            return low;
        }

        void Paint(DrawingContext dc)
        {
            dc.DrawRectangle(Back, null, new Rect(0, 0, ActualWidth, ActualHeight));
            if (Chart == null || ActualWidth < 170 || ActualHeight < 145) return;
            var order = LaneOrder(Chart);
            int count = order.Length;
            double width = BodyWidth(count);
            double[] edges = ColumnEdges(count, width);
            double left = Left(width), right = left + width, rail = right;
            double top = ChartTop, bottom = ChartBottom, height = bottom - top;
            double sideWidth = SideWidth(width);
            var bed = new Rect(left, top, width, height);
            var side = new Rect(rail, top, sideWidth, height);
            if (NativeGuitar)
            {
                dc.DrawImage(LaneBody, new Rect(left, LegendTop, width + sideWidth, bottom - LegendTop));
                if (WailLabel != null)
                {
                    double labelTop = JudgeY + 22;
                    double guitarTop = LegendTop + (bottom - LegendTop) * 434 / 1080;
                    double aspect = WailLabel.Height / WailLabel.Width;
                    double labelHeight = Math.Min(sideWidth * 0.36 * aspect, guitarTop - labelTop - 5);
                    if (labelHeight > 0)
                    {
                        double labelWidth = labelHeight / aspect;
                        dc.PushOpacity(0.27);
                        dc.DrawImage(WailLabel, new Rect(rail + (sideWidth - labelWidth) / 2, labelTop, labelWidth, labelHeight));
                        dc.Pop();
                    }
                }
            }
            else if (Chart.Strings)
            {
                dc.DrawRectangle(GuitarBed, GuitarLaneLine, side);
                Label(dc, "Wailing", rail + sideWidth / 2, top + 8, 10, Dim, true);
            }
            if (NativeDrums)
            {
                dc.DrawImage(DrumBody, bed);
                dc.DrawRectangle(Brushes.Black, null, new Rect(left, JudgeY, width, DrumPadPanelHeight));
            }
            if (ShowAutoNotes) dc.DrawRectangle(Rail, Divider, new Rect(AutoX(rail, width), top, Accessory, height));
            if (!NativeGuitar && !NativeDrums) for (int i = 0; i < count; i++)
            {
                var color = ColorFor(order[i]);
                var fill = Chart.Strings ? (i % 2 == 0 ? GuitarBed : GuitarAlt) : Tint(color, i % 2 == 0 ? 0.13 : 0.10);
                dc.DrawRectangle(fill, null, new Rect(edges[i], top, edges[i + 1] - edges[i], height));
                if (i > 0) dc.DrawLine(Chart.Strings ? GuitarLaneLine : Divider, new Point(edges[i], top), new Point(edges[i], bottom));
                if (Chart.Strings)
                    dc.DrawLine(GuitarLaneCenter, new Point(Center(edges, i), top), new Point(Center(edges, i), bottom));
            }
            if (!NativeGuitar && !NativeDrums) dc.DrawRectangle(null, Chart.Strings ? GuitarLaneLine : Divider, bed);
            DrawPhraseRanges(dc, left, right);
            DrawPhrases(dc, left, right);
            bool judgeOnMeasure = DrawGrid(dc, left, right);

            var flashes = new bool[count];
            var judgeDirection = !AutoPlaying && Selected != null
                ? PreviewWailingFront ? WailDirection.Front : Chart.Wailing(Selected) : WailDirection.None;
            double latestWail = 0.10;
            IndexNotes();
            double edgeA = TickAt(top), edgeB = TickAt(bottom);
            double padding = Math.Max(13.0 / ScrollPixelsPerSecond, AutoPlaying ? 0.10 : 0) * Chart.Rate;
            double lowerTick = Math.Min(edgeA, edgeB) - padding, upperTick = Math.Max(edgeA, edgeB) + padding;
            // Let a chip pass over the judgement line visually. The pad panel itself has no note hit targets.
            double overlap = NativeDrums ? 6 : 0;
            dc.PushClip(new RectangleGeometry(new Rect(left, top, rail + sideWidth + AutoWidth - left, height + overlap)));
            for (int i = FirstVisible(lowerTick); i < indexedNotes.Length; i++)
            {
                var note = indexedNotes[i];
                if (note.Tick > upperTick) break;
                if ((ulong)note.Tick + note.Hold < lowerTick || (moved && note.Event == dragging)) continue;
                DrawVisibleNote(dc, note, rail, edges, order, flashes);
                if (NativeGuitar && AutoPlaying && !note.Automatic)
                {
                    double since = Playhead - (double)note.Tick / Chart.Rate;
                    if (since >= 0 && since <= latestWail && Chart.Wail(note.Event))
                    {
                        latestWail = since;
                        judgeDirection = Chart.Wailing(note.Event);
                    }
                }
            }
            if (dragging != null && moved)
                DrawVisibleNote(dc, new VisibleNote { Event = dragging, Tick = targetTick, Hold = targetHold,
                    Lane = targetLane, Automatic = targetAuto }, rail, edges, order, flashes);
            NotePlacement ghost;
            if (placementColumn >= 0 && TryPlacement(order, out ghost))
            {
                dc.PushOpacity(0.55);
                foreach (int lane in ghost.Lanes)
                    DrawNote(dc, null, lane, ghost.Automatic, rail, edges, order, Y(ghost.Tick), Y((double)ghost.Tick + ghost.Hold));
                dc.Pop();
            }
            if (NativeGuitar && NativeJudge != null)
            {
                double scale = width / NativeFretWidth;
                int direction = judgeDirection == WailDirection.None || judgeDirection == WailDirection.Unknown ? 1 : (int)judgeDirection;
                var judge = judgeOnMeasure ? GuitarArrows[direction] ?? NativeJudgeArrow : GuitarJudges[direction] ?? NativeJudge;
                if (judge != null) dc.DrawImage(judge, new Rect(left - 9 * scale, JudgeY - 30 * scale, judge.PixelWidth * scale, judge.PixelHeight * scale));
            }
            else if (NativeDrums)
            {
                if (judgeOnMeasure)
                    dc.DrawLine(MeasureLine, new Point(left, JudgeY), new Point(right, JudgeY));
                else if (DrumJudge != null)
                {
                    double judgeHeight = width * DrumJudge.PixelHeight / DrumJudge.PixelWidth;
                    dc.DrawImage(DrumJudge, new Rect(left, JudgeY - judgeHeight / 2, width, judgeHeight));
                }
                else dc.DrawLine(HitLine, new Point(left, JudgeY), new Point(right, JudgeY));
            }
            else if (!judgeOnMeasure) dc.DrawLine(HitLine, new Point(left, JudgeY), new Point(right, JudgeY));
            dc.Pop();

            DrawLegend(dc, rail, edges, order, flashes);
            if (Chart.Strings) DrawGuitarFrame(dc, left, rail + sideWidth, bottom);
            if (NativeDrums)
            {
                double border = width * 16 / DrumBody.PixelWidth;
                double frameHeight = JudgeY + DrumPadPanelHeight - top;
                DrawFramePart(dc, DrumFrameLeft, new Rect(left - border, top, border, frameHeight));
                DrawFramePart(dc, DrumFrameRight, new Rect(right, top, border, frameHeight));
            }
            if (AutoPlaying)
            {
                Label(dc, "AUTO PLAY", rail + sideWidth + AutoWidth + 15, JudgeY - 20, 12, Dim, false);
                if (Combo > 0) Label(dc, Combo.ToString(), rail + sideWidth + AutoWidth + 15, JudgeY - 2, 24, White, false);
            }
        }

        static ImageSource FrameSlice(BitmapSource image, int x, int y, int width, int height)
        {
            if (image == null) return null;
            var crop = new CroppedBitmap(image, new Int32Rect(x, y, width, height));
            crop.Freeze();
            return crop;
        }

        void DrawGuitarFrame(DrawingContext dc, double left, double right, double bottom)
        {
            const double border = 10;
            const double cap = 13;
            double top = LegendTop - cap;
            DrawFramePart(dc, FrameLeft, new Rect(left - border, top, border, bottom - top + cap));
            DrawFramePart(dc, FrameRight, new Rect(right, top, border, bottom - top + cap));
            DrawFramePart(dc, FrameTop, new Rect(left, top, right - left, cap));
            DrawFramePart(dc, FrameBottom, new Rect(left, bottom, right - left, cap));
        }

        static void DrawFramePart(DrawingContext dc, ImageSource image, Rect bounds)
        {
            if (image != null) dc.DrawImage(image, bounds);
            else dc.DrawRectangle(Rail, GuitarLaneLine, bounds);
        }

        internal Rect DrumPadBounds(int index)
        {
            var pad = DrumPads[index];
            if (!NativeDrums || pad == null) return Rect.Empty;
            double scale = DrumPadScale;
            var origin = DrumPadOrigins[index];
            return new Rect(Left(BodyWidth(DrumPads.Length)) + origin.X * scale,
                JudgeY + origin.Y * scale, pad.PixelWidth * scale, pad.PixelHeight * scale);
        }

        void DrawLegend(DrawingContext dc, double rail, double[] edges, int[] order, bool[] flashes)
        {
            double top = LegendTop;
            double height = NativeDrums ? DrumPadPanelHeight : JudgeInset - PastLaneHeight - LegendGap;
            double sideWidth = SideWidth(edges[order.Length] - edges[0]);
            Brush fill = Chart.Strings ? GuitarBed : Rail;
            Pen edge = Chart.Strings ? GuitarLaneLine : Divider;
            if (!NativeGuitar && !NativeDrums)
            {
                dc.DrawRectangle(fill, edge, new Rect(edges[0], top, edges[order.Length] - edges[0], height));
                if (Chart.Strings) dc.DrawRectangle(fill, edge, new Rect(rail, top, sideWidth, height));
            }
            if (NativeDrums)
            {
                for (int i = 0; i < DrumPads.Length; i++)
                {
                    var bounds = DrumPadBounds(i);
                    if (bounds.IsEmpty) continue;
                    dc.PushOpacity(flashes[i] ? 1 : 0.6);
                    dc.DrawImage(DrumPads[i], bounds);
                    dc.Pop();
                }
            }
            else if (NativeGuitar && FretIcons != null)
            {
                double width = edges[order.Length] - edges[0];
                dc.DrawImage(FretIcons, new Rect(edges[0], top + 2, width, width * 48 / 288));
                for (int i = 0; i < order.Length; i++)
                    if (flashes[i]) dc.DrawRectangle(Tint(ColorFor(order[i]), 0.22), null,
                        new Rect(edges[i] + 2, top + 2, edges[i + 1] - edges[i] - 4, 32));
            }
            else for (int i = 0; i < order.Length; i++)
            {
                double x = edges[i], cell = edges[i + 1] - x;
                var image = Skin == null ? null : Skin.Header(Chart.Strings, order[i]);
                var color = ColorFor(order[i]);
                var icon = new Rect(x + 3, top + 19, cell - 6, 14);
                if (image != null) dc.DrawImage(image, icon);
                else dc.DrawRoundedRectangle(Tint(color, 0.7), new Pen(color, 1), icon, 2, 2);
                if (flashes[i]) dc.DrawRoundedRectangle(Tint(color, 0.5), new Pen(White, 1.5), icon, 2, 2);
                Label(dc, Chart.Strings ? FretNames[order[i]] : DrumNames[order[i]], x + cell / 2, top + 2, 12, color, true);
            }
            if (Chart.Strings) Label(dc, "WAILING", rail + sideWidth / 2, top + 10, 9, Dim, true);
            if (ShowAutoNotes)
            {
                double x = AutoX(rail, edges[order.Length] - edges[0]);
                dc.DrawRectangle(Rail, Divider, new Rect(x, top, Accessory, height));
                Label(dc, "自动音色", x + Accessory / 2, top + 10, 9, Dim, true);
            }
            Label(dc, TimeDirection > 0 ? "↑  GF / BASS" : "↓  DM", 18, top + 11, 11, Text, false);
        }

        void DrawVisibleNote(DrawingContext dc, VisibleNote note, double rail, double[] edges, int[] order, bool[] flashes)
        {
            if (note.Automatic && !ShowAutoNotes) return;
            double y = Y(note.Tick), tail = Y((double)note.Tick + note.Hold);
            if (AutoPlaying)
            {
                double sinceHit = Playhead - (double)note.Tick / Chart.Rate;
                if (!note.Automatic && !Chart.IsOpen(note.Lane) && sinceHit >= 0 && sinceHit < 0.10)
                    foreach (int col in Columns(note.Lane, order)) flashes[col] = true;
                if (TimeDirection * (tail - JudgeY) < -7) return;
                if (TimeDirection * (y - JudgeY) < -7) y = JudgeY;
            }
            DrawNote(dc, note.Event, note.Lane, note.Automatic, rail, edges, order, y, tail);
        }

        bool DrawGrid(DrawingContext dc, double left, double right)
        {
            double top = ChartTop, bottom = ChartBottom;
            double a = TickAt(top), b = TickAt(bottom);
            double first = Math.Min(a, b), last = Math.Max(a, b);
            double previousLabel = Double.NaN;
            int i = Beats.Previous(first);
            bool judgeOnMeasure = false;
            dc.PushClip(new RectangleGeometry(new Rect(0, top, ActualWidth, bottom - top)));
            for (; i < Beats.Marks.Length; i++)
            {
                var mark = Beats.Marks[i];
                if (mark.Tick > last) break;
                double y = Y(mark.Tick);
                bool onJudge = mark.Bar && Math.Abs(y - JudgeY) < 0.75;
                if (onJudge) judgeOnMeasure = true;
                if (!NativeDrums || !onJudge) dc.DrawLine(mark.Bar ? MeasureLine : Beat, new Point(left, y), new Point(right, y));
                if (mark.Bar && (!NativeDrums || y <= bottom) && (Double.IsNaN(previousLabel) || Math.Abs(y - previousLabel) >= 27))
                {
                    previousLabel = y;
                    double labelX = left - (Phrases.Length == 0 ? 53 : 41);
                    double labelY = NativeDrums ? Math.Min(y, bottom - 15) : y;
                    Label(dc, "M" + mark.Measure.ToString("00"), labelX, labelY - 12, 12, Text, false);
                    Label(dc, TimeText(mark.Tick / Chart.Rate, false), labelX, labelY + 2, 10, Dim, false);
                }
                int subdivision = 0;
                // Even when adjacent 1/32 lines land on the same screen pixel, keep the subdivision grid.
                foreach (double tick in Subdivisions(Beats, i, Snap))
                {
                    subdivision++;
                    double sy = Y(tick);
                    dc.DrawLine(subdivision * 2 == Snap ? HalfBeat : Minor, new Point(left, sy), new Point(right, sy));
                }
            }
            dc.Pop();
            return judgeOnMeasure;
        }

        void DrawPhrases(DrawingContext dc, double left, double right)
        {
            if (Phrases.Length == 0) return;
            double top = ChartTop, bottom = ChartBottom;
            int current = PhraseTable.CurrentNumber(Phrases, Playhead);
            dc.PushClip(new RectangleGeometry(new Rect(0, top, ActualWidth, bottom - top)));
            foreach (var phrase in Phrases)
            {
                double y = Y(phrase.Seconds * Chart.Rate);
                if (y < top || y > bottom) continue;
                bool active = current == phrase.Number;
                Pen line = active ? CurrentPhraseLine : PhraseLine;
                dc.DrawLine(line, new Point(left - 7, y), new Point(right, y));
                dc.DrawRoundedRectangle(active ? PhraseGold : PhraseLabel, line, new Rect(left - 70, y - 8, 26, 16), 3, 3);
                Label(dc, "P" + phrase.Number.ToString("00"), left - 57, y - 7, 10, active ? Back : PhraseGold, true);
            }
            dc.Pop();
        }

        void DrawPhraseRanges(DrawingContext dc, double left, double right)
        {
            if (Phrases.Length == 0) return;
            int current = PhraseTable.CurrentNumber(Phrases, Playhead);
            for (int i = 0; i < Phrases.Length; i++)
            {
                var phrase = Phrases[i];
                double start = phrase.Seconds * Chart.Rate;
                double end = i + 1 < Phrases.Length ? Phrases[i + 1].Seconds * Chart.Rate : Chart.End;
                if (end <= start) continue;
                double from = Y(start), to = Y(end);
                double top = Math.Max(ChartTop, Math.Min(from, to));
                double bottom = Math.Min(ChartBottom, Math.Max(from, to));
                if (bottom <= top) continue;
                bool active = current == phrase.Number;
                var fill = active ? PhraseCurrent : (i % 2 == 0 ? PhraseEven : PhraseOdd);
                dc.DrawRectangle(fill, null, new Rect(left, top, right - left, bottom - top));
                dc.DrawRectangle(active ? PhraseGold : PhraseLabel, null, new Rect(left - 7, top, 4, bottom - top));
            }
        }

        internal PhraseSection PhraseMarkerAt(Point point)
        {
            if (Phrases.Length == 0 || point.Y < ChartTop || point.Y > ChartBottom) return null;
            double left = Left(BodyWidth(LaneOrder(Chart).Length));
            if (point.X < left - 70 || point.X > left - 44) return null;
            return Phrases.FirstOrDefault(phrase => Math.Abs(Y(phrase.Seconds * Chart.Rate) - point.Y) <= 8);
        }

        void DrawNote(DrawingContext dc, Event e, int lane, bool automatic, double rail, double[] edges, int[] order, double y, double tail)
        {
            Brush color = automatic ? Auto : Open;
            bool selected = e != null && e == Selected;
            var outline = selected ? new Pen(White, 1.6) : null;
            bool open = !automatic && Chart.IsOpen(lane);
            double body = edges[order.Length] - edges[0];
            double sideWidth = SideWidth(body);
            if (automatic || open)
            {
                double x = automatic ? AutoX(rail, body) + 4 : edges[0] + 1;
                double w = automatic ? Accessory - 8 : body - 2;
                double height = Chart.Strings && open ? 8 : 10;
                NoteGlyph(dc, new Rect(x, y - height / 2, w, height), open && Skin != null ? Skin.Open : null, color, outline, y, tail);
                if (open && (Skin == null || Skin.Open == null)) Label(dc, "OPEN", x + w / 2, y - 7, 10, Back, true);
            }
            else
            {
                int[] cols = Columns(lane, order);
                if (cols.Length == 0 && !AutoPlaying)
                {
                    double unknownRail = AutoX(rail, body);
                    if (ShowAutoNotes)
                    {
                        dc.DrawRoundedRectangle(Rail, outline, new Rect(unknownRail + 2, y - 7, Accessory - 4, 14), 2, 2);
                        Label(dc, lane.ToString("X2"), unknownRail + Accessory / 2, y - 7, 11, Text, true);
                    }
                }
                if (cols.Length > 1)
                    dc.DrawLine(selected ? new Pen(White, 2) : Divider, new Point(Center(edges, cols[0]), y),
                        new Point(Center(edges, cols[cols.Length - 1]), y));
                foreach (int col in cols)
                {
                    var image = Skin == null ? null : Skin.Note(Chart.Strings, order[col]);
                    double height = Chart.Strings ? 8 : 12;
                    NoteGlyph(dc, new Rect(edges[col] + 2, y - height / 2, edges[col + 1] - edges[col] - 4, height), image,
                        ColorFor(order[col]), outline, y, tail);
                }
            }
            bool previewFront = selected && !AutoPlaying && PreviewWailingFront;
            if (e != null && !automatic && (Chart.Wail(e) || previewFront))
            {
                var direction = previewFront ? WailDirection.Front : Chart.Wailing(e);
                var sprite = direction == WailDirection.Unknown ? null : WailNotes[(int)direction] ?? (Skin == null ? null : Skin.Wail);
                if (sprite != null)
                {
                    double height = Math.Min(34, 27 * sprite.Height / sprite.Width);
                    dc.DrawImage(sprite, new Rect(rail + sideWidth / 2 - 13.5, y - height / 2, 27, height));
                }
                else Label(dc, direction == WailDirection.Unknown ? "W?" : "W", rail + sideWidth / 2, y - 8, 13, Open, true);
            }
        }
        static void NoteGlyph(DrawingContext dc, Rect face, ImageSource sprite, Brush color, Pen outline, double y, double tail)
        {
            if (Math.Abs(tail - y) > 1)
            {
                double width = Math.Min(13, face.Width * 0.3);
                dc.DrawRectangle(Tint(color, 0.67), new Pen(Tint(color, 0.84), 1),
                    new Rect(face.X + (face.Width - width) / 2, Math.Min(y, tail), width, Math.Abs(tail - y)));
            }
            if (sprite != null)
            {
                dc.DrawImage(sprite, face);
                if (outline != null) dc.DrawRoundedRectangle(null, outline, face, 2, 2);
            }
            else
            {
                dc.DrawRoundedRectangle(color, outline, face, 2, 2);
                dc.DrawLine(new Pen(Tint(White, 0.65), 1), new Point(face.Left + 2, face.Top + 2), new Point(face.Right - 2, face.Top + 2));
            }
        }
        Brush ColorFor(int lane) { return Chart.Strings ? Frets[lane] : Chart.Modern ? Drums[lane] : ClassicDrums[lane]; }
        static double Center(double[] edges, int index) { return (edges[index] + edges[index + 1]) / 2; }
        double Left(double body)
        {
            return (ActualWidth - body - SideWidth(body) - AutoWidth) / 2;
        }
        void Label(DrawingContext dc, string text, double x, double y, double size, Brush brush, bool center)
        {
            // Only the position changes on most frames. Reuse shaped glyphs and bound the cache for long charts.
            var key = Tuple.Create(text, size, brush, center);
            DrawingGroup drawing;
            if (!labels.TryGetValue(key, out drawing))
            {
                var label = new FormattedText(CustomLocalization.T(text), labelCulture, FlowDirection.LeftToRight, labelFont, size, brush, labelDpi);
                drawing = new DrawingGroup();
                using (var context = drawing.Open())
                    context.DrawText(label, new Point(center ? -label.Width / 2 : 0, 0));
                drawing.Freeze();
                if (labels.Count >= 256) labels.Clear();
                labels.Add(key, drawing);
            }
            dc.PushTransform(new TranslateTransform(x, y));
            dc.DrawDrawing(drawing);
            dc.Pop();
        }
        static Brush Solid(int rgb)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            return brush;
        }
        static Brush Tint(Brush brush, double opacity)
        {
            var tint = brush.Clone();
            tint.Opacity = opacity;
            tint.Freeze();
            return tint;
        }
        static Pen Line(int rgb, double thickness = 1)
        {
            var pen = new Pen(Solid(rgb), thickness);
            pen.Freeze();
            return pen;
        }
        public static string TimeText(double seconds, bool milliseconds)
        {
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return ((int)time.TotalMinutes).ToString("00") + ":" + time.Seconds.ToString("00") +
                (milliseconds ? "." + time.Milliseconds.ToString("000") : "");
        }

        int ColumnAt(Point point, int count)
        {
            double width = BodyWidth(count), offset = point.X - Left(width);
            if (offset >= 0 && offset < width)
            {
                var edges = ColumnEdges(count, width);
                for (int i = 0; i < count; i++) if (point.X < edges[i + 1]) return i;
                return count - 1;
            }
            if (Chart.Strings && offset >= width && offset < width + SideWidth(width)) return count;
            double auto = width + SideWidth(width) + DrumAccessoryGap;
            if (ShowAutoNotes && offset >= auto && offset < auto + Accessory) return count + 1;
            return -1;
        }
        bool Hits(Event e, int column, int[] order, double y)
        {
            int count = order.Length, lane = Chart.Lane(e);
            double at = Y(e.Tick), tail = Y((double)e.Tick + Chart.Hold(e));
            if (y < Math.Min(at, tail) - 8 || y > Math.Max(at, tail) + 8) return false;
            if (Chart.Auto(e)) return column == count + 1;
            if (column == count && Chart.Wail(e)) return true;
            if (Chart.IsOpen(lane)) return column >= 0 && column < count;
            var lanes = Columns(lane, order);
            return lanes.Length == 0 ? column == count + 1 : Array.IndexOf(lanes, column) >= 0;
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (panning || !BeginPointer(e.GetPosition(this), Keyboard.Modifiers, e.Timestamp)) return;
            Focus();
            if (placementColumn >= 0 || dragging != null) CaptureMouse();
            e.Handled = true;
        }

        internal bool ClickTimeline(Point at, ModifierKeys modifiers)
        {
            int timestamp = Environment.TickCount;
            if (!BeginPointer(at, modifiers, timestamp)) return false;
            FinishPointer(at, timestamp);
            return true;
        }

        internal bool BeginPointer(Point at, ModifierKeys modifiers, int? timestamp = null)
        {
            if (Chart == null || at.Y < ChartTop || at.Y > ChartBottom) { ResetClicks(); return false; }
            down = at;
            var phrase = PhraseMarkerAt(at);
            if (phrase != null) { ResetClicks(); Seek(phrase.Seconds); return true; }
            var order = LaneOrder(Chart);
            int column = ColumnAt(at, order.Length);
            if (column < 0) { ResetClicks(); return true; }
            bool wailing = Chart.Strings && column == order.Length && (modifiers & ModifierKeys.Alt) == 0;
            var hit = FindHit(at, column, order, modifiers, wailing);
            if (wailing || (AddMode && hit == null && column != order.Length))
            {
                placementColumn = placementLastColumn = column;
                placementAxis = DragAxis.None;
                placementMerge = (modifiers & ModifierKeys.Shift) != 0 && !PlaceOpen;
                pressedWail = wailing ? hit : null;
                placementTick = placementEnd = Beats.Snap(TickAt(at.Y), Snap);
                InvalidateVisual();
                return true;
            }
            dragging = hit;
            Select(dragging);
            moved = resizingHold = false;
            holdArmed = hit != null && Chart.Modern && Chart.Strings && column < order.Length &&
                IsHeadClick(hit, at) && IsRepeatedClick(hit, timestamp.GetValueOrDefault(Environment.TickCount));
            if (dragging == null) ResetClicks();
            return true;
        }

        Event FindHit(Point at, int column, int[] order, ModifierKeys modifiers, bool allFrets)
        {
            IndexNotes();
            double a = TickAt(at.Y - 8), b = TickAt(at.Y + 8);
            var hits = new List<Event>();
            double first = Math.Min(a, b), last = Math.Max(a, b);
            for (int i = FirstVisible(first); i < indexedNotes.Length && indexedNotes[i].Tick <= last; i++)
            {
                var note = indexedNotes[i];
                if (allFrets ? !note.Automatic && note.Tick >= first : Hits(note.Event, column, order, at.Y))
                    hits.Add(note.Event);
            }
            if (hits.Count == 0) return null;
            hits = hits.OrderBy(n => Math.Abs(Y(n.Tick) - at.Y)).ToList();
            if ((modifiers & ModifierKeys.Alt) != 0) return hits[(hits.IndexOf(Selected) + 1) % hits.Count];
            return Selected != null && Selected.Tick == hits[0].Tick && hits.Contains(Selected) ? Selected : hits[0];
        }

        bool TryPlacement(int[] order, out NotePlacement placement)
        {
            placement = new NotePlacement();
            if (placementColumn == order.Length) return false;
            bool automatic = placementColumn == order.Length + 1;
            bool vertical = placementAxis == DragAxis.Vertical;
            if ((automatic && placementAxis != DragAxis.None) || (vertical && (!Chart.Strings || !Chart.Modern))) return false;
            int first = Math.Min(placementColumn, placementLastColumn), last = Math.Max(placementColumn, placementLastColumn);
            int[] lanes;
            if (automatic) lanes = new[] { 0 };
            else if (!Chart.Strings) lanes = order.Skip(first).Take(last - first + 1).ToArray();
            else
            {
                int lane = ((1 << (last - first + 1)) - 1) << first;
                if (PlaceOpen) lane = Chart.OpenLane;
                lanes = new[] { lane };
            }
            uint tick = Math.Min(placementTick, placementEnd);
            uint hold = Math.Max(placementTick, placementEnd) - tick;
            placement = new NotePlacement { Tick = tick, Hold = hold, Lanes = lanes, Automatic = automatic,
                Merge = placementMerge || (Chart.Strings && !PlaceOpen && placementAxis == DragAxis.Horizontal) };
            return true;
        }

        void UpdatePlacement(Point at)
        {
            if (placementAxis == DragAxis.None)
            {
                placementAxis = PointerAxis(at);
                if (placementAxis == DragAxis.None) return;
            }
            var order = LaneOrder(Chart);
            if (placementAxis == DragAxis.Horizontal && placementColumn < order.Length)
            {
                var edges = ColumnEdges(order.Length, BodyWidth(order.Length));
                double x = Math.Max(edges[0], Math.Min(edges[order.Length] - 0.01, at.X));
                placementLastColumn = ColumnAt(new Point(x, at.Y), order.Length);
            }
            if (placementAxis == DragAxis.Vertical && Chart.Modern && Chart.Strings && placementColumn < order.Length)
            {
                double y = Math.Max(ChartTop, Math.Min(ChartBottom, at.Y));
                placementEnd = Chart.ClampTick(Beats.Snap(TickAt(y), Snap), false);
            }
            InvalidateVisual();
        }

        void ResetClicks() { clickedNote = null; clickCount = 0; }

        DragAxis PointerAxis(Point at)
        {
            double dx = Math.Abs(at.X - down.X), dy = Math.Abs(at.Y - down.Y);
            if (dx < SystemParameters.MinimumHorizontalDragDistance && dy < SystemParameters.MinimumVerticalDragDistance) return DragAxis.None;
            return dx >= dy ? DragAxis.Horizontal : DragAxis.Vertical;
        }

        bool IsHeadClick(Event note, Point at) { return !Chart.Auto(note) && Math.Abs(Y(note.Tick) - at.Y) <= 8; }

        bool IsRepeatedClick(Event note, int timestamp)
        {
            return note == clickedNote && unchecked((uint)(timestamp - lastClickTime)) <= System.Windows.Forms.SystemInformation.DoubleClickTime;
        }

        void NoteClick(Event note, Point at, int timestamp)
        {
            if (!Chart.Strings || !IsHeadClick(note, at))
            { ResetClicks(); return; }
            clickCount = IsRepeatedClick(note, timestamp) ? clickCount + 1 : 1;
            clickedNote = note;
            lastClickTime = timestamp;
            if (clickCount < 3) return;
            ResetClicks();
            if (!Chart.IsOpen(Chart.Lane(note))) MakeOpen(note);
        }
        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (Chart == null || e.ChangedButton != MouseButton.Middle) return;
            CancelPointer();
            down = e.GetPosition(this);
            panAnchor = Playhead;
            panning = true;
            CaptureMouse();
            e.Handled = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point at = e.GetPosition(this);
            if (panning) { Seek(panAnchor - TimeDirection * (at.Y - down.Y) / ScrollPixelsPerSecond); return; }
            UpdatePointer(at);
        }

        internal void UpdatePointer(Point at)
        {
            if (placementColumn >= 0) { UpdatePlacement(at); return; }
            if (dragging == null) return;
            if (!moved)
            {
                var axis = PointerAxis(at);
                if (axis == DragAxis.None) return;
                resizingHold = holdArmed && axis == DragAxis.Vertical;
                moved = true;
            }
            double laneY = Math.Max(ChartTop, Math.Min(ChartBottom, at.Y));
            double value = dragging.Tick + TimeDirection * (laneY - down.Y) / ScrollPixelsPerSecond * Chart.Rate;
            targetLane = Chart.Lane(dragging);
            targetAuto = Chart.Auto(dragging);
            targetHold = Chart.Hold(dragging);
            if (resizingHold)
            {
                targetTick = dragging.Tick;
                uint end = Chart.ClampTick(Beats.Snap(value, Snap), false);
                targetHold = Math.Max(targetTick, end) - targetTick;
                InvalidateVisual();
                return;
            }
            if (!Chart.Strings)
            {
                var order = LaneOrder(Chart);
                int column = ColumnAt(at, order.Length);
                if (column >= 0)
                {
                    targetAuto = column == order.Length + 1;
                    targetLane = targetAuto ? 0 : order[column];
                }
            }
            targetTick = Chart.ClampTick(Beats.Snap(value, Snap), targetAuto);
            InvalidateVisual();
        }
        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (!panning || e.ChangedButton != MouseButton.Middle) return;
            panning = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (dragging == null && placementColumn < 0) return;
            FinishPointer(e.GetPosition(this), e.Timestamp);
            ReleaseMouseCapture();
            e.Handled = true;
        }

        internal void FinishPointer(Point at, int timestamp)
        {
            UpdatePointer(at);
            if (placementColumn >= 0)
            {
                NotePlacement placement;
                var order = LaneOrder(Chart);
                bool wailing = placementColumn == order.Length;
                bool place = TryPlacement(order, out placement);
                var note = pressedWail;
                placementColumn = -1;
                pressedWail = null;
                if (wailing)
                {
                    ResetClicks();
                    if (placementAxis == DragAxis.None) CycleWailing(note);
                }
                else
                {
                    ResetClicks();
                    if (place) Place(placement);
                }
            }
            else if (dragging != null)
            {
                var note = dragging;
                dragging = null;
                if (moved)
                {
                    ResetClicks();
                    if (resizingHold) ResizeHold(note, targetHold);
                    else Move(note, targetTick, targetLane, targetAuto);
                }
                else NoteClick(note, at, timestamp);
            }
            InvalidateVisual();
        }

        void ClearPointer()
        {
            placementColumn = -1;
            pressedWail = dragging = null;
            panning = moved = holdArmed = resizingHold = false;
            ResetClicks();
            InvalidateVisual();
        }
        internal void CancelPointer()
        {
            ClearPointer();
            if (IsMouseCaptured) ReleaseMouseCapture();
        }
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (placementColumn >= 0 || dragging != null || panning) ClearPointer();
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (Chart == null) return;
            CancelPointer();
            Seek(Playhead - TimeDirection * Math.Sign(e.Delta) * ViewSeconds / 3);
            e.Handled = true;
        }
    }
}
