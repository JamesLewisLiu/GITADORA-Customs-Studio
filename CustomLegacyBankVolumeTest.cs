using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomLegacyBankVolumeTest
    {
        // Independent expected values transcribed from the bound M32-007 native legacy-volume table.
        static readonly byte[] ExpectedLevels = {
            0,14,21,28,33,37,41,44,47,50,53,55,57,59,61,63,65,66,67,68,69,70,71,71,72,72,73,73,74,74,75,75,
            76,76,77,77,78,78,79,79,80,80,81,81,82,82,82,83,83,83,84,84,84,85,85,85,86,86,86,87,87,87,88,88,
            88,88,89,89,89,89,90,90,90,90,91,91,91,91,92,92,92,92,92,93,93,93,93,93,94,94,94,94,95,95,95,95,
            95,96,96,96,96,96,97,97,97,97,97,97,98,98,98,98,98,98,98,98,99,99,99,99,99,99,99,99,100,100,100,100
        };

        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Legacy-bank volume test output already exists: " + root);
            Directory.CreateDirectory(root);
            Check(ExpectedLevels.Length == 128 && ExpectedLevels[0] == 0 && ExpectedLevels[64] == 88 && ExpectedLevels[127] == 100,
                "Legacy table anchors are incorrect");
            foreach (byte version in new byte[] { 0, 1 }) AllLevelsAndLoops(root, version);
            var modern = DtxAudio.CreateBank(new[] { Voice(9, 127, 8000) }, true);
            Check(Object.ReferenceEquals(CustomNativeVolume.ModernizeBank(modern), modern), "A v2 bank was copied or converted again");
            ReuseAndAppend(root);
            Repair(root);
            Console.WriteLine("PASS legacy VA3 all 128 gains in v0/v1, independent loop offsets/no-loop sentinels, v2 identity, GDXG aliases/pan/id/flags/PCM preservation, no-addition ID reuse, true append and missing-sound repair");
        }

        static DtxAudio.Sample Voice(int id, int volume, short amplitude)
        {
            return new DtxAudio.Sample { Id = id, Volume = volume, Pan = 64, Name = "voice",
                Pcm = new Pcm(Enumerable.Repeat(amplitude, 1024).ToArray(), 48000, 1) };
        }

        static byte[] Legacy(byte version, DtxAudio.Sample[] voices)
        {
            byte[] fresh = DtxAudio.CreateBank(voices, true);
            const int padding = 12;
            var result = new byte[fresh.Length + padding];
            Buffer.BlockCopy(fresh, 0, result, 0, 84);
            Buffer.BlockCopy(fresh, 84, result, 84 + padding, fresh.Length - 84);
            Sequence.Write(result, 20, 96);
            Sequence.Write(result, 24, (uint)(Bin.Int(fresh, 24) + padding));
            Encoding.ASCII.GetBytes("GDXG", 0, 4, result, 64);
            result[7] = version;
            Sequence.WriteShort(result, 80, (uint)voices[0].Id);
            Sequence.WriteShort(result, 82, (uint)voices[voices.Length / 2].Id);
            Sequence.WriteShort(result, 84, (uint)voices.Last().Id);
            for (int index = 86; index < 96; index++) result[index] = 0xa5;
            return result;
        }

        static void AllLevelsAndLoops(string root, byte version)
        {
            byte[] source = Legacy(version, Enumerable.Range(0, 128).Select(raw =>
            {
                var voice = Voice(raw + 1, raw, (short)(8000 + raw));
                voice.Pan = (raw * 13) % 128;
                return voice;
            }).ToArray());
            int directory = Bin.Int(source, 20), payload = Bin.Int(source, 24);
            uint size = Bin.UInt(source, directory + 4);
            uint[][] loopCases = { new uint[] { 0, 0 }, new uint[] { 0, size }, new uint[] { 0, size + 32 },
                new uint[] { 0, size * 4 }, new uint[] { 32, size + 32 }, new uint[] { 64, 160 },
                new uint[] { 1, size + 64 }, new uint[] { 16, 31 }, new uint[] { 0, size + 1 } };
            uint[][] expectedV0 = { new uint[] { 0, 0 }, new uint[] { 0, 0 }, new uint[] { 0, 0 }, new uint[] { 0, 0 },
                new uint[] { 0, size + 1 }, new uint[] { 32, 128 }, new uint[] { 1, size }, new uint[] { 16, 31 }, new uint[] { 0, size - 31 } };
            uint[][] expectedV1 = { new uint[] { 0, 0 }, new uint[] { 0, 0 }, new uint[] { 0, 0 }, new uint[] { 0, 0 },
                new uint[] { 32, size }, new uint[] { 64, 160 }, new uint[] { 1, size }, new uint[] { 16, 31 }, new uint[] { 0, size + 1 } };
            for (int raw = 0; raw < 128; raw++)
            {
                int record = directory + 64 * raw;
                var loops = loopCases[raw % loopCases.Length];
                Sequence.Write(source, record + 16, loops[0]);
                Sequence.Write(source, record + 20, loops[1]);
            }
            string before = Sha(source), body = Sha(source.Skip(payload).ToArray());
            byte[] upgraded = CustomNativeVolume.ModernizeBank(source);
            Check(!Object.ReferenceEquals(upgraded, source) && source[7] == version && upgraded[7] == 2 && upgraded.Length == source.Length &&
                Sha(source) == before && Sha(upgraded.Skip(payload).ToArray()) == body, "Legacy modernization changed source bytes or PCM payload");
            Check(source.Skip(80).Take(6).SequenceEqual(upgraded.Skip(80).Take(6)) && upgraded[81] == 0,
                "Legacy modernization rewrote GDXG aliases, including byte 81");
            for (int raw = 0; raw < 128; raw++)
            {
                int record = directory + 64 * raw;
                double expectedAmplitude = ExpectedLevels[raw] * ExpectedLevels[raw] / 16129.0;
                var loops = (version == 0 ? expectedV0 : expectedV1)[raw % loopCases.Length];
                Check(upgraded[record + 24] == ExpectedLevels[raw] &&
                    Math.Abs(CustomNativeVolume.BankAmplitude(source, raw) - expectedAmplitude) < 1e-14 &&
                    Math.Abs(CustomNativeVolume.BankAmplitude(upgraded, upgraded[record + 24]) - expectedAmplitude) < 1e-14,
                    "Legacy v" + version + " gain changed at raw index " + raw);
                Check(Bin.UInt(upgraded, record + 16) == loops[0] && Bin.UInt(upgraded, record + 20) == loops[1],
                    "Legacy v" + version + " loop changed at raw index " + raw);
                var originalLoop = LoadedLoop(source, record);
                var nextLoop = LoadedLoop(upgraded, record);
                Check(originalLoop.Equals(nextLoop), "Legacy v" + version + " loop semantics changed when v2 reloads the serialized bank at raw index " + raw);
            }
            for (int index = 0; index < source.Length; index++)
            {
                int relative = index - directory;
                bool allowed = index == 7 || relative >= 0 && relative < 128 * 64 && relative % 64 >= 16 && relative % 64 <= 24;
                Check(allowed || source[index] == upgraded[index], "Modernization changed pan/id/flags/name/format/offset/header at byte " + index);
            }
            var beforeBank = new SoundBank(source, true, "old.va3");
            var afterBank = new SoundBank(upgraded, true, "modern.va3");
            foreach (uint alias in new uint[] { 0xfff0, 0xfff1, 0xfff2 })
                Check(beforeBank.Find(alias).Id == afterBank.Find(alias).Id, "Modernization changed a GDXG alias target");
            Check(Object.ReferenceEquals(CustomNativeVolume.ModernizeBank(upgraded), upgraded), "A modernized bank was converted twice");
            File.WriteAllBytes(Path.Combine(root, "legacy-v" + version + ".va3"), source);
            File.WriteAllBytes(Path.Combine(root, "modern-v" + version + ".va3"), upgraded);
        }

        static Tuple<uint, uint, bool> LoadedLoop(byte[] bank, int record)
        {
            uint size = Bin.UInt(bank, record + 4), first = Bin.UInt(bank, record + 16), last = Bin.UInt(bank, record + 20);
            if (first == 0 && (last == size || (ulong)last == (ulong)size + 32 || (ulong)last == (ulong)size * 4)) last = 0;
            if (bank[7] == 0)
            {
                if (first >= 32) first -= 32;
                if (last >= 32) last -= 32;
            }
            last = Math.Min(last, size);
            return Tuple.Create(first, last, first == 0 ? last != 0 : first != last);
        }

        static SoundBank Append(SoundBank original, SoundBank incoming, out Dictionary<uint, uint> map)
        {
            var method = typeof(CustomProject).GetMethod("AppendBank", BindingFlags.Static | BindingFlags.NonPublic);
            object[] args = { original, incoming, true, new HashSet<uint>(incoming.Decoder.Samples.Select(sample => (uint)sample.Id)), null };
            try
            {
                var result = (SoundBank)method.Invoke(null, args);
                map = (Dictionary<uint, uint>)args[4];
                return result;
            }
            catch (TargetInvocationException error) { throw error.InnerException; }
        }

        static void ReuseAndAppend(string root)
        {
            var shared = Voice(9, 64, 8000);
            byte[] bytes = Legacy(0, new[] { shared });
            int record = Bin.Int(bytes, 20);
            Sequence.Write(bytes, record + 20, Bin.UInt(bytes, record + 4)); // Old sentinel represents no loop.
            string sourceHash = Sha(bytes);
            var original = new SoundBank(bytes, true, "original.va3");
            var incoming = new SoundBank(DtxAudio.CreateBank(new[] { Voice(10, 88, 8000) }, true), true, "incoming.va3");
            Dictionary<uint, uint> map;
            var reused = Append(original, incoming, out map);
            Check(Object.ReferenceEquals(reused, original) && map[10] == 9 && original.Bytes[7] == 0 && Sha(bytes) == sourceHash,
                "Equivalent legacy raw64 and modern raw88 did not reuse the original ID/bank without a new resource");

            bytes = Legacy(0, new[] { shared });
            record = Bin.Int(bytes, 20);
            Sequence.Write(bytes, record + 16, 64);
            Sequence.Write(bytes, record + 20, 160);
            original = new SoundBank(bytes, true, "original-loop.va3");
            sourceHash = Sha(bytes);
            var oldWave = original.Decoder.Decode(original.Find(9)).Samples;
            incoming = new SoundBank(DtxAudio.CreateBank(new[] { Voice(10, 127, 12000) }, true), true, "added.va3");
            var appended = Append(original, incoming, out map);
            int updated = Bin.Int(appended.Bytes, 20) + appended.Decoder.Samples.IndexOf(appended.Find(9)) * 64;
            Check(!Object.ReferenceEquals(appended, original) && appended.Bytes[7] == 2 && appended.Decoder.Samples.Count == 2 &&
                appended.RawVolume(appended.Find(9)) == 88 && Math.Abs(CustomNativeVolume.BankAmplitude(appended.Bytes, appended.RawVolume(appended.Find(9))) - 7744.0 / 16129) < 1e-14 &&
                appended.RawVolume(appended.Find(map[10])) == 127 && CustomNativeVolume.BankAmplitude(appended.Bytes, 127) == 1 &&
                Bin.UInt(appended.Bytes, updated + 16) == 32 && Bin.UInt(appended.Bytes, updated + 20) == 128 &&
                appended.Decoder.Decode(appended.Find(9)).Samples.SequenceEqual(oldWave) && Sha(bytes) == sourceHash,
                "True addition failed to modernize the target while preserving its old gain/loop/PCM or the new unity voice");
            Check(bytes.Skip(80).Take(6).SequenceEqual(appended.Bytes.Skip(80).Take(6)), "Appending a voice changed GDXG alias bytes");
            File.WriteAllBytes(Path.Combine(root, "appended.va3"), appended.Bytes);
        }

        static void Repair(string root)
        {
            string projectRoot = Path.Combine(root, "repair-project");
            Directory.CreateDirectory(projectRoot);
            string wave = Path.Combine(root, "replacement.wav");
            Voice(1, 127, 12000).Pcm.WriteWave(wave);
            var sequence = Sequence.New(true, 1, 20097, 120, 4, false);
            var chart = sequence.Blocks.Single(block => block.Editable);
            chart.Events = chart.Replace(null, chart.Edit(null, 150, 1, false, 0, 127, 30, 0, WailDirection.None, new BeatGrid(sequence, chart)));
            byte[] bytes = Legacy(1, new[] { Voice(9, 64, 8000) });
            int record = Bin.Int(bytes, 20);
            Sequence.Write(bytes, record + 16, 64);
            Sequence.Write(bytes, record + 20, 160);
            string before = Sha(bytes);
            var document = new Document { Sequence = sequence };
            document.SoundBanks[1] = new SoundBank(bytes, true, "legacy-repair.va3");
            var diagnostic = new ProjectDiagnostic { Source = "source.dtx", Reference = "ZZ", Part = 1, Level = chart.Level,
                Tick = 150, Lane = 1, Id = 77, Volume = 127, BankVolume = 90, Pan = 64 };
            var project = new CustomProject(projectRoot, new ProjectSettings { TargetId = 20097,
                DtxVolumeEncoding = CustomNativeVolume.CurrentEncoding, Diagnostics = new[] { diagnostic } }, document, null, null, false);
            CustomProjectAudio.Repair(project, "ZZ", wave);
            var bank = document.SoundBanks[1];
            var note = chart.Events.Single(chart.IsNote);
            var sample = bank.Find(chart.Sound(note));
            int oldRecord = Bin.Int(bank.Bytes, 20) + bank.Decoder.Samples.IndexOf(bank.Find(9)) * 64;
            Check(bank.Bytes[7] == 2 && bank.RawVolume(bank.Find(9)) == 88 && bank.RawVolume(sample) == 90 && chart.Volume(note) == 127 &&
                Bin.UInt(bank.Bytes, oldRecord + 16) == 64 && Bin.UInt(bank.Bytes, oldRecord + 20) == 160 &&
                diagnostic.Replacement != null && Sha(bytes) == before, "Repair into a legacy target lost the old gain/loop or new source gain");
        }

        static string Sha(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)); }

        static void Check(bool value, string message)
        { if (!value) throw new InvalidDataException(message); }
    }
}
