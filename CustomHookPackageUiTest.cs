using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace GfdmChartEditor
{
    static class CustomHookPackageUiTest
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        // Run with an isolated copy of the Beloved METAL Girl package.
        internal static void Run(string input)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var editor = new Editor();
            var window = (Window)typeof(Editor).GetField("window", Private).GetValue(editor);
            window.ShowActivated = window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -1600;
            window.Show();
            try
            {
                string looseChart = Path.Combine(input, "d20002.sq3");
                string inputPath = File.Exists(looseChart) ? looseChart : Path.Combine(input, "m20002_seq.ifs");
                Invoke(editor, "LoadPath", inputPath);
                var project = (CustomProject)typeof(Editor).GetField("project", Private).GetValue(editor);
                Check(project != null && project.HookPackage != null && project.Root == Path.GetFullPath(input), "Opening an exported SQ3 or SEQ IFS did not enter package editing.");
                var document = project.Document;
                Check(document.Sequence.Blocks.Count(block => block.Editable) == 12 && document.Phrases.Length == 13 &&
                    document.SoundBanks.All(bank => bank != null), "The package did not load all difficulties, Phrase sections and VA3 banks.");
                Check(((Button)window.FindName("saveFile")).Content.ToString() == "保存 Hook 曲包" &&
                    ((Button)window.FindName("backing")).IsEnabled, "The package save or accompaniment control was not enabled.");
                var path = Path.Combine(input, CustomProjectXml.PhraseFile);
                Invoke(editor, "LoadPhraseTable", path);
                Check(document.PhraseError == null && document.Phrases.Length == 13, "Manual loading of the single-song Phrase XML failed.");
                var charts = (ComboBox)window.FindName("charts");
                foreach (int part in new[] { 0, 1, 2 })
                {
                    var chart = document.Sequence.Blocks.First(block => block.Editable && block.Part == part);
                    charts.SelectedItem = chart;
                    var audio = document.IfsBacking(chart);
                    Check(audio != null && audio.Name.EndsWith(".bin") && ((Button)window.FindName("backing")).IsEnabled,
                        "An instrument did not resolve its packaged accompaniment.");
                    Check((string)((TextBlock)window.FindName("audioName")).Text == audio.Source, "The editor did not select the packaged accompaniment on chart switch.");
                }
                var mdb = CustomProjectXml.Get(project, CustomProjectXml.MdbFile);
                mdb.Element("bpm").Value = "150";
                mdb.Element("xg_movie_disp_id").Value = "8";
                CustomProjectXml.Apply(project, CustomProjectXml.MdbFile, mdb.ToString());
                var adjusted = CustomProjectXml.Get(project, CustomProjectXml.MdbFile);
                Check((int)adjusted.Element("bpm") == 150 && (int)adjusted.Element("xg_movie_disp_id") == 8 && project.HasChanges(),
                    "Editing package metadata did not retain BPM/video parameters.");
                Console.WriteLine("PASS Hook package WPF opening, all chart slots, single-song Phrase XML, VA3 and per-instrument BGM, save action, editable MDB parameters");
            }
            finally
            {
                typeof(Editor).GetField("project", Private).SetValue(editor, null);
                window.Close();
                app.Shutdown();
            }
        }

        static void Invoke(Editor editor, string method, string path)
        { typeof(Editor).GetMethod(method, Private).Invoke(editor, new object[] { path }); }

        static void Check(bool condition, string message)
        { if (!condition) throw new InvalidDataException(message); }
    }
}
