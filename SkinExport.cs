using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class SkinExport
    {
        [STAThread]
        public static int Main(string[] args)
        {
            string classicRoot = Catalog.DataDirectory(args[0]);
            if (classicRoot == null) throw new InvalidDataException("找不到 Shared/data 清单。");
            int classicVersion = Int32.Parse(args[2]);
            var classic = GameSkin.TryLoadClassic(new Catalog(classicRoot, classicVersion));
            var modern = GameSkin.LoadModern(args[1]);
            if (classic == null || modern == null) throw new InvalidDataException("原版音符素材读取失败。");
            var root = args[3];
            foreach (var entry in new[] { new { Skin = classic, Name = "sq2", Modern = false },
                new { Skin = modern, Name = "sq3", Modern = true } })
            {
                string folder = Path.Combine(root, entry.Name);
                Directory.CreateDirectory(folder);
                for (int i = 0; i < (entry.Modern ? 5 : 3); i++)
                {
                    Save(folder, "gf-note-" + i.ToString("00"), entry.Skin.Note(true, i), true);
                    Save(folder, "gf-header-" + i.ToString("00"), entry.Skin.Header(true, i), entry.Modern);
                }
                for (int i = 0; i < (entry.Modern ? 9 : 6); i++)
                {
                    Save(folder, "dm-note-" + i.ToString("00"), entry.Skin.Note(false, i), true);
                    Save(folder, "dm-header-" + i.ToString("00"), entry.Skin.Header(false, i), entry.Modern);
                }
                Save(folder, "gf-open", entry.Skin.Open, true);
                Save(folder, "gf-wail", entry.Skin.Wail, entry.Modern);
            }
            return 0;
        }

        static void Save(string folder, string name, ImageSource sprite, bool required)
        {
            var bitmap = sprite as BitmapSource;
            if (bitmap == null)
            {
                if (required) throw new InvalidDataException("缺少原版图块：" + name);
                return;
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(folder, name + ".png"))) encoder.Save(file);
        }
    }
}
