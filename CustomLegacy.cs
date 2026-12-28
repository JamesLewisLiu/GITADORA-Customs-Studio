using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomLegacy
    {
        sealed class Chip
        {
            public uint Tick, Sound;
            public int Lane;
            public byte Volume;
            public bool Auto, Wail;
        }

        static readonly string[] Names = { "dsq0", "dsq05", "dsq1", "dsq15", "dsq2", "gsq1", "gsq15", "gsq2", "gsq3" };
        static readonly int[] Stride = { 8, 16, 8, 16, 8, 8, 16, 12, 12 };

        internal static string Detect(string path)
        {
            using (var file = File.OpenRead(path))
            using (var reader = new BinaryReader(file))
            {
                byte[] data = reader.ReadBytes(4);
                if (Bin.Is(data, 0, "DSQ1")) return "dsq2";
                if (Bin.Is(data, 0, "GSQ1")) return "gsq3";
                return null;
            }
        }

        internal static Document Read(string path, string format, int part, int level, uint id, double fallback)
        {
            int version = Array.IndexOf(Names, format.ToLowerInvariant());
            if (version < 0) throw new InvalidDataException("未知旧谱格式 " + format);
            bool drum = version <= 4;
            if (part < 0) part = drum ? 0 : 1;
            if ((part == 0) != drum || level < 0 || level > 4 || fallback < 10 || fallback > 1000 || Double.IsNaN(fallback))
                throw new InvalidDataException("旧谱乐器、难度或回退 BPM 无效。");
            byte[] bytes = File.ReadAllBytes(path);
            int size = Stride[version];
            int start = (version == 4 && Bin.Is(bytes, 0, "DSQ1")) || (version == 8 && Bin.Is(bytes, 0, "GSQ1")) ? 16 : 0;
            if (bytes.Length <= start || (bytes.Length - start) % size != 0) throw new InvalidDataException("旧谱事件没有对齐。");
            var notes = new List<Chip>();
            var measures = new SortedSet<uint> { 0 };
            var beats = new SortedSet<uint>();
            uint end = 0;
            for (int i = start; i < bytes.Length; i += size)
            {
                uint tick = version == 0 || version == 5 ? (uint)Bin.Short(bytes, i) : Bin.UInt(bytes, i);
                if (tick == UInt32.MaxValue || (tick == UInt16.MaxValue && (version == 0 || version == 5))) continue;
                if (tick > 4 * 60 * 60 * 300) throw new InvalidDataException("旧谱事件时间超出范围。");
                int command = drum ? bytes[i + 4] : version == 6 ? (int)Bin.UInt(bytes, i + 12) : Bin.Short(bytes, i + size - 2);
                if (drum)
                {
                    bool early = version <= 1;
                    if (command == (early ? 6 : 7)) measures.Add(tick);
                    else if (command == (early ? 7 : 8)) beats.Add(tick);
                    else if (command == 12 || (!early && (command == 9 || command == 10 || command == 11))) end = Math.Max(end, tick);
                    else if (command < (early ? 6 : 7))
                    {
                        bool visibility = early || version == 3;
                        notes.Add(new Chip { Tick = tick, Sound = visibility ? (uint)bytes[i + 6] : (uint)Bin.Short(bytes, i + 6),
                            Lane = command, Auto = command == 6 || (visibility && bytes[i + 7] != 0), Volume = bytes[i + 5] });
                    }
                }
                else
                {
                    int kind = command & 0xf0, lane = command & 15;
                    if (kind == 0x10) measures.Add(tick);
                    else if (kind == 0xa0) end = Math.Max(end, tick);
                    else if (kind == 0 || kind == 0x20 || kind == 0x40 || kind == 0x60)
                    {
                        uint voice = version == 5 ? (uint)Bin.Short(bytes, i + 2) : version == 8 ? (uint)Bin.Short(bytes, i + 8) : Bin.UInt(bytes, i + 4);
                        if (version == 5 && lane == 0) lane = 2;
                        if (version != 5 && (kind & 0x40) != 0) lane = 0;
                        notes.Add(new Chip { Tick = tick, Sound = voice, Lane = lane, Wail = (kind & 0x20) != 0, Auto = lane == 8, Volume = 127 });
                    }
                }
            }
            if (notes.Count == 0) throw new InvalidDataException("旧谱中没有可识别的音符。");
            uint step = (uint)Math.Round(18000.0 / fallback);
            var anchor = measures.Concat(beats).Distinct().OrderBy(t => t).ToArray();
            if (anchor.Length > 1) step = Math.Max(1, anchor[anchor.Length - 1] - anchor[anchor.Length - 2]);
            uint last = Math.Max(notes.Max(c => c.Tick), anchor.Last());
            end = Math.Max(end, anchor.Last() + step);
            while (end <= last) end += step;
            if (measures.Count == 1 && beats.Count == 0)
                for (uint at = step * 4; at < end; at += step * 4) measures.Add(at);
            measures.Add(end);
            var markers = new SortedDictionary<uint, bool>();
            var bars = measures.ToArray();
            for (int m = 0; m < bars.Length - 1; m++)
            {
                uint begin = bars[m], limit = bars[m + 1];
                markers.Add(begin, true);
                var inner = beats.GetViewBetween(begin, limit).Where(t => t > begin && t < limit).ToArray();
                if (inner.Length == 0)
                    inner = Enumerable.Range(1, 3).Select(n => begin + (limit - begin) * (uint)n / 4).Where(t => t > begin && t < limit).Distinct().ToArray();
                foreach (uint t in inner) markers.Add(t, false);
            }
            markers.Add(end, true);
            uint[] ticks = markers.Keys.ToArray();
            var timing = new List<Event> { Sequence.TimingEvent(true, 0, 0, 14), Sequence.TimingEvent(true, 0, 0, 3) };
            int meter = 0, previousInterval = 0;
            for (int i = 0; i < ticks.Length; i++)
            {
                uint tick = ticks[i], beat = (uint)i * 480;
                if (i + 1 < ticks.Length)
                {
                    int interval = checked((int)(ticks[i + 1] - tick));
                    if (previousInterval == 0 || Math.Abs(previousInterval - interval) > 1)
                    {
                        var tempo = Sequence.TimingEvent(true, tick, beat, 1);
                        Sequence.Write(tempo.Bytes, 52, (uint)Math.Round(interval * 1000000.0 / 300));
                        timing.Add(tempo);
                        previousInterval = interval;
                    }
                    int nextBar = Array.BinarySearch(bars, tick);
                    if (nextBar >= 0)
                    {
                        int count = Array.BinarySearch(ticks, bars[nextBar + 1]) - i;
                        if (count != meter)
                        {
                            var signature = Sequence.TimingEvent(true, tick, beat, 2);
                            signature.Bytes[52] = checked((byte)count);
                            signature.Bytes[53] = 2;
                            timing.Add(signature);
                            meter = count;
                        }
                    }
                }
                timing.Add(Sequence.TimingEvent(true, tick, beat, markers[tick] ? 5 : 6));
            }
            uint finish = (uint)(ticks.Length - 1) * 480;
            timing.Add(Sequence.TimingEvent(true, end, finish, 4));
            timing.Add(Sequence.TimingEvent(true, end, finish, 15));
            var sequence = Sequence.FromTiming(id, part != 0, timing.ToArray()).AddDifficulty(part, level, null, false);
            var chart = sequence.Blocks.Last();
            var grid = new BeatGrid(sequence, chart);
            chart.Events = chart.InsertNotes(notes.OrderBy(n => n.Tick).Select(n => chart.Edit(null, n.Tick, n.Lane, n.Auto, n.Sound,
                n.Volume, 0, 0, n.Wail ? WailDirection.Up : WailDirection.None, grid)));
            return new Document { Sequence = Sequence.Read(sequence.Encode()), Name = Path.GetFileNameWithoutExtension(path) + ".sq3", Source = path };
        }
    }
}
