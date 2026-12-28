using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GfdmChartEditor
{
    static class ScrollSpeed
    {
        static readonly double[] Arcade = Enumerable.Range(2, 39).Select(index => index / 4.0).Concat(new[] { 20.0 }).ToArray();
        static readonly double[] Classic = Enumerable.Range(1, 20).Select(index => index / 2.0).Concat(new[] { 20.0 }).ToArray();
        static readonly double[] ArcadeGuitar = {
            0.75, 0.875, 1, 1.125, 1.25, 1.375, 1.5, 1.75, 2, 2.165, 2.33, 2.5, 2.67, 2.835, 3,
            3.165, 3.33, 3.5, 3.67, 3.835, 4, 4.165, 4.33, 4.5, 4.67, 4.835, 5, 5.165, 5.33, 5.5,
            5.67, 5.835, 6, 6.165, 6.33, 6.5, 6.67, 6.835, 7, 13.67
        };
        static readonly double[] ClassicGuitar = {
            0.75, 1, 1.25, 1.5, 2, 2.33, 2.67, 3, 3.33, 3.67, 4, 4.33, 4.67, 5, 5.33, 5.67, 6,
            6.33, 6.67, 7, 13.67
        };
        public const double TransitionSeconds = 16.0 / 60;
        public static IReadOnlyList<double> Choices(bool modern) { return modern ? Arcade : Classic; }
        public static string Label(double value) { return "×" + value.ToString("0.0#", CultureInfo.InvariantCulture); }

        public static double Coefficient(bool modern, bool guitar, double setting)
        {
            if (!guitar) return setting == 20 ? 23 : setting <= 7 ? setting : 2 * setting - 7;
            int index = System.Array.IndexOf(modern ? Arcade : Classic, setting);
            return index < 0 ? 1 : (modern ? ArcadeGuitar : ClassicGuitar)[index];
        }

        public static double PixelsPerSecond(double viewportHeight, double coefficient, bool modern, bool guitar)
        {
            double relative = guitar ? 0.25 : modern ? 202.605 / 720 : 0.3125;
            return viewportHeight * coefficient * relative;
        }

        public static double Blend(double from, double to, double elapsed)
        {
            if (elapsed <= 0) return from;
            if (elapsed >= TransitionSeconds) return to;
            return from + (to - from) * (elapsed / TransitionSeconds);
        }
    }
}
