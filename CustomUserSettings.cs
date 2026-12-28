using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace GfdmChartEditor
{
    sealed class CustomUserSettings
    {
        internal const int CurrentVersion = 1;
        internal const string DefaultLanguage = "ja-JP";
        internal static readonly string[] Languages = { "ja-JP", "en-US", "ko-KR", "zh-CN", "zh-TW" };
        public string Language = DefaultLanguage;
        public string DefaultEditMdbPath = "";
        public string HookExportRoot = "";
        public string LoadWarning { get; private set; }
        string loadedPath;

        internal static string StoragePath
        {
            get
            {
                string overridden = Environment.GetEnvironmentVariable("GFDM_STUDIO_SETTINGS");
                return Path.GetFullPath(String.IsNullOrWhiteSpace(overridden) ? Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "settings.json") : overridden.Trim().Trim('"'));
            }
        }

        internal CustomUserSettings Clone()
        {
            return new CustomUserSettings { Language = Language, DefaultEditMdbPath = DefaultEditMdbPath,
                HookExportRoot = HookExportRoot, LoadWarning = LoadWarning, loadedPath = loadedPath };
        }

        internal static CustomUserSettings Load(string path = null)
        {
            string resolved = null;
            try
            {
                resolved = ResolvePath(path);
                if (!File.Exists(resolved))
                {
                    if (File.Exists(resolved + ".bak"))
                    {
                        var recovered = Read(resolved + ".bak", resolved);
                        recovered.LoadWarning = "用户设置主文件不存在，已恢复上一次有效设置。";
                        return recovered;
                    }
                    return new CustomUserSettings { loadedPath = resolved };
                }
                return Read(resolved, resolved);
            }
            catch (Exception error)
            {
                if (!SettingsError(error)) throw;
                if (resolved != null)
                    try
                    {
                        if (File.Exists(resolved + ".bak"))
                        {
                            var recovered = Read(resolved + ".bak", resolved);
                            recovered.LoadWarning = "用户设置无法读取，已恢复上一次有效设置：" + error.Message;
                            return recovered;
                        }
                    }
                    catch (Exception backupError) { if (!SettingsError(backupError)) throw; }
                return new CustomUserSettings { loadedPath = resolved,
                    LoadWarning = "用户设置无法读取，已使用默认设置：" + error.Message };
            }
        }

        static string ResolvePath(string path)
        { return path == null ? StoragePath : Path.GetFullPath(path.Trim().Trim('"')); }

        static bool SettingsError(Exception error)
        {
            return error is InvalidDataException || error is IOException || error is UnauthorizedAccessException || error is ArgumentException ||
                error is NotSupportedException || error is InvalidOperationException || error is FormatException || error is OverflowException;
        }

        static JavaScriptSerializer Serializer()
        { return new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 16 }; }

        static string Text(IDictionary<string, object> values, string key, string fallback)
        {
            object value;
            if (!values.TryGetValue(key, out value)) return fallback;
            if (!(value is string)) throw new InvalidDataException("设置字段需要字符串：" + key);
            return (string)value;
        }

        static CustomUserSettings Read(string file, string destination)
        {
            if (new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException("用户设置文件过大。");
            var values = Serializer().DeserializeObject(File.ReadAllText(file, Encoding.UTF8)) as IDictionary<string, object>;
            if (values == null) throw new InvalidDataException("用户设置需要 JSON 对象。");
            object version;
            if (values.TryGetValue("Version", out version) && (!(version is int) || (int)version != CurrentVersion))
                throw new InvalidDataException("不支持的用户设置版本。");
            var settings = new CustomUserSettings { loadedPath = destination,
                Language = Text(values, "Language", DefaultLanguage), DefaultEditMdbPath = Text(values, "DefaultEditMdbPath", ""),
                HookExportRoot = Text(values, "HookExportRoot", "") };
            settings.Validate();
            return settings;
        }

        void Validate()
        {
            if (!Languages.Contains(Language)) throw new InvalidDataException("不支持的界面语言。");
            if (DefaultEditMdbPath == null || HookExportRoot == null ||
                DefaultEditMdbPath.IndexOf('\0') >= 0 || HookExportRoot.IndexOf('\0') >= 0)
                throw new InvalidDataException("用户设置路径无效。");
        }

        internal void Save(string path = null)
        {
            Validate();
            string destination = ResolvePath(path ?? loadedPath);
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] bytes = new UTF8Encoding(false).GetBytes(Serializer().Serialize(new Dictionary<string, object> {
                { "Version", CurrentVersion }, { "Language", Language }, { "DefaultEditMdbPath", DefaultEditMdbPath },
                { "HookExportRoot", HookExportRoot }
            }));
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(destination))
                {
                    bool validCurrent = false;
                    try { Read(destination, destination); validCurrent = true; }
                    catch (Exception error) { if (!SettingsError(error)) throw; }
                    File.Replace(temporary, destination, validCurrent ? destination + ".bak" : null);
                }
                else File.Move(temporary, destination);
                loadedPath = destination;
                LoadWarning = null;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
