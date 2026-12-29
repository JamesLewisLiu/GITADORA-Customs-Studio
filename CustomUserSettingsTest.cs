using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GfdmChartEditor
{
    static class CustomUserSettingsTest
    {
        internal static void Run(string output)
        {
            string root = Path.GetFullPath(output);
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Settings test output already exists: " + root);
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "用户设置", "settings.json");
            var settings = CustomUserSettings.Load(path);
            Check(settings.Language == "ja-JP" && settings.DefaultEditMdbPath == "" && settings.HookExportRoot == "" &&
                settings.LoadWarning == null && !Directory.Exists(Path.GetDirectoryName(path)), "Loading defaults wrote settings or returned non-default fields");
            string missingLanguage = Path.Combine(root, "missing-language.json");
            File.WriteAllText(missingLanguage, "{\"Version\":1,\"HookExportRoot\":\"output\"}");
            var withoutLanguage = CustomUserSettings.Load(missingLanguage);
            Check(withoutLanguage.Language == "ja-JP" && withoutLanguage.HookExportRoot == "output" && withoutLanguage.LoadWarning == null,
                "A valid settings object without a language did not default to Japanese");
            settings.Language = "en-US";
            settings.DefaultEditMdbPath = Path.Combine(root, "日本語 中文", "mdb.xml");
            settings.HookExportRoot = Path.Combine(root, "输出 Export");
            settings.Save();
            var loaded = CustomUserSettings.Load(path);
            Check(loaded.Language == "en-US" && loaded.DefaultEditMdbPath == settings.DefaultEditMdbPath &&
                loaded.HookExportRoot == settings.HookExportRoot && loaded.LoadWarning == null, "User settings did not survive Unicode save/reload");
            var clone = loaded.Clone();
            clone.Language = "ja-JP";
            clone.Save();
            Check(CustomUserSettings.Load(path).Language == "ja-JP" && CustomUserSettings.Load(path + ".bak").Language == "en-US" && loaded.Language == "en-US",
                "Cloning lost the settings path, changed the original instance or failed to preserve the previous version");

            byte[] valid = File.ReadAllBytes(path), backup = File.ReadAllBytes(path + ".bak");
            bool failed = false;
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { loaded.Save(); }
                catch (IOException) { failed = true; }
            }
            Check(failed && File.ReadAllBytes(path).SequenceEqual(valid) && File.ReadAllBytes(path + ".bak").SequenceEqual(backup) &&
                !Directory.GetFiles(Path.GetDirectoryName(path), "*.tmp").Any(), "A failed atomic save changed valid settings/backup or retained an incomplete file");
            var invalid = loaded.Clone();
            invalid.Language = "unsupported";
            failed = false;
            try { invalid.Save(); } catch (InvalidDataException) { failed = true; }
            Check(failed && File.ReadAllBytes(path).SequenceEqual(valid), "Unsupported languages were saved or changed the current file");

            File.WriteAllText(path, "{ incomplete");
            byte[] corrupt = File.ReadAllBytes(path);
            var recovered = CustomUserSettings.Load(path);
            Check(recovered.Language == "en-US" && !String.IsNullOrWhiteSpace(recovered.LoadWarning) && File.ReadAllBytes(path).SequenceEqual(corrupt),
                "Damaged settings did not recover the last valid backup without silently rewriting the file");
            recovered.Language = "ja-JP";
            recovered.Save();
            Check(CustomUserSettings.Load(path).Language == "ja-JP" && File.ReadAllBytes(path + ".bak").SequenceEqual(backup),
                "Saving after recovery replaced the valid backup with damaged data");
            File.Delete(path);
            Check(CustomUserSettings.Load(path).Language == "en-US" && !File.Exists(path), "A missing main file did not recover its backup read-only");

            string malformed = Path.Combine(root, "malformed.json");
            foreach (string content in new[] { "[]", "{\"Version\":2}", "{\"Language\":\"xx\"}", "{\"HookExportRoot\":123}" })
            {
                File.WriteAllText(malformed, content);
                var fallback = CustomUserSettings.Load(malformed);
                Check(fallback.Language == "ja-JP" && fallback.HookExportRoot == "" && !String.IsNullOrWhiteSpace(fallback.LoadWarning) &&
                    File.ReadAllText(malformed) == content, "Malformed settings did not return safe defaults and a warning without rewriting input");
            }
            string environmentPath = Path.Combine(root, "环境隔离", "settings.json");
            string originalOverride = Environment.GetEnvironmentVariable("GFDM_STUDIO_SETTINGS");
            try
            {
                Environment.SetEnvironmentVariable("GFDM_STUDIO_SETTINGS", environmentPath);
                Check(CustomUserSettings.StoragePath == environmentPath && !Directory.Exists(Path.GetDirectoryName(environmentPath)), "Settings override was ignored or created files on read");
                var isolated = CustomUserSettings.Load();
                isolated.Language = "ja-JP";
                isolated.Save();
                Check(CustomUserSettings.Load().Language == "ja-JP" && File.Exists(environmentPath), "Default Load/Save did not use the isolated settings override");
            }
            finally { Environment.SetEnvironmentVariable("GFDM_STUDIO_SETTINGS", originalOverride); }
            Portable(Path.Combine(root, "portable"));
            FontCache(Path.Combine(root, "fonts"));
            Languages(Path.Combine(root, "languages"));
            TranslationCatalogues();
            Mdb(Path.Combine(root, "mdb"));
            Console.WriteLine("PASS user settings Japanese defaults, executable-adjacent portable save/backup independent of CWD, existing language preservation, five-language persistence/catalogues, atomic interruption/recovery, malformed input and isolated overrides; EDIT MDB priority and fallback");
        }

        static void FontCache(string root)
        {
            foreach (string region in new[] { "CN", "TW", "KR" })
            {
                string path = CustomEmbeddedFonts.Extract(region, root);
                string digest = Path.GetFileName(Path.GetDirectoryName(path));
                Check(CustomProject.ShaFile(path) == digest, "An embedded font failed to decompress: " + region);
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Check(CustomEmbeddedFonts.Extract(region, root) == path, "A valid cached font was replaced");
                using (var corrupt = File.OpenWrite(path)) corrupt.WriteByte(0);
                Check(CustomProject.ShaFile(path) != digest, "The cache corruption fixture did not change the font");
                Check(CustomProject.ShaFile(CustomEmbeddedFonts.Extract(region, root)) == digest,
                    "A damaged font cache was not repaired: " + region);
            }
            Console.WriteLine("PASS complete CN/TW/KR font extraction, cache reuse and same-size corruption recovery");
        }

        static void Portable(string root)
        {
            string executableDirectory = Path.Combine(root, "exe"), otherDirectory = Path.Combine(root, "working");
            Directory.CreateDirectory(executableDirectory);
            Directory.CreateDirectory(otherDirectory);
            string overridden = Environment.GetEnvironmentVariable("GFDM_STUDIO_SETTINGS");
            AppDomain domain = null;
            try
            {
                Environment.SetEnvironmentVariable("GFDM_STUDIO_SETTINGS", null);
                string expected = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"));
                Check(CustomUserSettings.StoragePath == expected, "Default storage was not beside the executable");
                domain = AppDomain.CreateDomain("portable-settings-" + Guid.NewGuid().ToString("N"), null,
                    new AppDomainSetup { ApplicationBase = executableDirectory });
                var probe = (CustomPortableSettingsProbe)domain.CreateInstanceFromAndUnwrap(
                    typeof(CustomPortableSettingsProbe).Assembly.Location, typeof(CustomPortableSettingsProbe).FullName);
                probe.Verify(otherDirectory);
            }
            finally
            {
                if (domain != null) AppDomain.Unload(domain);
                Environment.SetEnvironmentVariable("GFDM_STUDIO_SETTINGS", overridden);
            }
        }

        static void Languages(string root)
        {
            Check(CustomUserSettings.Languages.SequenceEqual(new[] { "ja-JP", "en-US", "ko-KR", "zh-CN", "zh-TW" }),
                "Supported languages did not follow Japanese, English, Korean, Simplified Chinese, Traditional Chinese order");
            foreach (string language in CustomUserSettings.Languages)
            {
                string file = Path.Combine(root, language + ".json");
                var settings = new CustomUserSettings { Language = language,
                    DefaultEditMdbPath = "日本語 中文 한국어 繁體.xml", HookExportRoot = "輸出 출력" };
                settings.Save(file);
                var reloaded = CustomUserSettings.Load(file);
                Check(reloaded.Language == language && reloaded.DefaultEditMdbPath == settings.DefaultEditMdbPath &&
                    reloaded.HookExportRoot == settings.HookExportRoot && reloaded.LoadWarning == null,
                    "A supported language did not survive settings save/reload: " + language);
            }
        }

        static void TranslationCatalogues()
        {
            string language = CustomLocalization.Language;
            var originals = CustomTranslations.Entries.GroupBy(entry => Normalize(entry[0]), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            try
            {
                CheckCatalogue(originals, "ko-KR", CustomKoreanTranslations.Entries);
                CheckCatalogue(originals, "zh-TW", CustomTraditionalTranslations.Entries);
            }
            finally { CustomLocalization.SetLanguage(language); }
        }

        static void CheckCatalogue(Dictionary<string, string[]> originals, string language, string[][] translations)
        {
            Check(translations.All(entry => entry != null && entry.Length == 2 && !String.IsNullOrEmpty(entry[1])),
                "A translation pair is missing source/target text: " + language);
            Check(translations.Select(entry => Normalize(entry[0])).Distinct(StringComparer.Ordinal).Count() == translations.Length,
                "A translation catalogue contains duplicate stable keys: " + language);
            var translated = translations.ToDictionary(entry => Normalize(entry[0]), entry => Normalize(entry[1]), StringComparer.Ordinal);
            Check(translated.Count == originals.Count && originals.Keys.All(translated.ContainsKey),
                "A translation catalogue does not cover every UI source key: " + language);
            CustomLocalization.SetLanguage(language);
            foreach (var source in originals.Keys)
            {
                string target = translated[source];
                Check(Placeholders(source).SequenceEqual(Placeholders(target)), "A translation changed placeholder indices/counts: " + language + " / " + source);
                Check(Normalize(CustomLocalization.T(source)) == target, "An exact translation key was not loaded: " + language + " / " + source);
                if (!source.Any(character => character >= '\u3400' && character <= '\u9fff') || !Regex.IsMatch(source, @"\{\d+\}")) continue;
                string authored = Regex.Replace(source, @"\{(\d+)\}", match => "«data" + match.Groups[1].Value + "»");
                string expected = Regex.Replace(target, @"\{(\d+)\}", match => "«data" + match.Groups[1].Value + "»");
                Check(Normalize(CustomLocalization.T(authored)) == expected, "A dynamic translation changed data or failed template lookup: " + language + " / " + source);
            }
        }

        static string Normalize(string text) { return text.Replace("\r\n", "\n"); }

        static string[] Placeholders(string text)
        { return Regex.Matches(text, @"\{\d+\}").Cast<Match>().Select(match => match.Value).OrderBy(value => value, StringComparer.Ordinal).ToArray(); }

        static void Mdb(string root)
        {
            string nearby = Path.Combine(root, "source", "mdb.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(nearby));
            string configured = Path.Combine(root, "configured.xml"), cached = Path.Combine(root, "session.xml");
            string source = Path.Combine(Path.GetDirectoryName(nearby), "d20031.sq3");
            SaveMdb(configured, 20031, "Configured 日本語");
            SaveMdb(nearby, 20031, "Nearby");
            SaveMdb(cached, 20031, "Session");
            byte[] configuredBytes = File.ReadAllBytes(configured);
            string selected;
            var row = Editor.FindEditGameSong(" \"" + configured + "\" ", source, 20031, cached, out selected);
            Check((string)row.Element("title_name") == "Configured 日本語" && selected == configured, "Configured MDB was not preferred to nearby/session metadata");
            SaveMdb(configured, 20032, "Other song");
            row = Editor.FindEditGameSong(configured, source, 20031, cached, out selected);
            Check((string)row.Element("title_name") == "Nearby" && selected == nearby, "Configured MDB missing the song did not fall back to nearby metadata");
            File.WriteAllText(configured, "broken xml");
            row = Editor.FindEditGameSong(configured, source, 20031, cached, out selected);
            Check((string)row.Element("title_name") == "Nearby" && selected == nearby, "Damaged configured MDB blocked nearby metadata");
            new XElement("mdb", new XElement("mdb_data", new XElement("music_id", "not-a-number"))).Save(configured);
            row = Editor.FindEditGameSong(configured, source, 20031, cached, out selected);
            Check((string)row.Element("title_name") == "Nearby" && selected == nearby, "Malformed MDB numeric fields blocked nearby metadata");
            new XElement("mdb", new XElement("mdb_data", new XElement("music_id", 20031)),
                new XElement("mdb_data", new XElement("music_id", 20031))).Save(configured);
            row = Editor.FindEditGameSong(configured, source, 20031, cached, out selected);
            Check((string)row.Element("title_name") == "Nearby" && selected == nearby, "Duplicate MDB IDs blocked nearby metadata");
            File.Delete(nearby);
            row = Editor.FindEditGameSong(Path.Combine(root, "missing.xml"), source, 20031, cached, out selected);
            Check((string)row.Element("title_name") == "Session" && selected == cached, "Missing default and nearby metadata did not fall back to the session MDB");
            File.WriteAllText(cached, "broken cache");
            row = Editor.FindEditGameSong(configured, source, 20031, cached, out selected);
            Check(row == null && selected == null, "Unavailable default/nearby/session metadata did not allow the manual MDB picker");
            File.WriteAllBytes(configured, configuredBytes);
            byte[] before = File.ReadAllBytes(configured);
            Editor.FindEditGameSong(configured, source, 20031, cached, out selected);
            Check(File.ReadAllBytes(configured).SequenceEqual(before), "Resolving EDIT metadata changed the source MDB");
        }

        static void SaveMdb(string path, uint id, string title)
        { new XElement("mdb", new XElement("mdb_data", new XElement("music_id", id), new XElement("title_name", title))).Save(path); }

        static void Check(bool condition, string message)
        { if (!condition) throw new InvalidDataException(message); }
    }

    // A separate ApplicationBase lets the default path exercise a real save without touching player preferences.
    public sealed class CustomPortableSettingsProbe : MarshalByRefObject
    {
        public void Verify(string workingDirectory)
        {
            string executableDirectory = AppDomain.CurrentDomain.BaseDirectory;
            string expected = Path.GetFullPath(Path.Combine(executableDirectory, "settings.json"));
            string originalDirectory = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = workingDirectory;
                Check(CustomUserSettings.StoragePath == expected && !File.Exists(expected),
                    "Changing CWD changed the default settings location or wrote a file");
                var settings = CustomUserSettings.Load();
                Check(settings.Language == "ja-JP" && !File.Exists(expected), "Portable read-only defaults were not Japanese");
                settings.HookExportRoot = "portable export";
                settings.Save();
                Check(File.Exists(expected) && !File.Exists(Path.Combine(workingDirectory, "settings.json")),
                    "Default Save wrote into CWD instead of beside the executable");
                Environment.CurrentDirectory = executableDirectory;
                var loaded = CustomUserSettings.Load();
                Check(loaded.Language == "ja-JP" && loaded.HookExportRoot == "portable export", "Portable settings did not reopen");
                loaded.Language = "zh-TW";
                loaded.Save();
                Environment.CurrentDirectory = workingDirectory;
                Check(CustomUserSettings.Load().Language == "zh-TW" && CustomUserSettings.Load(expected + ".bak").Language == "ja-JP" &&
                    File.Exists(expected + ".bak") && !Directory.GetFiles(workingDirectory).Any(),
                    "Portable save/backup did not follow the executable, or an explicit saved language was overwritten");
                File.WriteAllText(expected, "{ damaged");
                var recovered = CustomUserSettings.Load();
                Check(recovered.Language == "ja-JP" && recovered.LoadWarning != null && File.ReadAllText(expected) == "{ damaged",
                    "Portable settings did not recover a valid adjacent backup read-only");
            }
            finally { Environment.CurrentDirectory = originalDirectory; }
        }

        static void Check(bool condition, string message)
        { if (!condition) throw new InvalidDataException(message); }
    }
}
