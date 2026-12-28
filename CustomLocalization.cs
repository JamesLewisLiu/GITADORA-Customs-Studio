using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace GfdmChartEditor
{
    // Translate presentation values only. Bound data, editable text, paths and XML stay untouched.
    static class CustomLocalization
    {
        sealed class PropertyState
        {
            internal string Source, Display;
        }
        sealed class ElementState
        {
            public ElementState() { }
            internal bool Busy, Watching;
            internal readonly Dictionary<DependencyProperty, PropertyState> Values = new Dictionary<DependencyProperty, PropertyState>();
            internal readonly List<Action> Detach = new List<Action>();
        }
        sealed class Template
        {
            internal Regex Pattern;
            internal string[] Text;
        }
        sealed class TranslateConverter : IValueConverter
        {
            public object Convert(object value, Type target, object parameter, CultureInfo culture)
            {
                if (value == null) return "";
                if ((string)parameter == "snap" && value.ToString() == "关闭") return Language == "zh-CN" ? "关闭" : T("关闭吸附");
                return T(value.ToString());
            }
            public object ConvertBack(object value, Type target, object parameter, CultureInfo culture)
            { return Binding.DoNothing; }
        }

        static readonly ConditionalWeakTable<DependencyObject, ElementState> States = new ConditionalWeakTable<DependencyObject, ElementState>();
        static readonly Dictionary<string, string[]> Words = new Dictionary<string, string[]>(StringComparer.Ordinal);
        static readonly List<Template> Templates = new List<Template>();
        static readonly IValueConverter Converter = new TranslateConverter();
        static readonly DependencyProperty PreserveDataProperty = DependencyProperty.RegisterAttached("PreserveData", typeof(bool), typeof(CustomLocalization), new PropertyMetadata(false));
        static bool installed;
        internal static string Language { get; private set; }
        internal static FontFamily UiFont { get; private set; }
        internal static Typeface UiTypeface { get; private set; }
        internal static string ChineseFontName { get; private set; }

        static CustomLocalization()
        {
            var korean = CustomKoreanTranslations.Entries.ToDictionary(entry => Normalize(entry[0]), entry => entry[1], StringComparer.Ordinal);
            var traditional = CustomTraditionalTranslations.Entries.ToDictionary(entry => Normalize(entry[0]), entry => entry[1], StringComparer.Ordinal);
            foreach (var entry in CustomTranslations.Entries)
            {
                string key = Normalize(entry[0]);
                if (Words.ContainsKey(key)) continue;
                string koreanText, traditionalText;
                var translations = new[] { entry[0], entry[1], entry[2], korean.TryGetValue(key, out koreanText) ? koreanText : entry[1],
                    traditional.TryGetValue(key, out traditionalText) ? traditionalText : entry[0] };
                Words.Add(key, translations);
                if (!Regex.IsMatch(key, @"\{\d+\}")) continue;
                var matches = Regex.Matches(key, @"\{(\d+)\}").Cast<Match>().ToArray();
                int offset = 0;
                string pattern = "\\A";
                foreach (var match in matches)
                {
                    pattern += Regex.Escape(key.Substring(offset, match.Index - offset));
                    pattern += "(?<p" + match.Groups[1].Value + ">.*?)";
                    offset = match.Index + match.Length;
                }
                pattern += Regex.Escape(key.Substring(offset)) + "\\z";
                Templates.Add(new Template { Pattern = new Regex(pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant), Text = translations });
            }
            Templates.Sort((left, right) => right.Text[0].Length.CompareTo(left.Text[0].Length));
            Language = CustomUserSettings.DefaultLanguage;
            BuildFont();
        }

        static string Normalize(string value) { return value.Replace("\r\n", "\n"); }

        internal static string T(string source)
        {
            if (source == null || Language == "zh-CN") return source;
            int column = Language == "ja-JP" ? 2 : Language == "ko-KR" ? 3 : Language == "zh-TW" ? 4 : 1;
            string normalized = Normalize(source);
            string[] entry;
            if (Words.TryGetValue(normalized, out entry)) return entry[column].Replace("\n", Environment.NewLine);
            // File-dialog filters have multiple independently translatable captions.
            if (source.Contains("|")) return String.Join("|", source.Split('|').Select((part, index) => index % 2 == 0 ? T(part) : part));
            if (!normalized.Any(character => character >= '\u3400' && character <= '\u9fff')) return source;
            foreach (var template in Templates)
            {
                var match = template.Pattern.Match(normalized);
                if (!match.Success) continue;
                return Regex.Replace(template.Text[column], @"\{(\d+)\}", placeholder =>
                    match.Groups["p" + placeholder.Groups[1].Value].Value).Replace("\n", Environment.NewLine);
            }
            if (normalized.Contains("\n")) return String.Join(Environment.NewLine, normalized.Split('\n').Select(T));
            return source;
        }

        internal static void SetLanguage(string language)
        {
            Language = CustomUserSettings.Languages.Contains(language) ? language : CustomUserSettings.DefaultLanguage;
            BuildFont();
            if (!installed)
            {
                EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler((sender, args) => Attach((FrameworkElement)sender)), true);
                installed = true;
            }
        }

        static void BuildFont()
        {
            ChineseFontName = CustomEmbeddedFonts.SourceHan(Language == "ko-KR" ? "KR" : Language == "zh-TW" ? "TW" : "CN");
            bool sourceHan = Language != "ja-JP" && Language != "en-US";
            var font = new FontFamily();
            // Korean and Chinese use the regional Source Han face throughout the interface.
            // Japanese keeps Yu Gothic UI and Arial; English keeps Arial with CJK fallback.
            font.FamilyMaps.Add(new FontFamilyMap { Unicode = "0000-024F,1E00-1EFF", Target = sourceHan ? ChineseFontName : "Arial" });
            font.FamilyMaps.Add(new FontFamilyMap { Unicode = "3040-30FF,31F0-31FF,FF65-FF9F", Target = sourceHan ? ChineseFontName : "Yu Gothic UI" });
            font.FamilyMaps.Add(new FontFamilyMap { Unicode = "1100-11FF,3130-318F,A960-A97F,AC00-D7AF,D7B0-D7FF",
                Target = CustomEmbeddedFonts.SourceHan("KR") });
            font.FamilyMaps.Add(new FontFamilyMap { Unicode = "2E80-303F,31C0-31EF,3400-4DBF,4E00-9FFF,F900-FAFF,FF00-FF64,20000-2FA1F",
                Target = Language == "ja-JP" ? "Yu Gothic UI" : ChineseFontName });
            font.FamilyMaps.Add(new FontFamilyMap { Target = Language == "ja-JP" ? "Yu Gothic UI" : sourceHan ? ChineseFontName : "Arial" });
            UiFont = font;
            UiTypeface = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        }

        internal static void Apply(Window window)
        {
            var visited = new HashSet<DependencyObject>();
            var pending = new Stack<DependencyObject>();
            pending.Push(window);
            while (pending.Count != 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current)) continue;
                var element = current as FrameworkElement;
                if (element != null) Attach(element);
                foreach (var child in LogicalTreeHelper.GetChildren(current).OfType<DependencyObject>()) pending.Push(child);
                if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++) pending.Push(VisualTreeHelper.GetChild(current, i));
            }
        }

        static void Attach(FrameworkElement element)
        {
            var state = States.GetOrCreateValue(element);
            var control = element as Control;
            var text = element as TextBlock;
            if (control != null) control.FontFamily = UiFont;
            if (text != null) text.FontFamily = UiFont;
            element.Language = XmlLanguage.GetLanguage(Language);
            var properties = new List<DependencyProperty> { FrameworkElement.ToolTipProperty, AutomationProperties.NameProperty };
            if (text != null) properties.Add(TextBlock.TextProperty);
            if (element is Window) properties.Add(Window.TitleProperty);
            if (element is ButtonBase || element is TabItem || element is GroupBox) properties.Add(ContentControl.ContentProperty);
            if (element is HeaderedContentControl) properties.Add(HeaderedContentControl.HeaderProperty);
            foreach (var property in properties) TranslateProperty(element, property, state);
            var items = element as ComboBox;
            if (items != null && items.Name != "documents" && items.Name != "charts" && items.Name != "settingsLanguage" &&
                items.ItemTemplate == null && String.IsNullOrEmpty(items.DisplayMemberPath))
            {
                var factory = new FrameworkElementFactory(typeof(TextBlock));
                factory.SetBinding(TextBlock.TextProperty, new Binding { Converter = Converter, ConverterParameter = items.Name });
                items.ItemTemplate = new DataTemplate { VisualTree = factory };
            }
            if (items != null && items.ItemTemplate != null) items.Items.Refresh();
            var grid = element as DataGrid;
            if (grid != null)
                foreach (var column in grid.Columns)
                {
                    TranslateProperty(column, DataGridColumn.HeaderProperty, States.GetOrCreateValue(column));
                    var textColumn = column as DataGridBoundColumn;
                    if (textColumn != null) textColumn.Binding = TranslateDisplayBinding(textColumn.Binding);
                }
            var gridView = (element as ListView) == null ? null : ((ListView)element).View as GridView;
            if (gridView != null)
                foreach (var column in gridView.Columns)
                {
                    TranslateProperty(column, GridViewColumn.HeaderProperty, States.GetOrCreateValue(column));
                    column.DisplayMemberBinding = TranslateDisplayBinding(column.DisplayMemberBinding);
                }
            if (state.Watching) return;
            state.Watching = true;
            foreach (var property in properties)
            {
                if (BindingOperations.IsDataBound(element, property)) continue;
                var descriptor = DependencyPropertyDescriptor.FromProperty(property, element.GetType());
                if (descriptor == null) continue;
                EventHandler changed = (sender, args) => TranslateProperty(element, property, state);
                descriptor.AddValueChanged(element, changed);
                state.Detach.Add(() => descriptor.RemoveValueChanged(element, changed));
            }
            RoutedEventHandler unloaded = null;
            unloaded = (sender, args) =>
            {
                foreach (var detach in state.Detach) detach();
                state.Detach.Clear();
                state.Watching = false;
                element.Unloaded -= unloaded;
            };
            element.Unloaded += unloaded;
        }

        static BindingBase TranslateDisplayBinding(BindingBase source)
        {
            var binding = source as Binding;
            if (binding == null || binding.Path == null || !new[] { "Lane", "Detail", "BankIssue", "Format", "Duration", "Source", "ExportState" }.Contains(binding.Path.Path) ||
                (binding.Converter != null && binding.Converter != Converter)) return source;
            return new Binding(binding.Path.Path) { Converter = Converter, StringFormat = binding.StringFormat, Mode = BindingMode.OneWay };
        }

        internal static Binding DisplayBinding(string path) { return new Binding(path) { Converter = Converter }; }

        static void TranslateProperty(DependencyObject target, DependencyProperty property, ElementState state)
        {
            if (state.Busy || (bool)target.GetValue(PreserveDataProperty) || BindingOperations.IsDataBound(target, property)) return;
            var value = target.GetValue(property) as string;
            if (value == null) return;
            PropertyState original;
            if (!state.Values.TryGetValue(property, out original)) state.Values.Add(property, original = new PropertyState());
            if (value != original.Display) original.Source = value;
            string translated = T(original.Source);
            original.Display = translated;
            if (translated == value) return;
            state.Busy = true;
            try { target.SetCurrentValue(property, translated); }
            finally { state.Busy = false; }
        }

        internal static TElement PreserveData<TElement>(TElement element) where TElement : DependencyObject
        { element.SetValue(PreserveDataProperty, true); return element; }

        internal static bool? ShowFileDialog(FileDialog dialog, Window owner)
        {
            dialog.Title = T(dialog.Title);
            dialog.Filter = T(dialog.Filter);
            return dialog.ShowDialog(owner);
        }

        internal static bool? ShowWindow(Window dialog)
        {
            Apply(dialog);
            return dialog.ShowDialog();
        }

        internal static MessageBoxResult Message(Window owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        { return MessageBox.Show(owner, T(text), T(caption), buttons, image, defaultResult); }
    }

    sealed partial class Editor
    {
        CustomUserSettings userSettings = CustomUserSettings.Load();

        void ApplyUserLanguage()
        {
            CustomLocalization.SetLanguage(userSettings.Language);
            CustomLocalization.Apply(window);
            foreach (Window child in window.OwnedWindows) CustomLocalization.Apply(child);
            timeline.InvalidateVisual();
        }
    }
}
