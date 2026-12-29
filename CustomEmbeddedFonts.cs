using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;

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
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Gitadora-Customs-Studio", "fonts");
                string path = Extract(region, root);
                target = new Uri(Path.GetDirectoryName(path) + Path.DirectorySeparatorChar).AbsoluteUri + "#Source Han Sans " + region;
                Targets.Add(region, target);
                return target;
            }
        }

        internal static string Extract(string region, string root)
        {
            string filename = "SourceHanSans" + region + "-Regular.otf";
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("fonts." + filename + ".deflate"))
            {
                if (source == null) throw new InvalidDataException("Missing embedded font: " + filename);
                return CacheFont(source, filename, root);
            }
        }

        static string CacheFont(Stream source, string filename, string root)
        {
            var digest = new byte[32];
            if (source.Read(digest, 0, digest.Length) != digest.Length)
                throw new InvalidDataException("Incomplete embedded font: " + filename);
            string hash = BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
            string directory = Path.Combine(root, hash);
            string path = Path.Combine(directory, filename);
            if (!Matches(path, hash))
            {
                Directory.CreateDirectory(directory);
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var expanded = new DeflateStream(source, CompressionMode.Decompress, true))
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { expanded.CopyTo(stream); stream.Flush(true); }
                    if (!Matches(temporary, hash)) throw new InvalidDataException("Invalid embedded font: " + filename);
                    try
                    {
                        if (File.Exists(path)) File.Replace(temporary, path, null);
                        else File.Move(temporary, path);
                    }
                    catch (IOException) { if (!Matches(path, hash)) throw; }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return path;
        }

        static bool Matches(string path, string hash)
        {
            if (!File.Exists(path)) return false;
            return CustomProject.ShaFile(path) == hash;
        }
    }
}
