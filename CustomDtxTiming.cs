using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomDtxTiming
    {
        sealed class Source
        {
            internal Document Document;
            internal SequenceBlock Timing;
        }

        internal static bool Equivalent(SequenceBlock first, SequenceBlock second)
        {
            return first != null && second != null && first.Rate == second.Rate && first.BeatDivision == second.BeatDivision &&
                MusicalTiming(first, Math.Min(first.End, second.End)).SequenceEqual(MusicalTiming(second, Math.Min(first.End, second.End)));
        }

        static IEnumerable<string> MusicalTiming(SequenceBlock block, uint end)
        {
            return block.Events.Where(e => e.Tick < end && (block.Type(e) == 1 || block.Type(e) == 2 || block.Type(e) == 5 || block.Type(e) == 6))
                .Select(e => Convert.ToBase64String(e.Bytes.Take(56).ToArray()));
        }

        internal static bool Align(Document[] documents, Document preferred = null)
        {
            if (documents == null || documents.Length == 0) throw new InvalidDataException("缺少 DTX 谱面。");
            var sources = documents.Distinct().Select(document => new Source { Document = document,
                Timing = document.Sequence.Blocks.FirstOrDefault(block => block.Kind == 1) }).ToArray();
            if (sources.Any(source => !source.Document.Sequence.Modern || source.Timing == null))
                throw new InvalidDataException("DTX 合并需要 SQ3 共享节拍。");
            foreach (var family in sources.Where(source => source.Document != preferred).SelectMany(source =>
                source.Document.Sequence.Blocks.Where(block => block.Editable).Select(block => new { block.Part, source.Timing })).GroupBy(item => item.Part))
            {
                var timings = family.Select(item => item.Timing).Distinct().OrderByDescending(timing => timing.End).ToArray();
                if (timings.Skip(1).Any(timing => !Equivalent(timings[0], timing)))
                    throw new InvalidDataException(CustomPackage.Parts[family.Key] + " 各难度的 BPM 或小节网格不同，无法合并共享节拍。");
            }
            uint end = sources.SelectMany(source => source.Document.Sequence.Blocks.Where(block => block.Editable)).Select(block => block.End).DefaultIfEmpty(0u).Max();
            var preferredTiming = preferred == null ? null : preferred.Sequence.Blocks.FirstOrDefault(block => block.Kind == 1);
            var ordered = sources.OrderBy(source => source.Document.Sequence.Blocks.Where(block => block.Editable)
                .Select(block => block.Part).DefaultIfEmpty(3).Min()).ToArray();
            var selected = ordered[0].Timing.End >= end ? ordered[0].Timing : ordered.OrderByDescending(source => source.Timing.End).First().Timing;
            var master = preferredTiming != null ? ExtendPreferred(preferred, preferredTiming, end) : selected;
            if (sources.SelectMany(source => source.Document.Sequence.Blocks.Where(block => block.Editable))
                .Any(block => block.Rate != master.Rate || block.BeatDivision != master.BeatDivision) ||
                sources.Any(source => source.Timing.Rate != master.Rate || source.Timing.BeatDivision != master.BeatDivision))
                throw new InvalidDataException("DTX 合并的时间精度不同，无法在保留绝对时间的情况下合并。");
            bool remapped = false;
            foreach (var source in sources)
            {
                bool map = source.Document != preferred && !Equivalent(master, source.Timing);
                var charts = source.Document.Sequence.Blocks.Where(block => block.Editable).ToArray();
                if (map)
                {
                    remapped = true;
                    var target = Sequence.Combine(source.Document.Sequence.MusicId, master, charts);
                    charts = charts.Select(chart => Remap(chart, new BeatGrid(target, chart))).ToArray();
                }
                if (source.Document == preferred && !map && Object.ReferenceEquals(master, source.Timing)) continue;
                source.Document.Sequence = Sequence.Combine(source.Document.Sequence.MusicId, master, charts);
                for (int i = 0; i < charts.Length; i++) source.Document.Sequence.Blocks[i + 1].XgWailing = charts[i].XgWailing;
            }
            return remapped;
        }

        static SequenceBlock ExtendPreferred(Document preferred, SequenceBlock timing, uint end)
        {
            if (timing.End >= end) return timing;
            var chart = preferred.Sequence.Blocks.FirstOrDefault(block => block.Editable) ?? timing;
            var grid = new BeatGrid(preferred.Sequence, chart);
            var last = grid.Marks.Last();
            double beatStep = grid.Marks.Length < 2 ? 1 : last.Beat - grid.Marks[grid.Marks.Length - 2].Beat;
            var tempo = timing.Events.LastOrDefault(e => timing.Type(e) == 1 && Bin.UInt(e.Bytes, 52) != 0 && e.Tick <= timing.End);
            double step = tempo == null ? grid.Span(grid.Marks.Length - 1) : timing.Rate * Bin.UInt(tempo.Bytes, 52) * beatStep / 1000000.0;
            if (step <= 0 || beatStep <= 0) throw new InvalidDataException("当前项目的末尾节拍无法延长。");
            var meter = timing.Events.LastOrDefault(e => timing.Type(e) == 2 && e.Tick <= timing.End);
            double beatsPerBar = meter == null ? 4 : meter.Bytes[52] * 4.0 / Math.Pow(2, meter.Bytes[53]);
            if (beatsPerBar <= 0) throw new InvalidDataException("当前项目的末尾拍号无效。");
            double lastBar = grid.Marks.Where(mark => mark.Bar).Select(mark => mark.Beat).DefaultIfEmpty(0).Last();
            var events = timing.Events.Select(original =>
            {
                if (original.Tick != timing.End || (timing.Type(original) != 4 && timing.Type(original) != 15 && timing.Type(original) != 8)) return original;
                var bytes = (byte[])original.Bytes.Clone();
                Sequence.Write(bytes, 0, end);
                Sequence.Write(bytes, 16, (uint)Math.Round((last.Beat + (end - last.Tick) / step * beatStep) * timing.BeatDivision));
                return new Event(bytes);
            }).ToList();
            int count = 0;
            for (double tick = last.Tick + step, beat = last.Beat + beatStep; tick < end; tick += step, beat += beatStep)
            {
                if (++count > 50000) throw new InvalidDataException("追加谱面的节拍范围过长。");
                double bars = (beat - lastBar) / beatsPerBar;
                events.Add(Sequence.TimingEvent(true, (uint)Math.Round(tick), (uint)Math.Round(beat * timing.BeatDivision),
                    Math.Abs(bars - Math.Round(bars)) < 0.000001 ? 5 : 6));
            }
            return new SequenceBlock(timing.Prefix, timing.HeaderOffset, events.OrderBy(e => e.Tick).ThenBy(e => timing.Type(e) == 15 ? 1 : 0).ToArray(),
                timing.Suffix, true);
        }

        static SequenceBlock Remap(SequenceBlock chart, BeatGrid target)
        {
            var events = chart.Events.Select(original =>
            {
                var bytes = (byte[])original.Bytes.Clone();
                uint beat = target.Position(original.Tick);
                Sequence.Write(bytes, 16, beat);
                if (chart.IsNote(original))
                {
                    uint length = chart.Length(original);
                    Sequence.Write(bytes, 20, length == 0 ? (chart.Strings ? 0u : 80u) : Math.Max(beat, target.Position(original.Tick + (double)length)) - beat);
                    // HOLD (offset 8) and sound duration (offset 36) are absolute tick lengths.
                }
                return new Event(bytes);
            }).ToArray();
            return new SequenceBlock(chart.Prefix, chart.HeaderOffset, events, chart.Suffix, true) { XgWailing = chart.XgWailing };
        }
    }
}
