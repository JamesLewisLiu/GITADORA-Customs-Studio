using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomProjectAudio
    {
        internal static void MaskUnresolved(Document document, ProjectDiagnostic[] missing)
        {
            foreach (var item in missing.Where(d => d.Part >= 0))
            {
                var chart = document.Sequence.Blocks.Single(b => b.Editable && b.Part == item.Part && b.Level == item.Level);
                var note = Find(chart, item, (uint)item.Id);
                if (note == null || (document.SoundBanks[chart.Strings ? 1 : 0] != null &&
                    document.SoundBanks[chart.Strings ? 1 : 0].Find((uint)item.Id) != null)) continue;
                Replace(chart, note, 0, item.Automatic ? (byte)0 : chart.Volume(note));
            }
        }

        internal static void Repair(CustomProject project, string reference, string audio)
        {
            var document = project.Document;
            var affected = project.Settings.Diagnostics.Where(d => d.Replacement == null &&
                d.Reference.Equals(reference, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (affected.Length == 0) throw new InvalidDataException("没有此缺音引用。");
            if (affected.Any(d => d.Part < 0)) throw new InvalidDataException("此引用用于伴奏，请重新指定项目底轨。");
            var plan = affected.Select(item =>
            {
                var chart = document.Sequence.Blocks.SingleOrDefault(b => b.Editable && b.Part == item.Part && b.Level == item.Level);
                var notes = chart == null ? new Event[0] : Matches(chart, item, 0).Take(2).ToArray();
                if (notes.Length != 1) throw new InvalidDataException("缺音位置已编辑或存在重叠：" + item.Source + " / " + item.Measure);
                return new { Item = item, Chart = chart, Note = notes[0] };
            }).ToArray();
            if (plan.Select(p => p.Note).Distinct().Count() != plan.Length) throw new InvalidDataException("缺音位置存在重叠，无法自动匹配。");
            Pcm pcm = DtxAudioDecoder.Read(audio);
            if (pcm.Frames == 0) throw new InvalidDataException("音源为空。");
            var banks = (SoundBank[])document.SoundBanks.Clone();
            var ids = new Dictionary<ProjectDiagnostic, int>();
            foreach (var family in plan.GroupBy(p => new { Family = p.Chart.Strings ? 1 : 0,
                Volume = p.Item.BankVolume ?? 127, Pan = p.Item.Pan }))
            {
                int index = family.Key.Family;
                var existing = banks[index];
                var present = new HashSet<int>(existing == null ? Enumerable.Empty<int>() : existing.Decoder.Samples.Select(s => s.Id));
                int id = Enumerable.Range(1, 0xffef).First(i => !present.Contains(i));
                var sample = new DtxAudio.Sample { Id = id, Pan = family.Key.Pan, Volume = family.Key.Volume,
                    Name = Path.GetFileNameWithoutExtension(audio), Pcm = pcm };
                banks[index] = new SoundBank(Append(existing, sample, index == 1), true, index == 1 ? "strings.va3" : "drum.va3");
                foreach (var change in family) ids.Add(change.Item, id);
            }
            string relative = CustomProject.CopyAsset(project.Root, audio, "replacement");
            foreach (var family in plan.GroupBy(p => p.Chart.Strings ? 1 : 0))
            {
                document.SoundBanks[family.Key] = banks[family.Key];
                foreach (var change in family)
                {
                    Replace(change.Chart, change.Note, (uint)ids[change.Item], (byte)change.Item.Volume);
                    change.Item.Replacement = relative;
                }
            }
        }

        static Event Find(SequenceBlock chart, ProjectDiagnostic item, uint id)
        {
            return Matches(chart, item, id).FirstOrDefault();
        }

        static IEnumerable<Event> Matches(SequenceBlock chart, ProjectDiagnostic item, uint id)
        {
            return chart.Events.Where(e => e.Tick == item.Tick && chart.IsNote(e) && chart.Auto(e) == item.Automatic &&
                (item.Automatic || chart.Lane(e) == item.Lane) && chart.Sound(e) == id);
        }

        static void Replace(SequenceBlock chart, Event note, uint id, byte volume)
        {
            var replacement = new Event((byte[])note.Bytes.Clone());
            Sequence.Write(replacement.Bytes, 32, id);
            replacement.Bytes[45] = volume;
            chart.Events = chart.Replace(note, replacement);
        }

        internal static byte[] Append(SoundBank bank, DtxAudio.Sample sample, bool strings, bool modern = true)
        {
            // The IFS and loose VA3 readers accept members up to 64 MiB.
            long encoded = (sample.Pcm.Samples.LongLength + 1) / 2;
            long originalLength = bank == null ? 84 : bank.Bytes.Length;
            int payloadStart = bank == null ? 84 : Bin.Int(bank.Bytes, 24);
            long alignedLength = (originalLength - payloadStart + 15) & ~15L;
            if (payloadStart + 64 + alignedLength + ((encoded + 15) & ~15L) > 64L * 1024 * 1024)
                throw new InvalidDataException("添加后 VA3 将超过 64 MiB，请缩短音色长度。");
            byte[] fresh = DtxAudio.CreateBank(new[] { sample }, strings);
            if (bank == null) return fresh;
            byte[] original = modern ? CustomNativeVolume.ModernizeBank(bank.Bytes) : bank.Bytes;
            int count = Bin.Int(original, 8), directory = Bin.Int(original, 20), payload = Bin.Int(original, 24);
            int record = directory + count * 64;
            int length = original.Length - payload;
            int aligned = checked((length + 15) & ~15);
            int next = Bin.Int(fresh, 24);
            var result = new byte[checked(payload + 64 + aligned + fresh.Length - next)];
            Buffer.BlockCopy(original, 0, result, 0, record);
            // The original final record may lack up to 16 bytes of trailing padding.
            // Keep its effective size when the new record follows it.
            var last = bank.Decoder.Samples[count - 1];
            if (last.Valid && Bin.Int(original, record - 64 + 4) > last.Size)
                Sequence.Write(result, record - 64 + 4, (uint)last.Size);
            Buffer.BlockCopy(original, record, result, record + 64, payload - record);
            Buffer.BlockCopy(original, payload, result, payload + 64, length);
            Buffer.BlockCopy(fresh, Bin.Int(fresh, 20), result, record, 64);
            Buffer.BlockCopy(fresh, next, result, payload + 64 + aligned, fresh.Length - next);
            Sequence.Write(result, 8, (uint)(count + 1));
            Sequence.Write(result, 24, (uint)(payload + 64));
            Sequence.Write(result, record, (uint)aligned);
            return result;
        }
    }
}
