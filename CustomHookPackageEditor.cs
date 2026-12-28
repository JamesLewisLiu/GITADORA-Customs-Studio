using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;

namespace GfdmChartEditor
{
    sealed partial class Editor
    {
        bool TryOpenHookPackage(string path)
        {
            var opened = CustomHookPackage.TryOpen(path);
            if (opened == null) return false;
            UseProject(opened.Project);
            if (String.Equals(Path.GetExtension(path), ".sq3", StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(path).StartsWith("g", StringComparison.OrdinalIgnoreCase))
            {
                var strings = opened.Document.Sequence.Blocks.Where(block => block.Editable && block.Strings)
                    .OrderBy(block => block.Part).ThenByDescending(block => block.Level).FirstOrDefault();
                if (strings != null) Box("charts").SelectedItem = strings;
            }
            Status("Hook 曲包已打开 · " + opened.Settings.Title);
            Element<TextBlock>("status").ToolTip = String.Join(Environment.NewLine, new[] { opened.Root }.Concat(opened.Warnings));
            return true;
        }
    }
}
