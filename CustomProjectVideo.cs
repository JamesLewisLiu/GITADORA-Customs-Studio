using System;
using System.Globalization;
using System.Linq;

namespace GfdmChartEditor
{
    static class CustomProjectVideo
    {
        // M32-007 theme directory: tm0000-0013, tm0020-0033, tm0090-0091.
        // The four special themes 0031/0032/0090/0091 are excluded.
        internal static readonly int[] Themes = Enumerable.Range(0, 14).Concat(Enumerable.Range(20, 11)).Concat(new[] { 33 }).ToArray();

        internal static void EnsureTheme(ProjectSettings settings)
        {
            if (settings.EditMode || settings.CompatibleVideo != null || settings.ThemeMovieId.HasValue) return;
            string saved;
            int id;
            settings.ThemeMovieId = settings.MdbFields.TryGetValue("xg_movie_disp_id", out saved) &&
                Int32.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && Themes.Contains(id)
                ? id : Themes[new Random(Guid.NewGuid().GetHashCode()).Next(Themes.Length)];
            settings.MdbFields.Remove("xg_movie_disp_type");
            settings.MdbFields.Remove("xg_movie_disp_id");
        }

        internal static string ThemeFile(ProjectSettings settings)
        {
            return settings.ThemeMovieId.HasValue ? "tm" + settings.ThemeMovieId.Value.ToString("0000", CultureInfo.InvariantCulture) + ".wmv" : null;
        }
    }
}
