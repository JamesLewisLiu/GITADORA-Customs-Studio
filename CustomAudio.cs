using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomAudio
    {
        internal static byte[] EncodeBmp(Pcm source, uint loopStart = 0, uint loopEnd = 0)
        {
            if (loopEnd > source.Frames || (loopEnd != 0 && loopStart >= loopEnd) || (loopStart != 0 && loopEnd == 0))
                throw new InvalidDataException("BMP 循环范围无效。");
            const int headerSize = 32;
            byte[] audio = Adpcm.EncodeWithPrefix(source, headerSize);
            using (var stream = new MemoryStream(audio, 0, headerSize, true))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new byte[] { 66, 77, 80, 0 });
                GitadoraAudio.BinaryXml.Big(stream, (uint)(audio.Length - headerSize), 4);
                GitadoraAudio.BinaryXml.Big(stream, loopStart, 4);
                GitadoraAudio.BinaryXml.Big(stream, loopEnd, 4);
                writer.Write((ushort)source.Channels);
                writer.Write((ushort)16);
                GitadoraAudio.BinaryXml.Big(stream, (uint)source.Rate, 4);
                writer.Write(0L);
            }
            return audio;
        }

        internal static Pcm Mix(params Tuple<Pcm, double>[] inputs)
        { return MixPadded(0, inputs); }

        internal static Pcm MixPadded(int minimumFrames, params Tuple<Pcm, double>[] inputs)
        {
            const int rate = 48000;
            var sources = inputs.Where(item => item.Item1 != null).ToArray();
            long frames = sources.Length == 0 ? 1 : sources.Max(x => (long)Math.Ceiling(x.Item1.Frames * (double)rate / x.Item1.Rate));
            frames = Math.Max(frames, minimumFrames);
            if (frames > 30 * 1024 * 1024) throw new InvalidDataException("混音长度超出范围。");
            var samples = new short[checked((int)frames * 2)];
            if (sources.Length == 0) return new Pcm(samples, rate, 2);
            var first = sources[0];
            if (sources.Length == 1 && first.Item2 == 1 && first.Item1.Rate == rate && first.Item1.Channels == 2)
            {
                Array.Copy(first.Item1.Samples, samples, first.Item1.Frames * 2);
                return new Pcm(samples, rate, 2);
            }
            for (int i = 0; i < frames; i++)
            {
                double left = 0, right = 0;
                foreach (var item in sources)
                {
                    Pcm source = item.Item1;
                    if (source.Rate == rate)
                    {
                        int offset = i * source.Channels;
                        if (offset + source.Channels > source.Samples.Length) continue;
                        left += item.Item2 * source.Samples[offset];
                        right += item.Item2 * source.Samples[offset + source.Channels - 1];
                        continue;
                    }
                    double at = (double)i * source.Rate / rate;
                    int from = (int)at;
                    if (from >= source.Frames) continue;
                    int to = Math.Min(from + 1, source.Frames - 1);
                    int channels = source.Channels;
                    double gain = item.Item2, fraction = at - from;
                    int a = from * channels, b = to * channels;
                    short[] values = source.Samples;
                    left += gain * (values[a] + fraction * (values[b] - values[a]));
                    a += channels - 1;
                    b += channels - 1;
                    right += gain * (values[a] + fraction * (values[b] - values[a]));
                }
                samples[2 * i] = Clip(left);
                samples[2 * i + 1] = Clip(right);
            }
            return new Pcm(samples, rate, 2);
        }

        static short Clip(double value) { return (short)Math.Max(Int16.MinValue, Math.Min(Int16.MaxValue, Math.Round(value))); }

        internal static Pcm Preview(Pcm source, double start)
        {
            if (Double.IsNaN(start) || Double.IsInfinity(start) || start < 0 || start >= (double)source.Frames / source.Rate)
                throw new InvalidDataException("试听起点超出混音。");
            int offset = Math.Min(source.Frames - 1, (int)Math.Round(start * source.Rate));
            int length = Math.Min(source.Rate * 12, source.Frames - offset);
            var samples = new short[length * source.Channels];
            for (int i = 0; i < length; i++)
            {
                double gain = Math.Min(1, Math.Min(i, length - i - 1) / (source.Rate * 0.25));
                for (int c = 0; c < source.Channels; c++)
                    samples[i * source.Channels + c] = Clip(source.Samples[(i + offset) * source.Channels + c] * gain);
            }
            return new Pcm(samples, source.Rate, source.Channels);
        }

        internal static Pcm Read(string path)
        {
            return Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase)
                ? Adpcm.ReadBgm(File.ReadAllBytes(path)) : DtxAudioDecoder.Read(path);
        }

        internal static Dictionary<string, Pcm> ReadVariants(string path)
        {
            var assets = Directory.Exists(path) ? Directory.GetFiles(path).Select(GitadoraAudio.Asset.Loose) : GitadoraAudio.Ifs.Members(path);
            var result = new Dictionary<string, Pcm>();
            string id = null;
            foreach (var asset in assets)
            {
                var match = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(asset.Name),
                    @"^bgm([0-9]{4})(___k|__bk|_gbk|d__k|d_bk)(_xg)?\.bin$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!match.Success) continue;
                if (id != null && id != match.Groups[1].Value) throw new InvalidDataException("请输入单曲的 BGM 档案或目录。");
                id = match.Groups[1].Value;
                string tag = match.Groups[2].Value;
                if (!result.ContainsKey(tag) || match.Groups[3].Success) result[tag] = Adpcm.ReadBgm(asset.Read());
            }
            return result;
        }

        internal static Pcm VariantMix(string path, string mode)
        {
            var variants = ReadVariants(path);
            Func<string, Pcm> track = name =>
            {
                Pcm pcm;
                if (!variants.TryGetValue(name, out pcm)) throw new InvalidDataException("缺少 BGM " + name);
                return pcm;
            };
            if (mode == "drum") return Mix(Tuple.Create(track("d__k"), 1.0), Tuple.Create(track("___k"), -1.0));
            if (mode == "bass") return Mix(Tuple.Create(track("__bk"), 1.0), Tuple.Create(track("___k"), -1.0));
            if (mode == "guitar") return Mix(Tuple.Create(track("_gbk"), 1.0), Tuple.Create(track("__bk"), -1.0));
            string drum = variants.ContainsKey("d__k") ? "d__k" : "d_bk";
            if (mode == "gst") return Mix(Tuple.Create(track(drum), 0.67), Tuple.Create(track("_gbk"), 0.45));
            if (mode == "gst-phase") return Mix(Tuple.Create(track(drum), 0.8), Tuple.Create(track("_gbk"), 0.8),
                Tuple.Create(track(drum == "d__k" ? "___k" : "__bk"), -0.8));
            throw new InvalidDataException("未知混音模式 " + mode);
        }
    }
}
