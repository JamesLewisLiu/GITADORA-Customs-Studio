using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GfdmAudio;

namespace GfdmChartEditor
{
    enum WailDirection { None, Up, Down, Front, Unknown }

    // Each record retains its entire event payload, including bytes the editor does not interpret.
    sealed class Event
    {
        public readonly byte[] Bytes;
        public uint Tick { get { return Bin.UInt(Bytes, 0); } }
        public Event(byte[] bytes) { Bytes = bytes; }
    }

    sealed class SequenceBlock
    {
        internal static readonly string[] DifficultyNames = { "NOV", "BSC", "ADV", "EXT", "MAS" };
        public readonly bool Modern;
        public readonly int Part, Level, Kind, Rate, BeatDivision, Stride, HeaderOffset;
        public readonly byte[] Prefix, Suffix;
        public readonly Event[] Original;
        public readonly uint End;
        public Event[] Events;
        public bool XgWailing;
        public bool Editable { get { return Kind == 0 && Part <= (Modern ? 2 : 3) && Rate > 0 && BeatDivision > 0; } }
        public bool Strings { get { return Part != 0; } }
        public string Label
        {
            get
            {
                return (Level < DifficultyNames.Length ? DifficultyNames[Level] : "LV " + Level) + "-" + new[] { "D", "G", "B", "O" }[Part];
            }
        }
        public override string ToString() { return Label; }

        public SequenceBlock(byte[] prefix, int headerOffset, Event[] events, byte[] suffix, bool modern)
        {
            Prefix = prefix; HeaderOffset = headerOffset; Original = Events = events; Suffix = suffix; Modern = modern;
            End = events.Length == 0 ? 0 : events.Max(e => e.Tick);
            Kind = prefix[headerOffset + 21]; Level = prefix[headerOffset + 22]; Part = prefix[headerOffset + 23];
            Rate = modern ? Bin.Short(prefix, headerOffset + 24) : 300;
            BeatDivision = modern ? Bin.Short(prefix, headerOffset + 26) : 480;
            Stride = modern ? Bin.Int(prefix, headerOffset + 28) : 16;
        }
        public int Type(Event e) { return e.Bytes[Modern ? 4 : 5]; }
        public bool IsNote(Event e) { return Modern ? Type(e) == 16 : Type(e) <= 1; }
        public bool Auto(Event e) { return Modern ? e.Bytes[52] != 0 : Type(e) == 1; }
        public int OpenLane { get { return Modern ? 0 : 16; } }
        public bool IsOpen(int lane) { return Strings && lane == OpenLane; }
        public bool Wail(Event e) { return Strings && (Modern ? (e.Bytes[50] & 1) != 0 : (e.Bytes[4] & 32) != 0); }
        public WailDirection Wailing(Event e)
        {
            if (!Wail(e)) return WailDirection.None;
            if (!Modern) return WailDirection.Up;
            switch (e.Bytes[49])
            {
                case 0: return WailDirection.Up;
                case 1: return XgWailing ? WailDirection.Front : WailDirection.Up;
                case 2: return WailDirection.Down;
                default: return WailDirection.Unknown;
            }
        }
        public uint Sound(Event e) { return Modern ? Bin.UInt(e.Bytes, 32) : (uint)Bin.Short(e.Bytes, 8); }
        public uint Length(Event e) { return Modern ? Bin.UInt(e.Bytes, 36) : (uint)Bin.Short(e.Bytes, 10); }
        public uint Hold(Event e) { return Modern && Strings ? Bin.UInt(e.Bytes, 8) : 0; }
        public byte Volume(Event e) { return e.Bytes[Modern ? 45 : 12]; }
        public int Lane(Event e) { return Modern ? e.Bytes[48] : Strings ? e.Bytes[4] & 31 : e.Bytes[4] & 15; }

        public uint ClampTick(uint tick, bool automatic)
        {
            var start = Original.FirstOrDefault(e => Type(e) == (Modern ? 7 : 112));
            var end = Original.FirstOrDefault(e => Type(e) == (Modern ? 8 : 128));
            uint lower = !automatic && start != null ? start.Tick : 0;
            uint upper = !automatic && end != null ? end.Tick : End;
            if (upper == 0) upper = End;
            return Math.Max(lower, Math.Min(Math.Max(lower, upper), tick));
        }

        public Event Edit(Event original, uint tick, int lane, bool automatic, uint sound, byte volume,
            uint length, uint hold, WailDirection wail, BeatGrid grid, int subdivisions = 0)
        {
            bool newNote = original == null;
            bool moved = newNote || tick != original.Tick;
            if (moved || automatic != Auto(original))
                if (ClampTick(tick, automatic) != tick)
                    throw new InvalidDataException("此位置超出演奏区间。");
            if (!Modern && (sound > UInt16.MaxValue || length > UInt16.MaxValue))
                throw new InvalidDataException("SQ2 音色编号和时限最大为 65535。");
            if (!Modern && wail != WailDirection.None && wail != WailDirection.Up)
                throw new InvalidDataException("SQ2 的 Wailing 使用单一标记。");
            if (wail == WailDirection.Front && !XgWailing)
                throw new InvalidDataException("M32 的向前仅用于轨头预览。编辑 XG2 谱面时可切换 Wailing 规则。");
            if (wail == WailDirection.Unknown && (newNote || Wailing(original) != WailDirection.Unknown))
                throw new InvalidDataException("未知 Wailing 方向只能从原音符保留。");
            if (hold > 0 && (newNote || hold != Hold(original) || moved) && (ulong)tick + hold > End)
                throw new InvalidDataException("长按结束位置超出谱面。");

            var bytes = newNote ? new byte[Stride] : (byte[])original.Bytes.Clone();
            Sequence.Write(bytes, 0, tick);
            if (Modern)
            {
                bytes[4] = 16;
                if (moved) Sequence.Write(bytes, 16, grid.Position(tick, subdivisions));
                if (newNote || length != Length(original))
                {
                    uint start = grid.Position(tick), end = grid.Position((double)tick + length);
                    uint duration = length == 0 ? (Strings ? 0u : 80u) : Math.Max(start, end) - start;
                    Sequence.Write(bytes, 20, duration);
                }
                Sequence.Write(bytes, 32, sound);
                Sequence.Write(bytes, 36, length);
                bytes[45] = volume;
                if (newNote || automatic != Auto(original))
                {
                    bytes[52] = (byte)(automatic ? 1 : 0);
                    if (!Strings) bytes[46] = bytes[52];
                }
                if (Strings || !automatic || newNote || automatic != Auto(original))
                    bytes[48] = (byte)(automatic && !Strings ? 255 : lane);
                if (Strings)
                {
                    if (newNote || hold != Hold(original))
                    {
                        Sequence.Write(bytes, 8, hold);
                        bytes[50] = (byte)((bytes[50] & ~2) | (hold == 0 ? 0 : 2));
                    }
                    if (newNote || wail != Wailing(original))
                    {
                        bytes[50] = (byte)((bytes[50] & ~1) | (wail != WailDirection.None ? 1 : 0));
                        bytes[49] = wail == WailDirection.Front ? (byte)1 : wail == WailDirection.Down ? (byte)2 : (byte)0;
                    }
                }
            }
            else
            {
                bytes[5] = (byte)(automatic ? 1 : 0);
                if (!automatic || newNote || automatic != Auto(original))
                {
                    int mask = Strings ? 31 : 15;
                    bytes[4] = (byte)((bytes[4] & ~mask) | (automatic ? 0 : lane));
                }
                if (Strings && (newNote || wail != Wailing(original)))
                    bytes[4] = (byte)((bytes[4] & ~32) | (wail == WailDirection.Up ? 32 : 0));
                Sequence.WriteShort(bytes, 8, sound);
                Sequence.WriteShort(bytes, 10, length);
                bytes[12] = volume;
            }
            return new Event(bytes);
        }

        public Event[] Replace(Event before, Event after)
        {
            var result = new List<Event>(Events);
            if (before != null)
            {
                int at = result.IndexOf(before);
                if (at < 0) throw new InvalidOperationException("找不到所选音符。");
                if (after != null && after.Tick == before.Tick)
                {
                    result[at] = after;
                    return result.ToArray();
                }
                result.RemoveAt(at);
            }
            if (after != null) InsertNote(result, after);
            return result.ToArray();
        }

        public Event[] InsertNotes(IEnumerable<Event> notes)
        {
            var result = new List<Event>(Events);
            foreach (var note in notes) InsertNote(result, note);
            return result.ToArray();
        }

        void InsertNote(List<Event> result, Event note)
        {
            int chipEnd = Modern ? 8 : 128, final = Modern ? 15 : 240;
            int at = result.FindIndex(e => e.Tick > note.Tick ||
                (e.Tick == note.Tick && (Type(e) == chipEnd || Type(e) == final)));
            result.Insert(at < 0 ? result.Count : at, note);
        }
    }

    sealed class BeatGrid
    {
        public sealed class Mark
        {
            public double Tick, Beat;
            public bool Bar;
            public int Measure;
        }

        public readonly Mark[] Marks;
        readonly double beatTicks;
        readonly int division;
        readonly Dictionary<int, Mark[]> tempoInsideBeat = new Dictionary<int, Mark[]>();

        public BeatGrid(Sequence sequence, SequenceBlock chart)
        {
            division = chart.BeatDivision;
            var meta = sequence.Blocks.FirstOrDefault(b => b.Kind == 1 && b.Rate > 0 && b.BeatDivision > 0);
            var tempo = meta == null ? null : meta.Original.FirstOrDefault(e =>
                meta.Type(e) == (chart.Modern ? 1 : 16) && Bin.UInt(e.Bytes, chart.Modern ? 52 : 8) != 0);
            beatTicks = tempo == null ? chart.Rate * 0.5 :
                chart.Rate * Bin.UInt(tempo.Bytes, chart.Modern ? 52 : 8) / 1000000.0;
            var marks = new List<Mark>();
            if (meta != null)
            {
                int measure = 0;
                foreach (var group in meta.Original.Where(e => meta.Type(e) == (chart.Modern ? 5 : 80) ||
                    meta.Type(e) == (chart.Modern ? 6 : 96)).OrderBy(e => e.Tick).GroupBy(e => e.Tick))
                {
                    var first = group.First();
                    bool bar = group.Any(e => meta.Type(e) == (chart.Modern ? 5 : 80));
                    if (bar) measure++;
                    double tick = (double)first.Tick * chart.Rate / meta.Rate;
                    double beat = chart.Modern ? (double)Bin.UInt(first.Bytes, 16) / meta.BeatDivision
                        : marks.Count == 0 ? 0 : marks[marks.Count - 1].Beat + 1;
                    marks.Add(new Mark { Tick = tick, Beat = beat, Bar = bar, Measure = measure });
                }
            }
            if (marks.Count == 0)
            {
                // Fallback for files without bar/beat events.
                for (int i = 0; i <= Math.Min(50000.0, Math.Ceiling(chart.End / beatTicks)); i++)
                    marks.Add(new Mark { Tick = i * beatTicks, Beat = i, Bar = i % 4 == 0, Measure = i / 4 + 1 });
            }
            Marks = marks.ToArray();
            if (meta != null && chart.Modern)
            {
                var changes = meta.Original.Where(e => meta.Type(e) == 1).Select(e => new Mark {
                    Tick = (double)e.Tick * chart.Rate / meta.Rate, Beat = (double)Bin.UInt(e.Bytes, 16) / meta.BeatDivision
                }).OrderBy(m => m.Tick).GroupBy(m => Previous(m.Tick));
                foreach (var group in changes)
                {
                    int i = group.Key;
                    if (i + 1 == Marks.Length) continue;
                    var from = Marks[i];
                    var end = Marks[i + 1];
                    var anchors = new List<Mark>();
                    foreach (var change in group)
                    {
                        if (change.Tick <= from.Tick || change.Beat <= from.Beat || change.Tick >= end.Tick || change.Beat >= end.Beat) continue;
                        anchors.Add(change);
                        from = change;
                    }
                    if (anchors.Count != 0) tempoInsideBeat.Add(i, anchors.ToArray());
                }
            }
        }

        public int Previous(double tick)
        {
            int lo = 0, hi = Marks.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Marks[mid].Tick <= tick) lo = mid + 1; else hi = mid;
            }
            return Math.Max(0, lo - 1);
        }

        public double Span(int i)
        {
            return i + 1 < Marks.Length ? Marks[i + 1].Tick - Marks[i].Tick :
                i > 0 ? Marks[i].Tick - Marks[i - 1].Tick : beatTicks;
        }

        public uint Position(double tick, int subdivisions = 0)
        {
            int i = Previous(tick);
            double delta = BeatSpan(i);
            double fraction = BeatFraction(i, tick);
            if (subdivisions > 0)
            {
                // A native integer timestamp can be half a tick away from its musical subdivision.
                double snapped = Math.Round(fraction * subdivisions) / subdivisions;
                if (Math.Abs(tick - TickInSpan(i, snapped)) <= 0.500001) fraction = snapped;
            }
            double beat = Marks[i].Beat + fraction * delta;
            return (uint)Math.Max(0, Math.Min(UInt32.MaxValue, Math.Round(beat * division)));
        }

        public uint Snap(double tick, int subdivisions)
        {
            if (subdivisions != 0)
            {
                int i = Previous(tick);
                double fraction = Math.Round(BeatFraction(i, tick) * subdivisions) / subdivisions;
                tick = TickInSpan(i, fraction);
            }
            return (uint)Math.Max(0, Math.Min(UInt32.MaxValue, Math.Round(tick)));
        }

        double BeatSpan(int i)
        {
            return i + 1 < Marks.Length ? Marks[i + 1].Beat - Marks[i].Beat : i > 0 ? Marks[i].Beat - Marks[i - 1].Beat : 1;
        }

        double BeatFraction(int i, double tick)
        {
            Mark[] anchors;
            if (!tempoInsideBeat.TryGetValue(i, out anchors)) return (tick - Marks[i].Tick) / Span(i);
            var start = Marks[i];
            var end = Marks[i + 1];
            foreach (var anchor in anchors)
            {
                if (tick < anchor.Tick) { end = anchor; break; }
                start = anchor;
            }
            double beat = start.Beat + (tick - start.Tick) * (end.Beat - start.Beat) / (end.Tick - start.Tick);
            return (beat - Marks[i].Beat) / BeatSpan(i);
        }

        public double TickInSpan(int i, double fraction)
        {
            Mark[] anchors;
            if (!tempoInsideBeat.TryGetValue(i, out anchors)) return Marks[i].Tick + fraction * Span(i);
            double beat = Marks[i].Beat + fraction * BeatSpan(i);
            var start = Marks[i];
            var end = Marks[i + 1];
            foreach (var anchor in anchors)
            {
                if (beat < anchor.Beat) { end = anchor; break; }
                start = anchor;
            }
            return start.Tick + (beat - start.Beat) * (end.Tick - start.Tick) / (end.Beat - start.Beat);
        }
    }

    sealed class Sequence
    {
        public readonly bool Modern;
        public readonly byte[] Header, Footer;
        public readonly SequenceBlock[] Blocks;
        public uint MusicId { get { return Bin.UInt(Header, 20); } }
        public Sequence WithMusicId(uint musicId)
        {
            var header = (byte[])Header.Clone();
            Write(header, 20, musicId);
            return new Sequence(Modern, header, Blocks, Footer);
        }
        public string Extension { get { return Modern ? ".sq3" : ".sq2"; } }
        SequenceBlock TimingBlock { get { return Blocks.FirstOrDefault(b => b.Kind == 1 && b.Rate > 0 && b.BeatDivision > 0); } }

        Sequence(bool modern, byte[] header, SequenceBlock[] blocks, byte[] footer)
        { Modern = modern; Header = header; Blocks = blocks; Footer = footer; }

        public static Sequence Read(byte[] data)
        {
            if (data.Length < 32 || !Bin.Is(data, 0, "SEQP"))
                throw new InvalidDataException("无法识别谱面文件。");
            bool modern = data[6] != 2;
            int p = modern ? Bin.Int(data, 16) : 32, count = Bin.Int(data, 24);
            if (p < 32 || p > data.Length || count < 1 || count > (data.Length - p) / 48)
                throw new InvalidDataException("SEQP 目录超出文件范围。");
            byte[] header = Slice(data, 0, p);
            var blocks = new SequenceBlock[count];
            for (int i = 0; i < count; i++)
            {
                if (p > data.Length - 48) throw new InvalidDataException("谱面块不完整。");
                int total = Bin.Int(data, p), offset = modern ? Bin.Int(data, p + 4) : 16;
                if (offset == 0) offset = 16;
                if (total > data.Length - p || offset < 16 || total - 32L < offset ||
                    !Bin.Is(data, p + offset, modern ? "SQ3T" : "SEQT"))
                    throw new InvalidDataException("谱面块头无效。");
                int h = p + offset;
                int headerLength = Bin.Int(data, h + 12), n = Bin.Int(data, h + 16);
                int stride = modern ? Bin.Int(data, h + 28) : 16;
                if (headerLength < 32 || n < 0 || stride < (modern ? 56 : 16) ||
                    headerLength + (long)n * stride > total - offset)
                    throw new InvalidDataException("事件表超出谱面块范围。");
                int start = h + headerLength;
                var events = new Event[n];
                for (int j = 0; j < n; j++) events[j] = new Event(Slice(data, start + j * stride, stride));
                int tail = start + n * stride;
                blocks[i] = new SequenceBlock(Slice(data, p, start - p), offset, events,
                    Slice(data, tail, p + total - tail), modern);
                p += total;
            }
            return new Sequence(modern, header, blocks, Slice(data, p, data.Length - p));
        }

        public byte[] Encode()
        {
            using (var stream = new MemoryStream())
            {
                stream.Write(Header, 0, Header.Length);
                int originalLength = Header.Length + Footer.Length;
                foreach (var block in Blocks)
                {
                    var prefix = (byte[])block.Prefix.Clone();
                    originalLength += prefix.Length + block.Original.Length * block.Stride + block.Suffix.Length;
                    if (block.Events.Length != block.Original.Length)
                    {
                        Write(prefix, 0, (uint)(prefix.Length + block.Events.Length * block.Stride + block.Suffix.Length));
                        Write(prefix, block.HeaderOffset + 16, (uint)block.Events.Length);
                    }
                    stream.Write(prefix, 0, prefix.Length);
                    foreach (var e in block.Events) stream.Write(e.Bytes, 0, e.Bytes.Length);
                    stream.Write(block.Suffix, 0, block.Suffix.Length);
                }
                stream.Write(Footer, 0, Footer.Length);
                var data = stream.ToArray();
                if (data.Length != originalLength)
                {
                    long size = (long)Bin.UInt(Header, 12) + data.Length - originalLength;
                    if (size < 0 || size > UInt32.MaxValue) throw new InvalidDataException("谱面文件长度无效。");
                    Write(data, 12, (uint)size);
                }
                return data;
            }
        }

        public int[] DifficultyParts()
        {
            if (!Modern) return new int[0];
            var charts = Blocks.Where(b => b.Editable).ToArray();
            if (charts.Length == 0)
            {
                var timing = TimingBlock;
                if (timing == null) return new int[0];
                return timing.Prefix[timing.HeaderOffset + 20] == 0 ? new[] { 0 } : new[] { 1, 2 };
            }
            bool drums = charts.Any(b => !b.Strings), strings = charts.Any(b => b.Strings);
            return drums && strings ? new[] { 0, 1, 2 } : drums ? new[] { 0 } : new[] { 1, 2 };
        }

        public int[] AvailableLevels(int part)
        {
            return Enumerable.Range(0, SequenceBlock.DifficultyNames.Length)
                .Where(level => !Blocks.Any(b => b.Kind == 0 && b.Part == part && b.Level == level)).ToArray();
        }

        public Sequence AddDifficulty(int part, int level, SequenceBlock current, bool copy)
        {
            if (!DifficultyParts().Contains(part)) throw new InvalidDataException("此文件不支持该乐器的难度。");
            if (!AvailableLevels(part).Contains(level)) throw new InvalidDataException("此难度无法新增或已存在。");
            var samePart = current != null && current.Editable && current.Part == part && Blocks.Contains(current) ? current : null;
            if (copy && samePart == null) throw new InvalidDataException("请选择同一乐器的源谱面。");

            var template = samePart ?? Blocks.FirstOrDefault(b => b.Editable && b.Part == part)
                ?? Blocks.FirstOrDefault(b => b.Editable) ?? TimingBlock;
            IEnumerable<Event> events = template.Events;
            if (template.Kind == 1) events = FirstChartEvents(template);
            else if (!copy) events = events.Where(e => !template.IsNote(e));

            var cloned = events.Select(e => new Event((byte[])e.Bytes.Clone())).ToArray();
            var prefix = (byte[])template.Prefix.Clone();
            var suffix = (byte[])template.Suffix.Clone();
            int size = checked(prefix.Length + cloned.Length * template.Stride + suffix.Length);
            Write(prefix, 0, (uint)size);
            Write(prefix, template.HeaderOffset + 16, (uint)cloned.Length);
            prefix[template.HeaderOffset + 21] = 0;
            prefix[template.HeaderOffset + 22] = (byte)level;
            prefix[template.HeaderOffset + 23] = (byte)part;
            var chart = new SequenceBlock(prefix, template.HeaderOffset, cloned, suffix, true) { XgWailing = template.XgWailing };
            var header = (byte[])Header.Clone();
            Write(header, 12, checked(Bin.UInt(header, 12) + (uint)size));
            Write(header, 24, (uint)(Blocks.Length + 1));
            return new Sequence(true, header, Blocks.Concat(new[] { chart }).ToArray(), Footer);
        }

        static Event[] FirstChartEvents(SequenceBlock timing)
        {
            var start = timing.Events.FirstOrDefault(e => timing.Type(e) == 14);
            var end = timing.Events.LastOrDefault(e => timing.Type(e) == 15);
            if (start == null || end == null || end.Tick <= start.Tick)
                throw new InvalidDataException("节拍区缺少有效的起点或终点。");
            return new[] { start, PlayBound(timing, start, 7), PlayBound(timing, end, 8), end };
        }

        static Event PlayBound(SequenceBlock timing, Event limit, int type)
        {
            var existing = timing.Events.FirstOrDefault(e => timing.Type(e) == type);
            if (existing != null) return existing;
            var bytes = new byte[timing.Stride];
            Write(bytes, 0, limit.Tick);
            bytes[4] = (byte)type;
            Write(bytes, 16, Bin.UInt(limit.Bytes, 16));
            return new Event(bytes);
        }

        static byte[] Slice(byte[] source, int start, int length)
        {
            var result = new byte[length];
            Buffer.BlockCopy(source, start, result, 0, length);
            return result;
        }
        public static void Write(byte[] bytes, int offset, uint value) { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, offset, 4); }
        public static void WriteShort(byte[] bytes, int offset, uint value) { Buffer.BlockCopy(BitConverter.GetBytes((ushort)value), 0, bytes, offset, 2); }
        static void Magic(byte[] bytes, int offset, string text) { Encoding.ASCII.GetBytes(text, 0, text.Length, bytes, offset); }

        internal static Event TimingEvent(bool modern, uint tick, uint beat, int type)
        {
            var bytes = new byte[modern ? 64 : 16];
            Write(bytes, 0, tick);
            bytes[modern ? 4 : 5] = (byte)type;
            if (modern) Write(bytes, 16, beat);
            return new Event(bytes);
        }

        internal static SequenceBlock NewBlock(bool modern, bool strings, int kind, int instrument, int level, Event[] events)
        {
            int stride = modern ? 64 : 16;
            var prefix = new byte[48];
            Write(prefix, 0, (uint)(48 + stride * events.Length));
            Write(prefix, 4, 16);
            Magic(prefix, 16, modern ? "SQ3T" : "SEQT");
            prefix[22] = modern ? (byte)3 : (byte)2;
            prefix[26] = modern ? (byte)3 : (byte)1;
            Write(prefix, 28, 32);
            Write(prefix, 32, (uint)events.Length);
            if (modern && strings) prefix[36] = 1;
            prefix[37] = (byte)kind;
            prefix[38] = (byte)level;
            prefix[39] = (byte)instrument;
            if (modern) { WriteShort(prefix, 40, 300); WriteShort(prefix, 42, 480); Write(prefix, 44, 64); }
            return new SequenceBlock(prefix, 16, events, new byte[0], modern);
        }

        static Sequence NewFile(bool modern, uint musicId, SequenceBlock[] blocks)
        {
            var header = new byte[32];
            Magic(header, 0, "SEQP");
            header[4] = modern ? (byte)1 : (byte)0;
            header[6] = modern ? (byte)1 : (byte)2;
            header[10] = modern ? (byte)3 : (byte)1;
            if (modern) { Write(header, 16, 32); Write(header, 28, 0x12345678); }
            Write(header, 20, musicId);
            Write(header, 24, (uint)blocks.Length);
            Write(header, 12, (uint)(header.Length + blocks.Sum(b => b.Prefix.Length + b.Events.Length * b.Stride)));
            return new Sequence(modern, header, blocks, new byte[0]);
        }

        internal static Sequence Combine(uint musicId, SequenceBlock timing, SequenceBlock[] charts)
        {
            var blocks = new[] { timing }.Concat(charts).Select(b =>
            {
                var prefix = (byte[])b.Prefix.Clone();
                Write(prefix, 0, (uint)(prefix.Length + b.Events.Length * b.Stride + b.Suffix.Length));
                Write(prefix, b.HeaderOffset + 16, (uint)b.Events.Length);
                return new SequenceBlock(prefix, b.HeaderOffset, b.Events, b.Suffix, b.Modern);
            }).ToArray();
            var sequence = NewFile(timing.Modern, musicId, blocks);
            Write(sequence.Header, 12, (uint)(sequence.Header.Length + blocks.Sum(b => b.Prefix.Length + b.Events.Length * b.Stride + b.Suffix.Length)));
            return sequence;
        }

        internal Sequence WithEditedCharts(SequenceBlock[] charts)
        {
            var edits = charts.ToDictionary(block => Tuple.Create(block.Part, block.Level));
            var blocks = new List<SequenceBlock>();
            foreach (var original in Blocks)
            {
                if (!original.Editable)
                {
                    blocks.Add(original);
                    continue;
                }
                var key = Tuple.Create(original.Part, original.Level);
                SequenceBlock edited;
                if (edits.TryGetValue(key, out edited))
                {
                    blocks.Add(edited);
                    edits.Remove(key);
                }
            }
            blocks.AddRange(edits.Values.OrderBy(block => block.Part).ThenBy(block => block.Level));
            Func<SequenceBlock, long> originalSize = block => block.Prefix.Length + block.Original.Length * (long)block.Stride + block.Suffix.Length;
            long size = (long)Bin.UInt(Header, 12) + blocks.Sum(originalSize) - Blocks.Sum(originalSize);
            var header = (byte[])Header.Clone();
            Write(header, 12, checked((uint)size));
            Write(header, 24, (uint)blocks.Count);
            return new Sequence(Modern, header, blocks.ToArray(), Footer);
        }

        internal static Sequence FromTiming(uint musicId, bool strings, Event[] timing)
        {
            return NewFile(true, musicId, new[] { NewBlock(true, strings, 1, 0, 1, timing) });
        }

        public static Sequence New(bool modern, int part, uint musicId, double bpm, int measures, bool demo, int? level = 1)
        {
            double step = 18000.0 / bpm;
            uint end = (uint)Math.Round(step * measures * 4);
            Func<uint, uint, int, Event> create = (tick, beat, type) => TimingEvent(modern, tick, beat, type);
            var start = create(0, 0, modern ? 14 : 224);
            var stop = create(end, (uint)measures * 1920, modern ? 15 : 240);
            var tempo = create(0, 0, modern ? 1 : 16);
            Write(tempo.Bytes, modern ? 52 : 8, (uint)Math.Round(60000000.0 / bpm));
            var meter = create(0, 0, modern ? 2 : 32);
            meter.Bytes[modern ? 52 : 12] = 4;
            meter.Bytes[modern ? 53 : 13] = 2;
            var timing = new List<Event> { start, tempo, meter, create(0, 0, modern ? 3 : 48) };
            for (int i = 0; i < measures * 4; i++)
                timing.Add(create((uint)Math.Round(i * step), (uint)i * 480,
                    (i % 4 == 0) ? (modern ? 5 : 80) : (modern ? 6 : 96)));
            timing.Add(create(end, (uint)measures * 1920, modern ? 4 : 64));
            timing.Add(stop);
            var timingBlock = NewBlock(modern, part != 0, 1, 0, 1, timing.ToArray());
            var chart = !level.HasValue ? null : NewBlock(modern, part != 0, 0, part, demo ? 3 : level.Value, new[] { start, create(0, 0, modern ? 7 : 112),
                create(end, (uint)measures * 1920, modern ? 8 : 128), stop });
            var sequence = NewFile(modern, musicId, chart == null ? new[] { timingBlock } : new[] { timingBlock, chart });
            if (demo && chart != null)
            {
                int[] pattern = { 1, 2, 4, 8, 3, 0, 16, 12, 2, 6, 8, 1, 9, 16, 4, 0 };
                var grid = new BeatGrid(sequence, chart);
                for (int i = 0; i < measures * 8 - 1; i++)
                {
                    int lane = pattern[i % pattern.Length];
                    uint tick = grid.Snap((i + 1) * step / 2, 2);
                    uint hold = i % 7 == 4 ? (uint)Math.Round(step * 0.85) : 0;
                    chart.Events = chart.Replace(null, chart.Edit(null, tick, lane, i % 16 == 11,
                        (uint)(i % 12 + 1), 110, hold == 0 ? 55u : hold, hold,
                        i % 16 == 9 ? WailDirection.Up : WailDirection.None, grid));
                }
            }
            return Read(sequence.Encode());
        }
    }
}
