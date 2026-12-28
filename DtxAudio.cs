using System;
using System.IO;
using System.Linq;
using System.Text;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class DtxAudio
    {
        internal sealed class Sample
        {
            public int Id, Pan;
            public int Volume = 127;
            public string Name;
            public Pcm Pcm;
        }

        internal sealed class Cue
        {
            public uint Tick;
            public int Gain;
            public double? LinearGain;
            public Sample Sample;
        }

        public static byte[] CreateBank(Sample[] samples, bool strings)
        {
            const int directory = 84, recordSize = 64;
            var header = new byte[directory + samples.Length * recordSize];
            Encoding.ASCII.GetBytes("VA3W", 0, 4, header, 0);
            Encoding.ASCII.GetBytes("GDXH", 0, 4, header, 64);
            header[4] = 1;
            header[7] = 2;
            header[81] = 1;
            Sequence.Write(header, 8, (uint)samples.Length);
            Sequence.Write(header, 12, 20);
            Sequence.Write(header, 16, 64);
            Sequence.Write(header, 20, directory);
            Sequence.Write(header, 24, (uint)header.Length);
            using (var payload = new MemoryStream())
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    var sample = samples[i];
                    if (sample.Volume < 0 || sample.Volume > 127) throw new InvalidDataException("VA3 音量范围是 0–127。");
                    var pcm = sample.Pcm;
                    byte[] bytes = Adpcm.Encode(pcm);
                    int record = directory + recordSize * i;
                    Sequence.Write(header, record, (uint)payload.Position);
                    Sequence.Write(header, record + 4, (uint)bytes.Length);
                    Sequence.WriteShort(header, record + 8, (uint)pcm.Channels);
                    Sequence.WriteShort(header, record + 10, 16);
                    Sequence.Write(header, record + 12, (uint)pcm.Rate);
                    header[record + 24] = (byte)sample.Volume;
                    header[record + 25] = (byte)sample.Pan;
                    Sequence.WriteShort(header, record + 26, (uint)sample.Id);
                    Sequence.Write(header, record + 28, strings ? 0x00ff0302u : 0x00ff0304u);
                    var name = Encoding.GetEncoding(932).GetEncoder();
                    int charsUsed, bytesUsed;
                    bool complete;
                    char[] nameChars = sample.Name.ToCharArray();
                    name.Convert(nameChars, 0, nameChars.Length, header, record + 32, 31, true, out charsUsed, out bytesUsed, out complete);
                    payload.Write(bytes, 0, bytes.Length);
                    int padding = (16 - bytes.Length % 16) % 16;
                    payload.SetLength(payload.Length + padding);
                    payload.Position = payload.Length;
                }
                var output = new byte[checked(header.Length + (int)payload.Length)];
                Buffer.BlockCopy(header, 0, output, 0, header.Length);
                Buffer.BlockCopy(payload.GetBuffer(), 0, output, header.Length, (int)payload.Length);
                return output;
            }
        }

        public static Pcm Backing(Cue[] cues)
        {
            if (cues.Length == 0) return null;
            const int rate = 48000;
            long end = cues.Select(cue => (long)cue.Tick * (rate / 300) + Frames(cue.Sample.Pcm, rate)).Max();
            if (end > 30 * 1024 * 1024) throw new InvalidDataException("DTX 伴奏过长，无法载入。");
            var mix = new float[end * 2];
            foreach (var cue in cues)
            {
                var pcm = cue.Sample.Pcm;
                int start = (int)(cue.Tick * (rate / 300));
                int frames = Frames(pcm, rate);
                float gain = cue.LinearGain.HasValue ? (float)cue.LinearGain.Value : cue.Gain / 127f;
                if (Single.IsNaN(gain) || Single.IsInfinity(gain) || gain < 0) throw new InvalidDataException("DTX 伴奏音量无效。");
                float left = gain * Math.Min(1f, (127 - cue.Sample.Pan) / 63f);
                float right = gain * Math.Min(1f, cue.Sample.Pan / 64f);
                double step = (double)pcm.Rate / rate;
                for (int i = 0; i < frames; i++)
                {
                    double from = i * step;
                    int a = Math.Min(pcm.Frames - 1, (int)from), b = Math.Min(pcm.Frames - 1, a + 1);
                    float fraction = (float)(from - a);
                    int first = a * pcm.Channels, next = b * pcm.Channels;
                    int other = pcm.Channels - 1, dest = (start + i) * 2;
                    mix[dest] += (pcm.Samples[first] + (pcm.Samples[next] - pcm.Samples[first]) * fraction) * left;
                    first += other;
                    next += other;
                    mix[dest + 1] += (pcm.Samples[first] + (pcm.Samples[next] - pcm.Samples[first]) * fraction) * right;
                }
            }
            var output = new short[mix.Length];
            for (int i = 0; i < output.Length; i++) output[i] = (short)Math.Max(Int16.MinValue, Math.Min(Int16.MaxValue, Math.Round(mix[i])));
            return new Pcm(output, rate, 2) { Detail = "DTX 伴奏" };
        }

        static int Frames(Pcm pcm, int rate) { return (int)Math.Ceiling((double)pcm.Frames * rate / pcm.Rate); }
    }
}
