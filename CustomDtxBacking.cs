using System;
using System.Collections.Generic;
using System.Linq;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomDtxBacking
    {
        internal const string ReconstructionWarning = "各乐器使用独立减乐器伴奏；对应混音保留原伴奏，其余 BGM 组合由键音分轨差分重建，请试听。可在项目设置指定统一纯底轨。";

        internal static Pcm[] Sources(IEnumerable<Document> documents)
        {
            var result = new Pcm[3];
            foreach (var document in documents)
                for (int part = 0; part < result.Length; part++)
                {
                    var pcm = document.ImportedPartBackings[part];
                    if (pcm == null) continue;
                    if (result[part] != null && !Equal(result[part], pcm))
                        throw new System.IO.InvalidDataException("同一乐器存在不同伴奏：" + CustomPackage.Parts[part]);
                    result[part] = pcm;
                }
            return result;
        }

        internal static bool Equal(Pcm a, Pcm b)
        {
            if (a == b) return true;
            if (a == null || b == null || a.Rate != b.Rate || a.Channels != b.Channels || a.Samples.Length != b.Samples.Length)
                return false;
            for (int i = 0; i < a.Samples.Length; i++)
                if (a.Samples[i] != b.Samples[i]) return false;
            return true;
        }

        internal static Pcm Variant(Pcm[] sources, Pcm[] stems, int mask, IList<string> warnings)
        {
            // A DTX accompaniment for part p contains the other instruments.
            // Choose the closest supplied mix, then add/subtract only changed stems.
            int part = Enumerable.Range(0, 3).Where(p => sources[p] != null)
                .OrderBy(p => Bits(((7 ^ (1 << p)) ^ mask))).First();
            int supplied = 7 ^ (1 << part);
            var inputs = new List<Tuple<Pcm, double>> { Tuple.Create(sources[part], 1.0) };
            int frames = (int)Math.Ceiling(sources.Concat(stems).Where(pcm => pcm != null).Max(pcm => pcm.Frames * 48000.0 / pcm.Rate));
            if (frames > 30 * 1024 * 1024) throw new System.IO.InvalidDataException("分乐器伴奏长度超出范围。");
            for (int instrument = 0; instrument < 3; instrument++)
            {
                int bit = 1 << instrument;
                if ((supplied & bit) == (mask & bit)) continue;
                if (stems[instrument] == null)
                {
                    string warning = "重建 BGM 缺少 " + CustomPackage.Parts[instrument] + " 键音分轨，请提供统一纯底轨。";
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                    continue;
                }
                inputs.Add(Tuple.Create(stems[instrument], (mask & bit) == 0 ? -1.0 : 1.0));
            }
            return CustomAudio.MixPadded(Math.Max(1, frames), inputs.ToArray());
        }

        static int Bits(int value) { return (value & 1) + ((value >> 1) & 1) + ((value >> 2) & 1); }

        internal static Pcm Delay(Pcm pcm, int milliseconds)
        {
            if (pcm == null || milliseconds == 0) return pcm;
            int start = checked((int)Math.Round(milliseconds * pcm.Rate / 1000.0) * pcm.Channels);
            var samples = new short[checked(pcm.Samples.Length + start)];
            Array.Copy(pcm.Samples, 0, samples, start, pcm.Samples.Length);
            return new Pcm(samples, pcm.Rate, pcm.Channels);
        }
    }
}
