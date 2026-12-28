using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    internal static class CustomToneClip
    {
        internal const int MaximumId = 0xffef;

        // Include invalid directory entries and unresolved GDXG aliases. Reusing their
        // IDs could silently change an existing chart's voice or a system drum alias.
        static IEnumerable<int> ReservedIds(SoundBank bank)
        {
            if (bank == null) yield break;
            foreach (var sample in bank.Decoder.Samples) yield return sample.Id;
            if (bank.Bytes.Length >= 86 && Bin.Is(bank.Bytes, 64, "GDXG"))
                for (int offset = 80; offset <= 84; offset += 2)
                    yield return Bin.Short(bank.Bytes, offset);
        }

        internal static int NextId(SoundBank bank, SoundBank defaults)
        {
            var reserved = new HashSet<int>(ReservedIds(bank).Concat(ReservedIds(defaults)));
            for (int id = 1; id <= MaximumId; id++)
                if (!reserved.Contains(id)) return id;
            return 0;
        }

        internal static bool Available(SoundBank bank, SoundBank defaults, int id)
        {
            return id > 0 && id <= MaximumId && !ReservedIds(bank).Contains(id) && !ReservedIds(defaults).Contains(id);
        }

        static void ValidateAudio(Pcm source, bool modern)
        {
            if (source == null || source.Samples == null || source.Samples.Length == 0)
                throw new InvalidDataException("音源为空。");
            if ((source.Channels != 1 && source.Channels != 2) || source.Samples.Length % source.Channels != 0 ||
                source.Rate < 8000 || source.Rate > (modern ? 192000 : 96000))
                throw new InvalidDataException("音频应为单声道或双声道，采样率须在音色库支持的范围内。");
        }

        static void ValidateVolume(int volume)
        {
            if (volume < 0 || volume > 127) throw new InvalidDataException("音色音量必须为 0–127。");
        }

        internal static Pcm Slice(Pcm source, int startFrame, int frameCount)
        {
            ValidateAudio(source, true);
            if (startFrame < 0 || frameCount <= 0 || startFrame > source.Frames - frameCount)
                throw new InvalidDataException("请选择音频范围内一段非空的音色。");
            var samples = new short[frameCount * source.Channels];
            Array.Copy(source.Samples, startFrame * source.Channels, samples, 0, samples.Length);
            return new Pcm(samples, source.Rate, source.Channels);
        }

        internal static SoundBank Add(SoundBank bank, SoundBank defaults, bool modern, bool strings, int id, int volume,
            string name, Pcm clip)
        {
            ValidateAudio(clip, modern);
            ValidateVolume(volume);
            if (!Available(bank, defaults, id))
                throw new InvalidDataException("音色 ID 必须为 1–65519，且不能与已有音色或系统鼓音重复。");
            var sample = new DtxAudio.Sample { Id = id, Volume = volume, Pan = 64, Pcm = clip,
                Name = String.IsNullOrWhiteSpace(name) ? "Tone " + id.ToString(CultureInfo.InvariantCulture) : name.Trim() };
            byte[] bytes = CustomProjectAudio.Append(bank, sample, strings, modern);
            string bankName = bank == null ? (strings ? "strings.va3" : "drum.va3") : bank.Name;
            return new SoundBank(bytes, modern, bankName, bank == null ? null : bank.Source, true);
        }

        internal static Pcm Preview(Pcm clip, int volume, bool modern, SoundBank bank = null)
        {
            ValidateAudio(clip, modern);
            ValidateVolume(volume);
            if (!modern && bank != null && Bin.Is(bank.Bytes, 64, "GDXH") && bank.Bytes[81] == 0)
                volume = Math.Min(127, 3 * volume / 2);
            double gain = modern ? CustomNativeVolume.Amplitude(volume) : volume / 127.0;
            if (volume == 127) return clip;
            var samples = new short[clip.Samples.Length];
            if (volume != 0)
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = (short)Math.Round(clip.Samples[i] * gain);
            return new Pcm(samples, clip.Rate, clip.Channels);
        }
    }
}
