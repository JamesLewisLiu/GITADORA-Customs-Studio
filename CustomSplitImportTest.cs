using System;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomSplitImportTest
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }

        internal static void Run(string drumZip, string stringsZip, string directory)
        {
            Timing();
            using (var drums = new DtxZip(drumZip))
            {
                var songs = drums.Songs();
                Check(songs.Length == 1 && songs[0].Length == 4 && songs[0].All(input => input.Parts.SequenceEqual(new[] { 0 })),
                    "Drum archive did not contain one four-difficulty song");
            }
            using (var strings = new DtxZip(stringsZip))
            {
                var songs = strings.Songs();
                Check(songs.Length == 1 && songs[0].Length == 8 && songs[0].SelectMany(input => input.Parts).Distinct().OrderBy(part => part)
                    .SequenceEqual(new[] { 1, 2 }), "String archive SET sections did not merge as one song");
            }
            using (var merged = new DtxZip(directory))
            {
                var songs = merged.Songs();
                Check(songs.Length == 1 && songs[0].Length == 12, "Merged folder SET sections did not merge as one song");
                var document = merged.Convert(songs[0]);
                var charts = document.Sequence.Blocks.Where(block => block.Editable).ToArray();
                Check(charts.Length == 12 && charts.GroupBy(chart => chart.Part).Count() == 3 &&
                    charts.GroupBy(chart => chart.Part).All(group => group.Select(chart => chart.Level).SequenceEqual(new[] { 1, 2, 3, 4 })),
                    "Split package lost an instrument or difficulty");
                Check(document.ImportedBacking == null && document.ImportedPartBackings.All(backing => backing != null) &&
                    !CustomDtxBacking.Equal(document.ImportedPartBackings[0], document.ImportedPartBackings[1]) &&
                    !CustomDtxBacking.Equal(document.ImportedPartBackings[1], document.ImportedPartBackings[2]),
                    "Different instrument mixes were lost or assigned to the global backing");
                foreach (var chart in charts)
                {
                    var bank = document.SoundBanks[chart.Strings ? 1 : 0];
                    Check(bank != null && chart.Events.Where(chart.IsNote).All(note => chart.Sound(note) == 0 || bank.Find(chart.Sound(note)) != null),
                        "A remapped split-package note cannot find its original keysound");
                    Check(Object.ReferenceEquals(document.ReadBacking(chart), document.ImportedPartBackings[chart.Part]),
                        "Chart playback did not select its instrument-specific backing");
                }
                Check(merged.ImportWarnings.Count > 0, "Swing-to-shared-grid mapping was not diagnosed");
                Console.WriteLine("PASS Beloved split ZIP/folder grouping, 12 difficulty slots, three instrument mixes and remapped keysound references");
            }
        }

        internal static void Timing()
        {
            var preferred = new Document { Sequence = Sequence.New(true, 0, 123, 120, 2, false) };
            var strings = new Document { Sequence = Sequence.New(true, 1, 123, 150, 6, false) };
            var drumChart = preferred.Sequence.Blocks.Single(block => block.Editable);
            var stringChart = strings.Sequence.Blocks.Single(block => block.Editable);
            drumChart.Events = drumChart.Replace(null, drumChart.Edit(null, 300, 1, false, 7, 103, 90, 0,
                WailDirection.None, new BeatGrid(preferred.Sequence, drumChart)));
            stringChart.Events = stringChart.Replace(null, stringChart.Edit(null, 900, 3, false, 41, 97, 90, 180,
                WailDirection.Down, new BeatGrid(strings.Sequence, stringChart)));
            byte[] kept = drumChart.Events.SelectMany(note => note.Bytes).ToArray();
            var original = stringChart.Events.Single(stringChart.IsNote);
            uint[] timestamps = stringChart.Events.Select(note => note.Tick).ToArray();
            bool changed = CustomDtxTiming.Align(new[] { preferred, strings }, preferred);
            var updatedDrums = preferred.Sequence.Blocks.Single(block => block.Editable);
            var updatedStrings = strings.Sequence.Blocks.Single(block => block.Editable);
            var updated = updatedStrings.Events.Single(updatedStrings.IsNote);
            Check(changed && kept.SequenceEqual(updatedDrums.Events.SelectMany(note => note.Bytes)) &&
                timestamps.SequenceEqual(updatedStrings.Events.Select(note => note.Tick)), "Timing alignment changed existing edits or absolute timestamps");
            Check(preferred.Sequence.Blocks.Single(block => block.Kind == 1).End >= updatedStrings.End &&
                CustomDtxTiming.Equivalent(preferred.Sequence.Blocks[0], strings.Sequence.Blocks[0]), "Preferred timing was not extended and shared");
            Check(Enumerable.Range(0, original.Bytes.Length).Where(index => index < 16 || index >= 24)
                .All(index => original.Bytes[index] == updated.Bytes[index]), "Timing alignment changed HOLD, sound, volume, lane or Wailing");
            var grid = new BeatGrid(strings.Sequence, updatedStrings);
            Check(Bin.UInt(updated.Bytes, 16) == grid.Position(updated.Tick) && Bin.UInt(updated.Bytes, 20) ==
                grid.Position(updated.Tick + (double)updatedStrings.Length(updated)) - grid.Position(updated.Tick), "Beat or duration cache was not remapped");
            bool rejected = false;
            try
            {
                CustomDtxTiming.Align(new[] { new Document { Sequence = Sequence.New(true, 1, 123, 120, 4, false) },
                    new Document { Sequence = Sequence.New(true, 1, 123, 150, 4, false) } });
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Different timing among one instrument's difficulties was silently merged");
            var guitar = new Document { Sequence = Sequence.New(true, 1, 123, 150, 5, false) };
            var bass = new Document { Sequence = Sequence.New(true, 2, 123, 120, 4, false) };
            var guitarTiming = guitar.Sequence.Blocks.Single(block => block.Kind == 1);
            CustomDtxTiming.Align(new[] { bass, guitar });
            Check(CustomDtxTiming.Equivalent(guitarTiming, guitar.Sequence.Blocks[0]) &&
                CustomDtxTiming.Equivalent(guitarTiming, bass.Sequence.Blocks[0]), "String-only imports did not prefer the guitar timing");
            Console.WriteLine("PASS shared timing maps beat caches while preserving absolute ticks, HOLD and existing edits, with same-part conflict rejection");
        }
    }
}
