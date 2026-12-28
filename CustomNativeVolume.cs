using System;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    // M32-007 uses a squared gain curve and maps legacy VA3 levels before playback.
    static class CustomNativeVolume
    {
        internal const int CurrentEncoding = 1, Maximum = 127;
        static readonly int[] LegacyLevels = {
            0,14,21,28,33,37,41,44,47,50,53,55,57,59,61,63,65,66,67,68,69,70,71,71,72,72,73,73,74,74,75,75,
            76,76,77,77,78,78,79,79,80,80,81,81,82,82,82,83,83,83,84,84,84,85,85,85,86,86,86,87,87,87,88,88,
            88,88,89,89,89,89,90,90,90,90,91,91,91,91,92,92,92,92,92,93,93,93,93,93,94,94,94,94,95,95,95,95,
            95,96,96,96,96,96,97,97,97,97,97,97,98,98,98,98,98,98,98,98,99,99,99,99,99,99,99,99,100,100,100,100
        };

        internal static byte FromLinear(double amplitude)
        {
            if (Double.IsNaN(amplitude) || Double.IsInfinity(amplitude) || amplitude < 0)
                throw new ArgumentOutOfRangeException("amplitude");
            return (byte)Math.Round(Maximum * Math.Sqrt(Math.Min(1, amplitude)), MidpointRounding.AwayFromZero);
        }

        internal static byte FromPercent(decimal percent)
        {
            if (percent < 0 || percent > 100) throw new ArgumentOutOfRangeException("percent");
            return FromLinear((double)(percent / 100));
        }

        internal static double Amplitude(int level)
        {
            double value = Math.Max(0, Math.Min(Maximum, level)) / (double)Maximum;
            return value * value;
        }

        internal static bool LegacyBank(byte[] bytes)
        { return bytes != null && bytes.Length >= 84 && bytes[4] == 1 && bytes[5] == 0 && bytes[6] == 0 && bytes[7] <= 1; }

        internal static int BankLevel(byte[] bytes, int rawLevel)
        {
            int level = Math.Max(0, Math.Min(Maximum, rawLevel));
            return LegacyBank(bytes) ? LegacyLevels[level] : level;
        }

        internal static double BankAmplitude(byte[] bytes, int rawLevel)
        { return Amplitude(BankLevel(bytes, rawLevel)); }

        internal static byte[] ModernizeBank(byte[] bytes)
        {
            if (!LegacyBank(bytes)) return bytes;
            int count = Bin.Int(bytes, 8), directory = Bin.Int(bytes, 20), payload = Bin.Int(bytes, 24);
            if (count < 0 || directory < 84 || directory + count * 64L > payload || payload > bytes.Length)
                throw new InvalidDataException("旧版本 VA3 的音色目录损坏。");
            var output = (byte[])bytes.Clone();
            for (int i = 0; i < count; i++)
            {
                int record = directory + i * 64;
                uint size = Bin.UInt(bytes, record + 4), first = Bin.UInt(bytes, record + 16), last = Bin.UInt(bytes, record + 20);
                if (first == 0 && (last == size || (ulong)last == (ulong)size + 32 || (ulong)last == 4UL * size)) last = 0;
                if (bytes[7] == 0)
                {
                    if (first >= 32) first -= 32;
                    if (last >= 32) last -= 32;
                }
                last = Math.Min(last, size);
                // A real full-payload loop must not serialize as the loader's no-loop sentinel (0,size).
                // size+1 survives the sentinel check and is then clamped back to size by the native loader.
                if (first == 0 && last == size && size != 0)
                {
                    if (size == UInt32.MaxValue) throw new InvalidDataException("旧版本 VA3 循环长度无法规范化。");
                    last = size + 1;
                }
                Sequence.Write(output, record + 16, first);
                Sequence.Write(output, record + 20, last);
                output[record + 24] = (byte)BankLevel(bytes, bytes[record + 24]);
            }
            // Keep GDXG/GDXH, aliases, pan, record flags and the complete PCM payload.
            // Header byte 81 can be part of a GDXG alias; it is deliberately preserved.
            output[7] = 2;
            return output;
        }

        internal static void Validate(Sequence sequence)
        {
            foreach (var chart in sequence.Blocks.Where(block => block.Modern && block.Editable))
                if (chart.Events.Where(chart.IsNote).Any(note => chart.Volume(note) > Maximum))
                    throw new InvalidDataException(chart.Label + " 含超过 127 的音符音量。游戏音量表仅有 0–127，请先修正音量再导出。");
        }

        internal static string Upgrade(ProjectSettings settings, Document document)
        {
            if (settings.DtxVolumeEncoding == CurrentEncoding) return null;
            if (settings.DtxVolumeEncoding != 0) throw new InvalidDataException("不支持的 DTX 音量编码版本。");
            var slots = CustomDrumVolume.DtxSlots(settings, document);
            if (slots.Length == 0) return null;
            int count = 0, limited = 0;
            foreach (var chart in document.Sequence.Blocks.Where(block => block.Editable && slots.Contains(CustomDrumVolume.Slot(block))))
            {
                chart.Events = chart.Events.Select(note =>
                {
                    if (!chart.IsNote(note)) return note;
                    byte before = chart.Volume(note), after = FromLinear(before / 127.0);
                    count++;
                    if (before > Maximum) limited++;
                    if (before == after) return note;
                    var bytes = (byte[])note.Bytes.Clone();
                    bytes[chart.Modern ? 45 : 12] = after;
                    return new Event(bytes);
                }).ToArray();
            }
            foreach (var diagnostic in settings.Diagnostics.Where(item => item.Part >= 0 && !item.BankVolume.HasValue))
                diagnostic.Volume = FromLinear(diagnostic.Volume / 127.0);
            settings.DtxVolumeEncoding = CurrentEncoding;
            return "已按原生平方曲线升级旧 DTX 项目的 " + count + " 个音符音量，保存后保留此版本。" +
                (limited == 0 ? "" : Environment.NewLine + limited + " 个旧值超出可表示范围，已限制为 127。");
        }
    }
}
