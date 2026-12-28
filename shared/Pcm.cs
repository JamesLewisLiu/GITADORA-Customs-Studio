using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GfdmAudio
{
    static class Bin
    {
        static readonly Encoding Japanese = Encoding.GetEncoding(932);
        public static int Int(byte[] b, int i) { return BitConverter.ToInt32(b, i); }
        public static uint UInt(byte[] b, int i) { return BitConverter.ToUInt32(b, i); }
        public static int Short(byte[] b, int i) { return BitConverter.ToUInt16(b, i); }
        public static int Big(byte[] b, int i)
        {
            return (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];
        }
        public static string Name(byte[] b, int i, int length)
        {
            int end = Array.IndexOf(b, (byte)0, i, length);
            return Japanese.GetString(b, i, end < 0 ? length : end - i).Trim();
        }
        public static bool Is(byte[] b, int i, string magic)
        {
            if (i < 0 || i > b.Length - magic.Length)
                return false;
            for (int c = 0; c < magic.Length; c++)
                if (b[i + c] != magic[c])
                    return false;
            return true;
        }
    }

    sealed class Pcm
    {
        public readonly short[] Samples;
        public readonly int Rate, Channels;
        public string Detail;
        public int Frames { get { return Samples.Length / Channels; } }

        public Pcm(short[] samples, int rate, int channels)
        {
            Samples = samples;
            Rate = rate;
            Channels = channels;
        }

        public static string WaveFileName(string title, string part, int wrongPickChance)
        {
            string name = String.IsNullOrWhiteSpace(title) ? "GFDM" : title.Trim();
            if (!String.IsNullOrEmpty(part)) name += "_" + part;
            if (wrongPickChance > 0) name += "_mispick" + wrongPickChance + "%";
            char[] invalid = Path.GetInvalidFileNameChars();
            name = new string(name.Select(character => invalid.Contains(character) ? '_' : character).ToArray()).TrimEnd(' ', '.');
            if (Regex.IsMatch(name, @"^(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase))
                name = "_" + name;
            return name + ".wav";
        }

        public void WriteWave(string path)
        {
            int byteCount = checked(Samples.Length * sizeof(short));
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(byteCount + 36);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)Channels);
                writer.Write(Rate);
                writer.Write(Rate * Channels * 2);
                writer.Write((short)(Channels * 2));
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(byteCount);
                var buffer = new byte[Math.Min(65536, byteCount)];
                int offset = 0;
                while (offset < byteCount)
                {
                    int count = Math.Min(buffer.Length, byteCount - offset);
                    Buffer.BlockCopy(Samples, offset, buffer, 0, count);
                    writer.Write(buffer, 0, count);
                    offset += count;
                }
            }
        }
    }

    static class Adpcm
    {
        static readonly int[] Steps = {
            256, 272, 304, 336, 368, 400, 448, 496, 544, 592, 656, 720, 800,
            880, 960, 1056, 1168, 1280, 1408, 1552, 1712, 1888, 2080, 2288,
            2512, 2768, 3040, 3344, 3680, 4048, 4464, 4912, 5392, 5936, 6528,
            7184, 7904, 8704, 9568, 10528, 11584, 12736, 14016, 15408, 16960,
            18656, 20512, 22576, 24832
        };
        static readonly int[] Adjustments = { -1, -1, -1, -1, 2, 4, 6, 8 };

        struct State
        {
            int index, sample;

            public short Decode(int nibble)
            {
                int step = Steps[index];
                // Every step in this codec is divisible by eight.
                int delta = (step >> 3) + (nibble & 7) * (step >> 2);
                index = Math.Max(0, Math.Min(48, index + Adjustments[nibble & 7]));
                sample += (nibble & 8) == 0 ? delta : -delta;
                sample = Math.Max(-32767, Math.Min(32767, sample));
                return (short)sample;
            }

            public int Encode(short target)
            {
                int sign = target < sample ? 8 : 0;
                int distance = Math.Abs(target - sample);
                int spacing = Steps[index] >> 2;
                int half = spacing >> 1;
                // Candidate deltas are half a step apart from their decision boundaries.
                // At a midpoint the original encoder chose the lower code.
                int magnitude = Math.Min(7, (distance - 1) / spacing);
                int headroom = sign == 0 ? 32767 - sample : 32767 + sample;
                if (headroom < 7 * spacing + half)
                {
                    // Saturated codes all decode to the same sample. Compare the first
                    // one to its unclipped predecessor, retaining the same tie break.
                    int firstClipped = (headroom + half - 1) / spacing;
                    int previous = firstClipped * spacing - half;
                    if (firstClipped == 0 || 2 * distance > previous + headroom)
                        magnitude = firstClipped;
                }
                int code = sign | magnitude;
                Decode(code);
                return code;
            }
        }

        public static Pcm Decode(byte[] bytes, int offset, int count, int rate, int channels)
        {
            if (offset < 0 || count <= 0 || count > bytes.Length - offset ||
                (channels != 1 && channels != 2) || (rate < 8000 || rate > 192000))
                throw new InvalidDataException("ADPCM 格式或数据范围错误。");
            var output = new short[checked(count * 2)];
            var left = new State();
            var right = new State();
            for (int i = 0; i < count; i++)
            {
                int nibblePair = bytes[offset + i];
                output[i * 2] = left.Decode(nibblePair >> 4);
                output[i * 2 + 1] = channels == 1 ? left.Decode(nibblePair & 15) : right.Decode(nibblePair & 15);
            }
            return new Pcm(output, rate, channels);
        }

        public static Pcm ReadBgm(byte[] data)
        {
            if (data.Length < 32 || !Bin.Is(data, 0, "BMP") || Bin.Short(data, 18) != 16)
                throw new InvalidDataException("无法识别 BGM 头。");
            return Decode(data, 32, Bin.Big(data, 4), Bin.Big(data, 20), Bin.Short(data, 16));
        }

        public static byte[] Encode(Pcm pcm)
        {
            return EncodeWithPrefix(pcm, 0);
        }

        internal static byte[] EncodeWithPrefix(Pcm pcm, int prefixLength)
        {
            int pairs = (pcm.Samples.Length + 1) / 2;
            var bytes = new byte[checked(prefixLength + pairs)];
            var left = new State();
            var right = new State();
            for (int i = 0; i < pairs; i++)
            {
                int first = left.Encode(pcm.Samples[2 * i]);
                short next = pcm.Samples[Math.Min(2 * i + 1, pcm.Samples.Length - 1)];
                int second = pcm.Channels == 1 ? left.Encode(next) : right.Encode(next);
                bytes[prefixLength + i] = (byte)((first << 4) | second);
            }
            return bytes;
        }
    }

    sealed class Sample
    {
        public int Id, Offset, Size, Rate, Channels, Volume, Pan;
        public bool Valid;
        public string Name;
        public override string ToString()
        {
            return Id.ToString("X4") + (String.IsNullOrEmpty(Name) ? "" : "   " + Name);
        }
    }

    sealed class Bank
    {
        public readonly List<Sample> Samples = new List<Sample>();
        public readonly Dictionary<int, Sample> ById = new Dictionary<int, Sample>();
        readonly byte[] data;

        public Bank(byte[] bytes, bool classicVolume = true)
        {
            data = bytes;
            if (data.Length < 84 || !Bin.Is(data, 0, "VA3W") ||
                (!Bin.Is(data, 64, "GDXH") && !Bin.Is(data, 64, "GDXG")))
                throw new InvalidDataException("无法识别 VA3 音色包。");
            int count = Bin.Int(data, 8), table = Bin.Int(data, 20), payload = Bin.Int(data, 24);
            if (count < 1 || table < 84 || table + 64L * count > payload || payload > data.Length)
                throw new InvalidDataException("VA3 音色索引长度错误。");
            for (int i = 0; i < count; i++)
            {
                int p = table + i * 64;
                long offset = (long)payload + Bin.Int(data, p);
                int size = Bin.Int(data, p + 4);
                // Some original banks omit up to 16 bytes at the end of the final sample.
                if (i == count - 1 && offset >= payload && offset < data.Length &&
                    offset + size > data.Length && offset + size <= data.Length + 16L)
                    size = data.Length - (int)offset;
                int volume = data[p + 24];
                if (classicVolume && Bin.Is(data, 64, "GDXH") && data[81] == 0)
                    volume = 3 * volume / 2;
                var sample = new Sample {
                    Id = Bin.Short(data, p + 26), Offset = (int)offset, Size = size,
                    Rate = Bin.Int(data, p + 12), Channels = Bin.Short(data, p + 8),
                    Volume = Math.Min(127, volume), Pan = Math.Min(127, (int)data[p + 25]),
                    Valid = offset >= payload && size > 0 && offset + size <= data.Length &&
                        Bin.Short(data, p + 10) == 16 && Bin.Short(data, p + 8) >= 1 && Bin.Short(data, p + 8) <= 2 &&
                        Bin.Int(data, p + 12) >= 8000 && Bin.Int(data, p + 12) <= (classicVolume ? 96000 : 192000),
                    Name = Bin.Name(data, p + 32, 32)
                };
                Samples.Add(sample);
                if ((classicVolume || sample.Valid) && !ById.ContainsKey(sample.Id))
                    ById.Add(sample.Id, sample);
            }
        }

        public Pcm Decode(Sample sample)
        {
            if (!sample.Valid)
                throw new InvalidDataException("音色数据范围或位深错误：" + sample);
            return Adpcm.Decode(data, sample.Offset, sample.Size, sample.Rate, sample.Channels);
        }

        public Sample FindModern(uint id)
        {
            Sample sample;
            if (id <= UInt16.MaxValue && ById.TryGetValue((int)id, out sample) && sample.Valid) return sample;
            if (id >= 0xfff0 && id <= 0xfff2 && data.Length >= 86 && Bin.Is(data, 64, "GDXG") &&
                ById.TryGetValue(Bin.Short(data, 80 + (int)(id - 0xfff0) * 2), out sample) && sample.Valid) return sample;
            return null;
        }
    }

}
