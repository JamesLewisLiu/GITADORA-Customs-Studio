using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GfdmChartEditor
{
    // The former drum-only policy is now shared by every DTX instrument.
    static class CustomDrumVolume
    {
        internal sealed class Report
        {
            public string policy = "m32-squared-volume-v1";
            public int maximum_level = 127;
            public bool track_multipliers_applied = false;
            public int converted_notes, changed_notes, limited_notes;
        }

        internal static string Slot(SequenceBlock chart)
        { return chart.Part.ToString(CultureInfo.InvariantCulture) + ":" + chart.Level.ToString(CultureInfo.InvariantCulture); }

        internal static string[] DtxSlots(CustomProject project) { return DtxSlots(project.Settings, project.Document); }

        internal static string[] DtxSlots(ProjectSettings settings, Document document)
        {
            return settings.DtxSlots ?? (!settings.EditMode && settings.Charts.Length != 0
                ? document.Sequence.Blocks.Where(chart => chart.Editable).Select(Slot).ToArray() : new string[0]);
        }

        internal static byte Scale(byte value, double percent)
        {
            if (Double.IsNaN(percent) || Double.IsInfinity(percent) || percent < 0) throw new ArgumentOutOfRangeException("percent");
            return (byte)Math.Min(127, Math.Round(value * percent / 100.0, MidpointRounding.AwayFromZero));
        }

        internal static bool Legacy(CustomProject project, SequenceBlock chart)
        { return project != null && project.Settings.DtxVolumeEncoding == 0 && DtxSlots(project).Contains(Slot(chart)); }

        internal static byte NativeValue(CustomProject project, SequenceBlock chart, byte value)
        { return Legacy(project, chart) ? CustomNativeVolume.FromLinear(value / 127.0) : value; }

        internal static Sequence ForHook(CustomProject project, Sequence sequence, out Report report)
        {
            var slots = new HashSet<string>(DtxSlots(project), StringComparer.Ordinal);
            report = sequence.Blocks.Any(chart => chart.Editable && slots.Contains(Slot(chart))) ? new Report() : null;
            var output = sequence;
            if (report != null && project.Settings.DtxVolumeEncoding == 0)
            {
                output = Sequence.Read(sequence.Encode());
                var conversion = report;
                foreach (var chart in output.Blocks.Where(chart => chart.Editable && slots.Contains(Slot(chart))))
                    chart.Events = chart.Events.Select(note =>
                    {
                        if (!chart.IsNote(note)) return note;
                        byte before = chart.Volume(note), after = CustomNativeVolume.FromLinear(before / 127.0);
                        conversion.converted_notes++;
                        if (before > 127) conversion.limited_notes++;
                        if (before == after) return note;
                        var bytes = (byte[])note.Bytes.Clone();
                        bytes[chart.Modern ? 45 : 12] = after;
                        conversion.changed_notes++;
                        return new Event(bytes);
                    }).ToArray();
            }
            CustomNativeVolume.Validate(output);
            return output;
        }
    }
}
