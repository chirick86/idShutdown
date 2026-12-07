// idShutdown — локализация: App\lang\<code>.ini, язык берётся из системы
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace IdShutdown
{
    public static class Lang
    {
        public static readonly string[] Supported = { "en", "fr", "de", "it", "es", "pt", "ja", "ko", "zh", "ru", "uk" };
        static Dictionary<string, string> _cur, _en;
        public static string Code { get; private set; }

        public static string Dir => Path.Combine(Paths.AppDir, "lang");

        /// Язык: переменная IDSHUTDOWN_LANG (для тестов) или язык интерфейса Windows; иначе английский.
        public static void Init()
        {
            string code = Environment.GetEnvironmentVariable("IDSHUTDOWN_LANG");
            if (string.IsNullOrEmpty(code)) code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            code = (code ?? "en").ToLowerInvariant();
            if (Array.IndexOf(Supported, code) < 0) code = "en";
            _en = LoadFile("en");
            _cur = code == "en" ? _en : LoadFile(code);
            if (_cur.Count == 0) { _cur = _en; code = "en"; }
            Code = code;
        }

        static Dictionary<string, string> LoadFile(string code)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string f = Path.Combine(Dir, code + ".ini");
                if (!File.Exists(f)) return d;
                foreach (var raw in File.ReadAllLines(f, Encoding.UTF8))
                {
                    if (raw.Length == 0 || raw[0] == ';' || raw[0] == '#') continue;
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    d[raw.Substring(0, eq).Trim()] = raw.Substring(eq + 1).Trim().Replace("\\n", "\n");
                }
            }
            catch { }
            return d;
        }

        public static string T(string key)
        {
            if (_cur == null) Init();
            string v;
            if (_cur.TryGetValue(key, out v)) return v;
            if (_en.TryGetValue(key, out v)) return v;
            return key;
        }

        public static string T(string key, params object[] args)
        {
            try { return string.Format(T(key), args); }
            catch { return T(key); }
        }
    }
}
