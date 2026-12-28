using System;
using System.IO;

namespace GfdmChartEditor
{
    static class DrumSounds
    {
        // SQ3 drum event lane IDs: HH, SN, BD, HT, LT, RC, LC, FT, LP.
        static readonly int[] SampleIds = { 102, 40, 36, 50, 47, 53, 49, 43, 104 };
        static readonly Lazy<byte[]> bank = new Lazy<byte[]>(() =>
        {
            using (var input = typeof(DrumSounds).Assembly.GetManifestResourceStream("audio.dmxg_dflt.va3"))
            using (var output = new MemoryStream())
            {
                if (input == null) return null;
                input.CopyTo(output);
                return output.ToArray();
            }
        });

        public static byte[] Bank { get { return bank.Value; } }
        public static int Id(int lane) { return lane >= 0 && lane < SampleIds.Length ? SampleIds[lane] : -1; }
    }
}
