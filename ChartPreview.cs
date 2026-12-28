using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class ChartPreview
    {
        const int DefaultRate = 48000;
        // Limit PCM memory for damaged charts and unusually long projects.
        const int MaxFrames = 30 * 1024 * 1024;

        struct Voice
        {
            public Pcm Pcm;
            public float Left, Right;
            public int LoopStart, LoopEnd;
        }

        struct Cue
        {
            public Voice Voice;
            public int Start, Frames, Fade;
            public float Gain;
        }

        sealed class Voices
        {
            readonly Bank bank;
            readonly bool modern, loops, nativeCurve;
            readonly byte[] bytes;
            readonly Dictionary<uint, Voice> decoded = new Dictionary<uint, Voice>();
            readonly Dictionary<Sample, int> entries = new Dictionary<Sample, int>();

            public Voices(byte[] bytes, bool modern, bool strings, bool nativeCurve)
            {
                this.bytes = bytes;
                this.modern = modern;
                this.nativeCurve = nativeCurve;
                loops = modern && strings;
                if (bytes == null) return;
                bank = new Bank(bytes, !modern);
                if (loops)
                {
                    int entry = Bin.Int(bytes, 20);
                    foreach (Sample sample in bank.Samples)
                    {
                        entries.Add(sample, entry);
                        entry += 64;
                    }
                }
            }

            public bool TryGet(uint id, out Voice voice)
            {
                if (decoded.TryGetValue(id, out voice)) return true;
                if (bank == null) return false;
                Sample sample;
                if (modern) sample = bank.FindModern(id);
                else if (id > UInt16.MaxValue || !bank.ById.TryGetValue((int)id, out sample)) return false;
                if (sample == null || !sample.Valid) return false;
                float gain = nativeCurve ? (float)CustomNativeVolume.BankAmplitude(bytes, sample.Volume) : sample.Volume / 127f;
                voice = new Voice
                {
                    Pcm = bank.Decode(sample),
                    Left = gain * Math.Min(1f, (127 - sample.Pan) / 63f),
                    Right = gain * Math.Min(1f, sample.Pan / 64f)
                };
                if (loops) ApplyNativeLoop(sample, entries[sample], ref voice);
                decoded.Add(id, voice);
                return true;
            }

            void ApplyNativeLoop(Sample sample, int entry, ref Voice voice)
            {
                uint start = Bin.UInt(bytes, entry + 16), end = Bin.UInt(bytes, entry + 20);
                uint storedSize = Bin.UInt(bytes, entry + 4);
                if (start == 0 && (end == storedSize || end == storedSize + 32L || end == 4L * storedSize)) return;
                // See ModernAudio.ReadLoops for the original VA3 header offset and ADPCM frame conversion.
                if (bytes[7] == 0)
                {
                    if (start >= 32) start -= 32;
                    if (end >= 32) end -= 32;
                }
                long first = 2L * start / sample.Channels;
                long last = 2L * Math.Min(end, (uint)sample.Size) / sample.Channels;
                if (first >= last) return;
                voice.LoopStart = (int)first;
                voice.LoopEnd = (int)last;
            }
        }

        internal static Pcm Render(SequenceBlock chart, Event[] snapshot, byte[] bgm, byte[] bank,
            byte[] drumDefaults, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            return RenderWithBacking(chart, snapshot, bgm == null ? null : Adpcm.ReadBgm(bgm), bank, drumDefaults, cancel);
        }

        internal static Pcm RenderWithBacking(SequenceBlock chart, Event[] snapshot, Pcm backing, byte[] bank,
            byte[] drumDefaults, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            int rate = backing == null ? DefaultRate : backing.Rate;
            var voices = new Voices(bank, chart.Modern, chart.Strings, chart.Modern);
            var defaults = new Voices(chart.Strings ? null : drumDefaults, chart.Modern, false, chart.Modern);
            var drumLanes = new Voices(chart.Strings ? null : DrumSounds.Bank, true, false, chart.Modern);
            var synthesized = new Dictionary<int, Voice>();
            var notes = snapshot.Where(chart.IsNote).OrderBy(e => e.Tick).ToArray();
            var cues = new List<Cue>(notes.Length);
            long lastFrame = backing == null ? 1 : backing.Frames;
            int actual = 0, drumFallbacks = 0, substitutes = 0, missingAuto = 0, next = 0;
            for (int i = 0; i < notes.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                Event note = notes[i];
                if (chart.Modern && chart.Volume(note) > 127)
                    throw new InvalidDataException("音符音量超过游戏的 0–127 范围，请先修正音量。");
                float gain = chart.Modern ? (float)CustomNativeVolume.Amplitude(chart.Volume(note)) : chart.Volume(note) / 127f;
                if (gain == 0) continue;
                uint id = chart.Sound(note);
                Voice voice;
                bool matching = voices.TryGet(id, out voice) || defaults.TryGet(id, out voice) ||
                    (!chart.Strings && id >= 0xfff0 && id <= 0xfff2 && drumLanes.TryGet(id, out voice));
                bool padDefault = false;
                if (!chart.Strings && !chart.Auto(note) && (!matching || (id == 0 && voice.Left == 0 && voice.Right == 0)))
                {
                    int drumId = DrumSounds.Id(chart.Lane(note));
                    if (drumId >= 0 && drumLanes.TryGet((uint)drumId, out voice)) padDefault = true;
                }
                if (!matching && !padDefault)
                {
                    if (chart.Auto(note)) { missingAuto++; continue; }
                    int lane = chart.Lane(note);
                    if (!synthesized.TryGetValue(lane, out voice))
                    {
                        voice = Synthesize(chart, lane, rate);
                        synthesized.Add(lane, voice);
                    }
                }
                if (voice.Left == 0 && voice.Right == 0) continue;
                long from = AtFrame(note.Tick, chart.Rate, rate);
                uint timeLimit = chart.Strings ? chart.Length(note) : 0;
                if (!matching && timeLimit == 0) timeLimit = chart.Hold(note);
                long limit = timeLimit == 0 ? Int64.MaxValue : AtFrame(timeLimit, chart.Rate, rate);
                if (!chart.Modern && chart.Strings)
                {
                    // All events at the same tick have the same next strictly later pick.
                    // A simultaneous edited chord should contribute all of its voices.
                    while (next < notes.Length && notes[next].Tick <= note.Tick) next++;
                    if (next < notes.Length) limit = Math.Min(limit, AtFrame(notes[next].Tick, chart.Rate, rate) - from);
                }

                int natural = (int)Math.Ceiling((double)voice.Pcm.Frames * rate / voice.Pcm.Rate);
                bool useLoop = voice.LoopEnd > voice.LoopStart && limit != Int64.MaxValue;
                long length = useLoop ? limit : Math.Min(natural, limit);
                if (length <= 0) continue;
                if (!useLoop) voice.LoopStart = voice.LoopEnd = 0;
                long until = from + length;
                if (until > MaxFrames)
                    throw new InvalidDataException("自动播放的音频过长，无法一次渲染。");
                lastFrame = Math.Max(lastFrame, until);
                cues.Add(new Cue
                {
                    Start = (int)from, Frames = (int)length, Voice = voice, Gain = gain,
                    Fade = !chart.Modern && chart.Strings && length < natural ? Math.Max(1, rate / 1000) : 0
                });
                if (padDefault) drumFallbacks++;
                else if (matching) actual++;
                else substitutes++;
            }
            if (lastFrame > MaxFrames) throw new InvalidDataException("自动播放的伴奏过长，无法一次渲染。");
            var mix = new float[(int)lastFrame * 2];
            if (backing != null)
                for (int frame = 0; frame < backing.Frames; frame++)
                {
                    if ((frame & 32767) == 0) cancel.ThrowIfCancellationRequested();
                    mix[frame * 2] = backing.Samples[frame * backing.Channels];
                    mix[frame * 2 + 1] = backing.Samples[frame * backing.Channels + backing.Channels - 1];
                }
            foreach (Cue cue in cues) Mix(mix, rate, cue, cancel);
            float peak = 32767;
            for (int i = 0; i < mix.Length; i++)
            {
                if ((i & 65535) == 0) cancel.ThrowIfCancellationRequested();
                peak = Math.Max(peak, Math.Abs(mix[i]));
            }
            float normalize = 32767 / peak;
            var output = new short[mix.Length];
            for (int i = 0; i < output.Length; i++)
            {
                if ((i & 65535) == 0) cancel.ThrowIfCancellationRequested();
                output[i] = (short)Math.Round(mix[i] * normalize);
            }
            string detail = chart.Label + " · " + actual + " 个原音色触发";
            if (drumFallbacks > 0) detail += " · " + drumFallbacks + " 个原版默认鼓音";
            if (substitutes > 0) detail += " · " + substitutes + " 个合成音色触发";
            if (missingAuto > 0) detail += " · " + missingAuto + " 个缺失自动音色";
            if (backing != null) detail += " · 已混入伴奏";
            return new Pcm(output, rate, 2) { Detail = detail };
        }

        static long AtFrame(uint tick, int ticksPerSecond, int rate)
        {
            return (long)tick * rate / ticksPerSecond;
        }

        static void Mix(float[] mix, int rate, Cue cue, CancellationToken cancel)
        {
            Voice voice = cue.Voice;
            Pcm pcm = voice.Pcm;
            double step = (double)pcm.Rate / rate;
            int nextEnd = voice.LoopEnd == 0 ? pcm.Frames : voice.LoopEnd;
            float left = voice.Left * cue.Gain, right = voice.Right * cue.Gain;
            int destination = cue.Start * 2;
            for (int i = 0; i < cue.Frames; i++, destination += 2)
            {
                if ((i & 16383) == 0) cancel.ThrowIfCancellationRequested();
                double position = i * step;
                if (voice.LoopEnd != 0 && position >= voice.LoopEnd)
                    position = voice.LoopStart + (position - voice.LoopEnd) % (voice.LoopEnd - voice.LoopStart);
                int first = Math.Min(pcm.Frames - 1, (int)position);
                int next = first + 1 < nextEnd ? first + 1 : voice.LoopEnd == 0 ? first : voice.LoopStart;
                float fraction = (float)(position - first);
                float fade = cue.Fade == 0 ? 1 : Math.Min(1f, (cue.Frames - i) / (float)cue.Fade);
                int from = first * pcm.Channels, to = next * pcm.Channels;
                mix[destination] += (pcm.Samples[from] + (pcm.Samples[to] - pcm.Samples[from]) * fraction) * left * fade;
                from += pcm.Channels - 1;
                to += pcm.Channels - 1;
                mix[destination + 1] += (pcm.Samples[from] + (pcm.Samples[to] - pcm.Samples[from]) * fraction) * right * fade;
            }
        }

        static Voice Synthesize(SequenceBlock chart, int lane, int rate)
        {
            // Isolated/de novo charts remain audible with distinct cues for each fret and pad.
            bool strings = chart.Strings;
            int length = rate / (strings ? 5 : 8);
            int mask = strings && !(chart.Modern ? lane < 0 || lane > 31 : lane < 1 || lane > 7) ? lane : 0;
            double[] frequencies = { 270, 185, 58, 178, 129, 490, 430, 92, 122 };
            int pad = Math.Max(0, Math.Min(frequencies.Length - 1, lane));
            bool metallic = pad == 0 || pad == 5 || pad == 6;
            uint noiseState = (uint)(lane + 397);
            var pcm = new short[length];
            for (int i = 0; i < pcm.Length; i++)
            {
                double t = (double)i / rate;
                double envelope = Math.Min(1, t * 750) * Math.Exp(-t * (strings ? 17 : 25));
                double signal = 0;
                if (strings)
                {
                    int tones = 0;
                    for (int fret = 0; fret < 5; fret++)
                        if ((mask & (1 << fret)) != 0 || (mask == 0 && fret == 0))
                        {
                            double phase = 2 * Math.PI * (mask == 0 ? 147 : 196 + fret * 65) * t;
                            signal += 0.79 * Math.Sin(phase) + 0.21 * Math.Sin(2 * phase);
                            tones++;
                        }
                    signal /= tones;
                }
                else
                {
                    noiseState = unchecked(noiseState * 1664525u + 1013904223u);
                    double noise = (noiseState >> 8) / 8388608.0 - 1.0;
                    double noiseMix = metallic ? 0.87 : pad == 1 ? 0.60 : 0.15;
                    double pitchSweep = pad == 2 ? (1.0 + 2.0 * Math.Exp(-t * 70)) : 1.0;
                    signal = noise * noiseMix + Math.Sin(2 * Math.PI * frequencies[pad] * pitchSweep * t) * (1 - noiseMix);
                }
                pcm[i] = (short)(signal * envelope * (strings ? 9000 : 12000));
            }
            return new Voice { Pcm = new Pcm(pcm, rate, 1), Left = 0.85f, Right = 0.85f };
        }
    }
}
