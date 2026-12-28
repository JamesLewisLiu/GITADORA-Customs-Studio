using System;
using System.Globalization;
using System.IO;

namespace GfdmChartEditor
{
    static class CustomProjectCli
    {
        internal static void Run(string[] args, TextWriter output)
        {
            switch (args[0])
            {
                case "project-songs":
                    if (args.Length != 2) throw new ArgumentException("请指定 ZIP 或目录。");
                    using (var archive = new DtxZip(args[1]))
                    {
                        var songs = archive.Songs();
                        for (int i = 0; i < songs.Length; i++) output.WriteLine("{0}\t{1}\t{2}", i, songs[i][0].Title, songs[i][0].Artist);
                    }
                    break;
                case "project-import":
                    if (args.Length < 3 || args.Length % 2 == 0) throw new ArgumentException("请指定来源和新项目目录。");
                    int song = -1;
                    uint? sourceId = null, targetId = null;
                    for (int i = 3; i < args.Length; i += 2)
                    {
                        uint value = UInt32.Parse(args[i + 1], CultureInfo.InvariantCulture);
                        switch (args[i])
                        {
                            case "--song": song = checked((int)value); break;
                            case "--source-id": sourceId = value; break;
                            case "--target-id": targetId = value; break;
                            default: throw new ArgumentException("未知选项：" + args[i]);
                        }
                    }
                    using (var archive = new DtxZip(args[1]))
                    {
                        var project = CustomProject.Import(archive, song, args[2], sourceId, targetId);
                        output.WriteLine(Path.Combine(project.Root, CustomProject.FileName));
                        foreach (var d in project.Settings.Diagnostics)
                            output.WriteLine("{0} {1} #{2:000}{3:X2}: {4}", d.Source, SequenceBlock.DifficultyNames[d.Level], d.Measure, d.Channel, d.Reference);
                    }
                    break;
                case "project-append":
                    if (args.Length < 3) throw new ArgumentException("请指定当前项目和 DTX 来源。");
                    int appendSong = -1;
                    bool replace = false, recover = false;
                    for (int i = 3; i < args.Length; i++)
                    {
                        if (args[i] == "--replace") replace = true;
                        else if (args[i] == "--recover") recover = true;
                        else if (args[i] == "--song" && i + 1 < args.Length) appendSong = Int32.Parse(args[++i], CultureInfo.InvariantCulture);
                        else throw new ArgumentException("未知选项：" + args[i]);
                    }
                    var current = CustomProject.Open(args[1], recover);
                    using (var archive = new DtxZip(args[2]))
                        output.WriteLine(CustomProject.Append(current, archive, appendSong, replace).Root);
                    break;
                case "project-export":
                    if (args.Length < 3) throw new ArgumentException("请指定项目和输出根目录。");
                    bool exportRecovery = false, acceptMissing = false;
                    HookExportMode? mode = null;
                    for (int i = 3; i < args.Length; i++)
                    {
                        switch (args[i])
                        {
                            case "--recover": exportRecovery = true; break;
                            case "--accept-missing": acceptMissing = true; break;
                            case "--mode":
                                if (mode.HasValue || ++i == args.Length || (args[i] != "edit" && args[i] != "custom"))
                                    throw new ArgumentException("Specify --mode edit or --mode custom once.");
                                mode = args[i] == "edit" ? HookExportMode.Edit : HookExportMode.Custom;
                                break;
                            default: throw new ArgumentException("未知选项：" + args[i]);
                        }
                    }
                    var loaded = CustomProject.Open(args[1], exportRecovery);
                    if (loaded.Notice != null) output.WriteLine(loaded.Notice);
                    output.WriteLine(CustomHookExport.Export(loaded, args[2], acceptMissing, mode));
                    break;
                case "project-repair":
                    if (args.Length != 4) throw new ArgumentException("请指定项目、缺音编号和音源。");
                    var repair = CustomProject.Open(args[1], false);
                    CustomProjectAudio.Repair(repair, args[2], args[3]);
                    repair.Save(false);
                    output.WriteLine(repair.Root);
                    break;
                case "project-video":
                    if (args.Length != 4) throw new ArgumentException("请指定项目、兼容 WMV 和 ffprobe.exe。");
                    var video = CustomProject.Open(args[1], false);
                    CustomHookExport.SetVideo(video, args[2], args[3]);
                    video.Save(false);
                    output.WriteLine(video.Root);
                    break;
            }
        }
    }
}
