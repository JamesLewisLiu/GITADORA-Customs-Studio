using System;
using System.Globalization;
using System.Linq;

namespace GfdmChartEditor
{
    static class CustomPhraseTypes
    {
        static readonly string[] Names = { "", "Intro", "PhraseA", "PhraseB", "PhraseC", "PhraseD", "PhraseE", "PhraseF", "PhraseG",
            "Special", "Special", "Special", "Solo", "Solo", "Solo", "Outro" };

        internal static string Name(int value)
        { return value >= 1 && value < Names.Length ? Names[value] : "未知类型"; }

        internal static string Display(int value)
        { return value.ToString(CultureInfo.InvariantCulture) + " · " + Name(value); }

        internal static PhraseTypeChoice[] Choices(int? selected)
        {
            var known = Enumerable.Range(1, 15);
            return (selected.HasValue && !known.Contains(selected.Value) ? new[] { selected.Value }.Concat(known) : known)
                .Select(value => new PhraseTypeChoice(value)).ToArray();
        }

        internal static bool TryParse(string text, out int value)
        {
            text = (text ?? "").Trim();
            int separator = text.IndexOf('·');
            if (separator >= 0) text = text.Substring(0, separator).Trim();
            return Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= Byte.MaxValue;
        }
    }

    sealed class PhraseTypeChoice
    {
        public int Value { get; private set; }
        internal PhraseTypeChoice(int value) { Value = value; }
        public override string ToString() { return CustomPhraseTypes.Display(Value); }
    }
}
