using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomVas
    {
        static readonly int[] Positive = { 0, 60, 115, 98, 122 };
        static readonly int[] Negative = { 0, 0, -52, -55, -60 };

        internal static void Extract(string input, string folder, string fre, bool strings, bool vas2)
        {
            byte[] bytes = File.ReadAllBytes(input);
            if (bytes.Length < 28) throw new InvalidDataException("VAS 文件头不完整。");
            int count = Bin.Int(bytes, 0);
            if (count <= 0 || count > UInt16.MaxValue || 4L + count * 24L > bytes.Length) throw new InvalidDataException("VAS 目录超出范围。");
            var rows = new List<object>();
            var waves = new Dictionary<string, Pcm>();
            int round = 0;
            var seen = new HashSet<int>();
            for (int i = 0; i < count; i++)
            {
                int record = 4 + i * 12;
                long metadataCandidate = 4L + count * 12L + Bin.UInt(bytes, record);
                long start = 4 + count * 24L + Bin.UInt(bytes, record + 4);
                int size = Bin.Int(bytes, record + 8);
                if (metadataCandidate + 12 > 4L + count * 24L || start > bytes.Length || size < 0 || size > bytes.Length - start)
                    throw new InvalidDataException("VAS 音色条目超出范围。");
                int metadata = (int)metadataCandidate;
                int root = bytes[metadata + 3], key = bytes[metadata + 4], fine = bytes[metadata + 5];
                int rawPitch = Math.Max(1, Math.Min(0x3fff, (int)Math.Round(4096 * Math.Pow(2, (key - root + fine / 128.0) / 12.0))));
                int rate = (44100 * rawPitch) >> 12;
                int id = i;
                if (strings && vas2)
                {
                    if (!seen.Add(key) && key == 0x24) round++;
                    id = (round << 12) | (((root - 0x30) / 16 & 15) << 8) | key;
                }
                string name = id.ToString("X4") + ".wav";
                if (size == 0) continue;
                waves.Add(name, Decode(bytes, (int)start, size, rate));
                rows.Add(new { id = id, file = name, rate = rate, root = root, key = key, pan = bytes[metadata + 2], volume = bytes[metadata + 1] });
            }
            int[] defaults = null;
            if (fre != null)
            {
                byte[] data = File.ReadAllBytes(fre);
                int offset = 0;
                if (data.Length != 12)
                {
                    string stem = Path.GetFileNameWithoutExtension(input);
                    offset = -1;
                    for (int p = 0; p + 24 <= data.Length; p += 24)
                        if (Bin.Name(data, p, 12).Equals(stem, StringComparison.OrdinalIgnoreCase)) { offset = p + 12; break; }
                    if (offset < 0) throw new InvalidDataException("FRE 缺少此 VAS 的默认音色配置。");
                }
                defaults = Enumerable.Range(0, 6).Select(i => Bin.Short(data, offset + i * 2)).ToArray();
            }
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException("请使用空的音色输出目录。");
            Directory.CreateDirectory(folder);
            foreach (var wave in waves) wave.Value.WriteWave(Path.Combine(folder, wave.Key));
            Editor.WriteFileAtomically(Path.Combine(folder, "samples.json"), CustomPackage.JsonBytes(new { defaults = defaults, samples = rows }));
        }

        static Pcm Decode(byte[] data, int offset, int size, int rate)
        {
            if (size % 16 != 0) throw new InvalidDataException("VAS 声音未按 PlayStation ADPCM 帧对齐。");
            var samples = new short[size / 16 * 28];
            int a = 0, b = 0, outAt = 0;
            for (int p = offset; p < offset + size; p += 16)
            {
                int shift = data[p] & 15, filter = data[p] >> 4;
                if (filter >= Positive.Length || shift > 12) throw new InvalidDataException("VAS 样本使用不支持的预测参数。");
                for (int i = 0; i < 28; i++)
                {
                    int value = (data[p + 2 + i / 2] >> ((i & 1) * 4)) & 15;
                    value = (value >= 8 ? value - 16 : value) << 12;
                    int sample = (value >> shift) + ((a * Positive[filter] + b * Negative[filter] + 32) >> 6);
                    b = a;
                    a = Math.Max(Int16.MinValue, Math.Min(Int16.MaxValue, sample));
                    samples[outAt++] = (short)a;
                }
            }
            return new Pcm(samples, rate, 1);
        }
    }
}
