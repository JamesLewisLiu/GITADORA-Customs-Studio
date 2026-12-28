using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using Classic = GfdmAudio;
using Modern = GitadoraAudio;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        static readonly Regex audioIfsName = new Regex(@"^(m[0-9]{4})_(bgm|seq(?:-p0)?)\.ifs$", RegexOptions.IgnoreCase);
        static readonly Regex audioMemberName = new Regex(@"^(?:bgm([0-9]{4})[d_][g_][b_]k(?:_xg)?\.bin|spu([0-9]{4})[dg]\.va3)$",
            RegexOptions.IgnoreCase);
        Modern.Asset activeIfsBacking;
        bool useIfsBacking;

        static IEnumerable<string> AudioIfsPaths(string[] selected)
        {
            var paths = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
            foreach (string path in selected) yield return path;
            foreach (string path in selected)
            {
                var match = audioIfsName.Match(Path.GetFileName(path));
                if (!match.Success) continue;
                string folder = Path.GetDirectoryName(path), song = match.Groups[1].Value;
                bool bgm = match.Groups[2].Value.Equals("bgm", StringComparison.OrdinalIgnoreCase);
                if (selected.Length > 1 && bgm) continue;
                var suffixes = selected.Length == 1 ? new[] { "_bgm", "_seq", "_seq-p0" } : new[] { "_seq", "_seq-p0" };
                foreach (string suffix in suffixes)
                {
                    string companion = Path.Combine(folder, song + suffix + ".ifs");
                    if (paths.Add(companion) && File.Exists(companion)) yield return companion;
                }
            }
        }

        void AttachIfsAudio(string[] selected)
        {
            var paths = selected.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var members = new Dictionary<string, Modern.Asset>(StringComparer.OrdinalIgnoreCase);
            var songs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in AudioIfsPaths(paths))
            {
                if (Modern.Ifs.Placeholder(path)) continue;
                foreach (var asset in Modern.Ifs.Members(path))
                {
                    string name = Path.GetFileName(asset.Name);
                    var match = audioMemberName.Match(name);
                    if (!match.Success) continue;
                    songs.Add(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
                    if (!members.ContainsKey(name)) members.Add(name, asset);
                }
            }
            if (songs.Count == 0) throw new InvalidDataException("所选 IFS 中没有 BGM 或 VA3 音色库。");
            if (songs.Count != 1) throw new InvalidDataException("请选择同一曲目的 BGM 和 SEQ IFS。");
            string song = songs.Single();
            Func<string, Modern.Asset> find = name =>
            {
                Modern.Asset asset;
                return members.TryGetValue(name, out asset) ? asset : null;
            };
            Func<string, Modern.Asset> bgmFor = suffix => find("bgm" + song + suffix + "_xg.bin") ?? find("bgm" + song + suffix + ".bin");
            var fullMix = bgmFor("___k");
            Func<SequenceBlock, Modern.Asset> resolveBacking = block => bgmFor(BackingSuffix(block)) ?? fullMix;
            var editable = doc.Sequence.Blocks.Where(block => block.Editable).ToArray();
            var backing = resolveBacking(chart);
            var firstBacking = backing ?? editable.Select(resolveBacking).FirstOrDefault(asset => asset != null);
            var pcm = firstBacking == null ? null : Classic.Adpcm.ReadBgm(firstBacking.Read());
            var banks = new SoundBank[doc.SoundBanks.Length];
            foreach (int index in editable.Select(block => block.Strings ? 1 : 0).Distinct())
            {
                var asset = find("spu" + song + (index == 1 ? "g.va3" : "d.va3"));
                if (asset == null) continue;
                var bank = new SoundBank(asset.Read(), true, Path.GetFileName(asset.Name));
                if (!bank.Decoder.Samples.Any(sample => sample.Valid))
                    throw new InvalidDataException(bank.Name + " 没有可用音色。");
                banks[index] = bank;
            }
            if (firstBacking == null && banks.All(bank => bank == null))
                throw new InvalidDataException("所选 IFS 中没有适用于这份谱面的伴奏或音色库。");
            if (banks.Where((bank, index) => bank != null && doc.SoundBanks[index] != null && doc.SoundBanks[index].Dirty).Any() &&
                CustomLocalization.Message(window, "当前 VA3 有未导出的修改。放弃修改并导入 IFS 音色库？", "未导出的音色库",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;

            Pause();
            SoundBankChanged();
            var imported = new List<string>();
            for (int i = 0; i < banks.Length; i++)
            {
                if (banks[i] == null) continue;
                doc.SoundBanks[i] = banks[i];
                imported.Add(banks[i].Name);
            }
            if (firstBacking != null)
            {
                doc.IfsBacking = resolveBacking;
                doc.BaseBacking = fullMix == null ? null : (Func<byte[]>)fullMix.Read;
                SetIfsBacking(backing, pcm);
                imported.Insert(0, backing == null ? "其他轨道的 BGM" : Path.GetFileName(backing.Name));
                UpdateScroll();
            }
            Button("backing").IsEnabled = HasBacking();
            Status("已从 IFS 导入 " + String.Join("、", imported) + "。");
        }

        bool HasBacking()
        {
            return chart != null && ((doc.IfsBacking != null && doc.IfsBacking(chart) != null) ||
                doc.ImportedBackingFor(chart) != null || (doc.Backing != null && doc.Backing(chart) != null));
        }

        void RestoreIfsBacking()
        {
            var asset = doc.IfsBacking(chart);
            if (!useIfsBacking || asset != activeIfsBacking) SetIfsBacking(asset);
        }

        void SetIfsBacking(Modern.Asset asset, Classic.Pcm pcm = null)
        {
            CloseAudio();
            externalBacking = null;
            useIfsBacking = true;
            if (asset == null)
            {
                if (doc.ImportedBacking != null) LoadImportedBacking();
                return;
            }
            backingAudio.Load(pcm ?? Classic.Adpcm.ReadBgm(asset.Read()));
            activeIfsBacking = asset;
            Text("audioName", asset.Source);
        }
    }
}
