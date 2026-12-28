using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GfdmChartEditor
{
    static class CustomEditMedia
    {
        internal static Dictionary<string, byte[]> Files(CustomProject project, bool reuseSaved = false, bool reuseBacking = false)
        {
            var settings = project.Settings;
            string id = settings.TargetId.ToString(CultureInfo.InvariantCulture);
            var files = new Dictionary<string, byte[]>();
            var banks = new Dictionary<string, byte[]>();
            for (int family = 0; family < 2; family++)
                if (settings.EditSoundBanks != null && settings.EditSoundBanks.Length > family && settings.EditSoundBanks[family])
                {
                    var bank = project.Document.SoundBanks[family];
                    if (bank == null) throw new InvalidDataException("EDIT 新增音色库缺失。");
                    banks.Add("spu" + id + (family == 0 ? "d" : "g") + ".va3", bank.Bytes);
                }
            if (banks.Count != 0) files.Add("m" + id + "_seq.ifs", GitadoraAudio.CustomArchives.CreateIfs(banks));
            if (settings.EditBgmChanged)
            {
                string name = "m" + id + "_bgm.ifs";
                string existing = Path.Combine(project.Root, name);
                if ((reuseBacking || (reuseSaved && !project.HasChanges())) && File.Exists(existing)) files.Add(name, File.ReadAllBytes(existing));
                else
                {
                    var options = new PackageOptions { MusicId = settings.TargetId, Title = settings.Title, Artist = settings.Artist,
                        Preview = project.Asset(settings.Preview), PreviewStart = settings.PreviewStart,
                        Difficulty = settings.Ratings.ToDictionary(part => part.Key, part => new Dictionary<string, int>(part.Value)) };
                    var built = CustomPackage.BuildFiles(new[] { project.Document }, options, true);
                    files.Add(name, GitadoraAudio.CustomArchives.CreateIfs(built.Where(pair => pair.Key.EndsWith(".bin", StringComparison.Ordinal))
                        .ToDictionary(pair => pair.Key, pair => pair.Value)));
                }
            }
            return files;
        }
    }
}
