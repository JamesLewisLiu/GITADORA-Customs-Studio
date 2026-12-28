using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class DtxAudioDecoder
    {
        const long MaxSourceBytes = 128L * 1024 * 1024;

        static DtxAudioDecoder()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                string name = new AssemblyName(args.Name).Name;
                if (name != "NVorbis" && name != "NLayer") return null;
                using (var stream = typeof(DtxAudioDecoder).Assembly.GetManifestResourceStream("audio." + name + ".dll"))
                using (var buffer = new MemoryStream())
                {
                    stream.CopyTo(buffer);
                    return Assembly.Load(buffer.ToArray());
                }
            };
        }

        public static Pcm Read(string path)
        {
            if (new FileInfo(path).Length > MaxSourceBytes) throw new InvalidDataException("DTX 音频文件过大。");
            byte[] magic = new byte[12];
            using (var input = File.OpenRead(path)) input.Read(magic, 0, magic.Length);
            if (Bin.Is(magic, 0, "KWD1")) return ReadKwd1(File.ReadAllBytes(path));
            if (Bin.Is(magic, 0, "OggS"))
            {
                try { return ReadVorbis(path); }
                catch (InvalidDataException) { return DecodeExternal(path); }
            }
            if (Bin.Is(magic, 0, "RIFF") && Bin.Is(magic, 8, "WAVE"))
            {
                try { return Editor.ReadPcmWave(path); }
                catch (InvalidDataException) { return DecodeExternal(path); }
            }
            if (Bin.Is(magic, 0, "ID3") || String.Equals(Path.GetExtension(path), ".mp3", StringComparison.OrdinalIgnoreCase))
                return ReadMp3(path);
            return DecodeExternal(path);
        }

        static readonly int[] XaPredict1 = { 0, 240, 460, 392, 488 };
        static readonly int[] XaPredict2 = { 0, 0, 208, 220, 240 };

        static Pcm ReadKwd1(byte[] data)
        {
            if (data.Length < 32) throw new InvalidDataException("XA KWD1 文件头不完整。");
            int length = Bin.Int(data, 4), frames = Bin.Int(data, 8), rate = Bin.Short(data, 12);
            int bits = data[14], channels = data[15];
            if ((bits != 4 && bits != 6 && bits != 8) || (channels != 1 && channels != 2) || rate < 8000 || frames <= 0 ||
                length <= 0 || length > data.Length - 32 || frames * 2L * channels > MaxSourceBytes)
                throw new InvalidDataException("XA KWD1 格式或数据范围错误。");
            int blockSize = 1 + 4 * bits;
            int groups = length / (blockSize * channels);
            if (frames > 32L * groups) throw new InvalidDataException("XA KWD1 音频块不足。");

            var output = new short[frames * channels];
            var previous = new short[channels];
            var earlier = new short[channels];
            int mask = (1 << bits) - 1;
            int offset = 32;
            for (int firstFrame = 0; firstFrame < frames; firstFrame += 32)
            {
                for (int channel = 0; channel < channels; channel++, offset += blockSize)
                {
                    int predictor = data[offset] >> 4, shift = data[offset] & 15;
                    if (predictor >= XaPredict1.Length) throw new InvalidDataException("XA KWD1 的预测系数超出范围。");
                    for (int i = 0; i < 32 && firstFrame + i < frames; i++)
                    {
                        int bit = i * bits;
                        int index = offset + 1 + bit / 8;
                        int word = data[index] << 8;
                        if (index + 1 < offset + blockSize) word |= data[index + 1];
                        int signed = (short)(((word >> (16 - (bit % 8 + bits))) & mask) << (16 - bits));
                        int delta = signed >> shift;
                        int prediction = (XaPredict1[predictor] * previous[channel] - XaPredict2[predictor] * earlier[channel]) / 256;
                        short value = unchecked((short)(delta + prediction));
                        output[(firstFrame + i) * channels + channel] = value;
                        earlier[channel] = previous[channel];
                        previous[channel] = value;
                    }
                }
            }
            return new Pcm(output, rate, channels);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static Pcm ReadVorbis(string path)
        {
            using (var input = new NVorbis.VorbisReader(path))
                return FromFloat(input.ReadSamples, input.SampleRate, input.Channels);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static Pcm ReadMp3(string path)
        {
            using (var input = new NLayer.MpegFile(path))
                return FromFloat(input.ReadSamples, input.SampleRate, input.Channels);
        }

        static Pcm FromFloat(Func<float[], int, int, int> read, int rate, int channels)
        {
            if (channels < 1 || channels > 2 || rate < 8000 || rate > 192000)
                throw new InvalidDataException("DTX 音频声道数或采样率不受支持。");
            var block = new float[16384];
            var pcm = new List<short>();
            int n;
            while ((n = read(block, 0, block.Length)) > 0)
            {
                if ((pcm.Count + (long)n) * 2 > MaxSourceBytes) throw new InvalidDataException("DTX 解码音频过大。");
                for (int i = 0; i < n; i++)
                    pcm.Add((short)Math.Max(Int16.MinValue, Math.Min(Int16.MaxValue, Math.Round(block[i] * 32768))));
            }
            if (pcm.Count == 0 || pcm.Count % channels != 0) throw new InvalidDataException("DTX 音频没有完整采样。");
            return new Pcm(pcm.ToArray(), rate, channels);
        }

        static Pcm DecodeExternal(string path)
        {
            string ffmpeg = LocalTool("GFDM_DTX_FFMPEG", "ffmpeg.exe");
            if (ffmpeg == null) throw new InvalidDataException("此编码需要 FFmpeg。");
            string output = Path.Combine(Path.GetTempPath(), "gfdm-dtx-" + Guid.NewGuid().ToString("N") + ".wav");
            try
            {
                if (Run(ffmpeg, "-nostdin -loglevel error -y -protocol_whitelist file,pipe -i \"" + path +
                    "\" -map 0:a:0 -ac 2 -ar 48000 -c:a pcm_s16le -fs 134217700 \"" + output + "\"") && File.Exists(output))
                    return Editor.ReadPcmWave(output);
                throw new InvalidDataException("DTX 音频解码失败。");
            }
            finally { File.Delete(output); }
        }

        static string LocalTool(string variable, string executable)
        {
            string configured = Environment.GetEnvironmentVariable(variable);
            if (!String.IsNullOrEmpty(configured) && Path.IsPathRooted(configured) && File.Exists(configured)) return configured;
            string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, executable);
            if (File.Exists(bundled)) return bundled;
            foreach (string item in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string dir = item.Trim().Trim('"');
                if (!Path.IsPathRooted(dir)) continue;
                string candidate = Path.Combine(dir, executable);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        static bool Run(string file, string arguments)
        {
            var info = new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true };
            using (var process = Process.Start(info))
            {
                process.BeginErrorReadLine();
                process.BeginOutputReadLine();
                if (process.WaitForExit(30000)) return process.ExitCode == 0;
                process.Kill();
                process.WaitForExit();
                return false;
            }
        }
    }
}
