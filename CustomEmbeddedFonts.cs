using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace GfdmChartEditor
{
    // Fonts are private to Studio. No system installation or font registration is needed.
    static class CustomEmbeddedFonts
    {
        static readonly Dictionary<string, string> Targets = new Dictionary<string, string>(StringComparer.Ordinal);

        internal static string SourceHan(string region)
        {
            if (region != "CN" && region != "TW" && region != "KR") throw new ArgumentException("Unknown font region.", "region");
            lock (Targets)
            {
                string target;
                if (Targets.TryGetValue(region, out target)) return target;
                string filename = "SourceHanSans" + region + "-Regular.otf";
                using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("fonts." + filename))
                {
                    if (source == null) throw new InvalidDataException("Missing embedded font: " + filename);
                    target = CacheFont(source, filename) + "#Source Han Sans " + region;
                }
                Targets.Add(region, target);
                return target;
            }
        }

        static string CacheFont(Stream source, string filename)
        {
            string hash = Hash(source);
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Gitadora-Customs-Studio", "fonts", hash);
            string path = Path.Combine(directory, filename);
            if (!Matches(path, hash))
            {
                Directory.CreateDirectory(directory);
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    source.Position = 0;
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { source.CopyTo(stream); stream.Flush(true); }
                    try
                    {
                        if (File.Exists(path)) File.Replace(temporary, path, null);
                        else File.Move(temporary, path);
                    }
                    catch (IOException) { if (!Matches(path, hash)) throw; }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return new Uri(directory + Path.DirectorySeparatorChar).AbsoluteUri;
        }

        static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        static bool Matches(string path, string hash)
        {
            if (!File.Exists(path)) return false;
            using (var stream = File.OpenRead(path)) return Hash(stream) == hash;
        }
    }
}
