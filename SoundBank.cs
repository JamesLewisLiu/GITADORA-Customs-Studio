using System;
using System.Globalization;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    sealed class SoundBank
    {
        const int RecordSize = 64;
        readonly bool modern;
        public readonly string Name, Source;
        public byte[] Bytes { get; private set; }
        public Bank Decoder { get; private set; }
        public bool Dirty { get; private set; }

        public SoundBank(byte[] bytes, bool modern, string name, string source = null, bool dirty = false)
        {
            this.modern = modern;
            Name = name;
            Source = source;
            Reload(bytes);
            Dirty = dirty;
        }

        void Reload(byte[] bytes)
        {
            Decoder = new Bank(bytes, !modern);
            Bytes = bytes;
        }

        public static bool TryId(string text, out uint id)
        {
            text = text.Trim();
            return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? UInt32.TryParse(text.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out id)
                : UInt32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
        }

        public Sample Find(uint id)
        {
            if (modern) return Decoder.FindModern(id);
            Sample sample;
            return id <= UInt16.MaxValue && Decoder.ById.TryGetValue((int)id, out sample) && sample.Valid ? sample : null;
        }

        int Record(Sample sample)
        {
            int index = Decoder.Samples.IndexOf(sample);
            if (index < 0 || !sample.Valid) throw new InvalidDataException("当前音色条目不可用。");
            return Bin.Int(Bytes, 20) + index * RecordSize;
        }

        public int RawVolume(Sample sample) { return Bytes[Record(sample) + 24]; }
        public int RawPan(Sample sample) { return Bytes[Record(sample) + 25]; }

        public bool SetMix(Sample sample, int volume, int pan)
        {
            if (volume < 0 || volume > 127 || pan < 0 || pan > 127)
                throw new InvalidDataException("VA3 音量和声像范围是 0–127。");
            int record = Record(sample);
            if (Bytes[record + 24] == volume && Bytes[record + 25] == pan) return false;
            var bytes = (byte[])Bytes.Clone();
            bytes[record + 24] = (byte)volume;
            bytes[record + 25] = (byte)pan;
            Reload(bytes);
            Dirty = true;
            return true;
        }

        public void Replace(Sample sample, Pcm pcm)
        {
            if (pcm.Frames == 0 || pcm.Rate < 8000 || pcm.Rate > (modern ? 192000 : 96000))
                throw new InvalidDataException("WAV 无有效音频，或采样率超出该音色库支持范围。");
            int record = Record(sample), table = Bin.Int(Bytes, 20), payload = Bin.Int(Bytes, 24);
            int start = sample.Offset;
            // Banks align payload-relative offsets to 16 bytes. Keep the original suffix,
            // including any partial last sample, at the same distance from the end of the file.
            int end = start + Math.Min(Align(sample.Size), Bytes.Length - start);
            for (int i = 0; i < Decoder.Samples.Count; i++)
            {
                int p = table + i * RecordSize;
                if (p == record) continue;
                long offset = (long)payload + Bin.Int(Bytes, p);
                if (offset < end && offset + Math.Max(0, Bin.Int(Bytes, p + 4)) > start)
                    throw new InvalidDataException("这个 VA3 有重叠的音色数据，无法单独替换该条目。");
            }

            byte[] encoded = Adpcm.Encode(pcm);
            int delta = Align(encoded.Length) - (end - start);
            var output = new byte[checked(Bytes.Length + delta)];
            Buffer.BlockCopy(Bytes, 0, output, 0, start);
            Buffer.BlockCopy(encoded, 0, output, start, encoded.Length);
            Buffer.BlockCopy(Bytes, end, output, end + delta, Bytes.Length - end);
            for (int i = 0; i < Decoder.Samples.Count; i++)
            {
                int p = table + i * RecordSize;
                int offset = Bin.Int(Bytes, p);
                if ((long)payload + offset >= end) Sequence.Write(output, p, (uint)checked(offset + delta));
            }
            uint size = (uint)encoded.Length;
            uint oldSize = Bin.UInt(Bytes, record + 4), oldLoopEnd = Bin.UInt(Bytes, record + 20);
            uint noLoop = 0;
            if (Bin.UInt(Bytes, record + 16) == 0)
            {
                if (oldLoopEnd == oldSize + 32L) noLoop = size + 32;
                else if (oldLoopEnd == 4L * oldSize) noLoop = 4 * size;
                else if (oldLoopEnd == oldSize) noLoop = size;
            }
            Sequence.Write(output, record + 4, size);
            Sequence.WriteShort(output, record + 8, (uint)pcm.Channels);
            Sequence.Write(output, record + 12, (uint)pcm.Rate);
            Sequence.Write(output, record + 16, 0);
            Sequence.Write(output, record + 20, noLoop);
            Reload(output);
            Dirty = true;
        }

        static int Align(int size) { return checked(size + 15) & ~15; }

        public void Export(string path)
        {
            if (!String.Equals(Path.GetExtension(path), ".va3", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请使用 .va3 扩展名。");
            if (Source != null && String.Equals(Source, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请另存 VA3 副本，保留原音色库。");
            Editor.WriteFileAtomically(path, Bytes);
            Dirty = false;
        }
    }
}
