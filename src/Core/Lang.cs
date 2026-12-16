// Jobs & Gigs: languages. Every player-facing line lives in scripts/JobsAndGigs/lang/<code>.json
// as "key": "text with {named} gaps". English (en.json) is complete and always loaded (with an embedded
// copy inside the DLL as fallback); any chosen language overlays it so untranslated keys fall back to English.
// Pure: no game calls, unit-tested.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace JobsAndGigs.Core
{
    public static class Lang
    {
        /// <summary>Language codes in GTA's own order (Game.Language 0-12), then Turkish.</summary>
        public static readonly string[] Codes = { "en", "fr", "de", "it", "es", "pt-BR", "pl", "ru", "ko", "zh-Hant", "ja", "es-MX", "zh-Hans", "tr" };

        /// <summary>Each language's own name, as the Settings menu displays it (same 14 as Fronts & Rivals).</summary>
        public static readonly string[] Names = { "English", "Français", "Deutsch", "Italiano", "Español", "Português (Brasil)", "Polski",
                                                  "Русский", "한국어", "繁體中文", "日本語", "Español (México)", "简体中文", "Türkçe" };

        /// <summary>Languages whose glyphs GTA's fonts only carry when the game itself runs in that language.</summary>
        public static bool NeedsGameFont(string code) { return code == "ko" || code == "ja" || code == "zh-Hant" || code == "zh-Hans"; }

        public static string CodeForGame(int gameLanguage) { return gameLanguage >= 0 && gameLanguage <= 12 ? Codes[gameLanguage] : "en"; }

        /// <summary>The language to use: a fixed choice from the INI, or "auto" = GTA's own.</summary>
        public static string Resolve(string setting, int gameLanguage)
        {
            if (string.IsNullOrEmpty(setting) || setting.Equals("auto", StringComparison.OrdinalIgnoreCase)) return CodeForGame(gameLanguage);
            for (int i = 0; i < Codes.Length; i++)
                if (Codes[i].Equals(setting, StringComparison.OrdinalIgnoreCase)) return Codes[i];
            if (setting.Equals("qps", StringComparison.OrdinalIgnoreCase)) return "qps";
            return "en";
        }

        private static Dictionary<string, string> _en = new Dictionary<string, string>();
        private static Dictionary<string, string> _cur = new Dictionary<string, string>();
        private static readonly HashSet<string> _missing = new HashSet<string>();
        private static Action<string> _log = s => { };

        public static string Current { get; private set; } = "en";

        /// <summary>Loads English and the chosen language from a lang folder. Safe to call again to switch.</summary>
        public static void Load(string dir, string code, Action<string> log)
        {
            _log = log ?? (s => { });
            // The English built into the DLL is the base, and lang\en.json goes on top of it: an older or damaged file
            // can then never leave a line showing as its key.
            var en = ReadBuiltIn();
            string enPath = Path.Combine(dir, "en.json");
            if (!File.Exists(enPath)) _log("Language: lang\\en.json not found, using built-in English (" + en.Count + " lines)");
            else
            {
                try { foreach (var kv in Read(enPath)) en[kv.Key] = kv.Value; }
                catch (Exception ex) { _log("Language: lang\\en.json could not be read (" + ex.Message + "), using built-in English"); }
            }
            _en = en;
#if DEVTOOLS
            foreach (var kv in ReadBuiltIn("JobsAndGigs.dev.json")) _en[kv.Key] = kv.Value; // the test tools' own lines
#endif
            try { _cur = code == "en" || code == "qps" ? new Dictionary<string, string>() : Read(Path.Combine(dir, code + ".json")); }
            catch (Exception ex)
            {
                _log("Language: lang\\" + code + ".json could not be read (" + ex.Message + "), using English");
                _cur = new Dictionary<string, string>();
            }
            Current = code;
            _missing.Clear();
            int count = code == "en" ? _en.Count : _cur.Count;
            _log("Language: " + code + " (" + count + " lines" + (code == "en" ? "" : ", the rest in English") + ")");
        }

        /// <summary>For tests and tools: load from dictionaries directly.</summary>
        public static void Use(Dictionary<string, string> en, Dictionary<string, string> current, string code)
        {
            _en = en ?? new Dictionary<string, string>();
            _cur = current ?? new Dictionary<string, string>();
            Current = code;
            _missing.Clear();
        }

        public static Dictionary<string, string> Read(string path)
        {
            if (!File.Exists(path)) return new Dictionary<string, string>();
            var ser = new DataContractJsonSerializer(typeof(Dictionary<string, string>), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
            using (var s = new MemoryStream(Encoding.UTF8.GetBytes(File.ReadAllText(path, Encoding.UTF8))))
                return (Dictionary<string, string>)ser.ReadObject(s);
        }

        /// <summary>en.json embedded in the DLL (JobsAndGigs.en.json); empty when not there, as in the tests.</summary>
        public static Dictionary<string, string> ReadBuiltIn(string name = "JobsAndGigs.en.json")
        {
            try
            {
                using (var s = typeof(Lang).Assembly.GetManifestResourceStream(name))
                {
                    if (s == null) return new Dictionary<string, string>();
                    var ser = new DataContractJsonSerializer(typeof(Dictionary<string, string>), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                    return (Dictionary<string, string>)ser.ReadObject(s);
                }
            }
            catch
            {
                return new Dictionary<string, string>();
            }
        }

        /// <summary>The line for a key, gaps filled: T("menu.confirm.switch", "from", "Taxi").</summary>
        public static string T(string key, params object[] pairs)
        {
            string text;
            if (!_cur.TryGetValue(key, out text) && !_en.TryGetValue(key, out text))
            {
                if (_missing.Add(key)) _log("Language: no line for '" + key + "'");
                text = key;
            }
            if (Current == "qps") text = Pseudo(text);
            return Fill(text, pairs);
        }

        /// <summary>T for notifications, help and subtitles: names and money stand out
        /// Money is green and places are bold, in their owner's colour when Places.Label put one in front. Not for menus or blip names.</summary>
        public static string C(string key, params object[] pairs)
        {
            string text = T(key);
            for (int i = 0; pairs != null && i + 1 < pairs.Length; i += 2)
                text = Paint(text, Convert.ToString(pairs[i], CultureInfo.InvariantCulture), Convert.ToString(pairs[i + 1], CultureInfo.InvariantCulture));
            return text;
        }

        /// <summary>A distance such as 2.4 mi.</summary>
        public static string Miles(double miles)
        {
            return T("menu.stats.miles", "miles", miles.ToString("0.0", CultureInfo.InvariantCulture));
        }

        private static string Paint(string text, string name, string value)
        {
            string gap = "{" + name + "}";
            int at = text.IndexOf(gap, StringComparison.Ordinal);
            if (at < 0) return text;
            int end = at + gap.Length;
            string colour;
            switch (name)
            {
                case "est": case "pay": case "fare": case "tip": case "cash": case "earned": colour = "~g~"; break;
                case "restaurant": case "area": case "dest":
                    bool owned = value.Length > 3 && value[0] == '~' && value[2] == '~';
                    value = owned ? value.Substring(0, 3) + "~h~" + value.Substring(3) + "~h~~s~" : "~h~" + value + "~h~";
                    return text.Substring(0, at) + value + text.Substring(end);
                default: return text.Replace(gap, value);
            }
            if (at > 0 && text[at - 1] == '$') { at--; value = "$" + value; }
            return text.Substring(0, at) + colour + value + "~s~" + text.Substring(end);
        }

        /// <summary>A line with a count, in the right plural form for the language: key.one / key.few / key.many / key.other.</summary>
        public static string Plural(string key, int n, params object[] pairs)
        {
            string form = PluralForm(Current, n);
            string full = key + "." + form;
            if (!_cur.ContainsKey(full) && _cur.ContainsKey(key + ".other")) full = key + ".other";
            else if (!Has(full)) full = key + ".other";
            var all = new List<object>(pairs ?? new object[0]) { "n", n };
            return T(full, all.ToArray());
        }

        public static bool Has(string key) { return _cur.ContainsKey(key) || _en.ContainsKey(key); }

        public static string PluralForm(string code, int n)
        {
            n = Math.Abs(n);
            switch (code)
            {
                case "ru":
                    if (n % 10 == 1 && n % 100 != 11) return "one";
                    if (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) return "few";
                    return "many";
                case "pl":
                    if (n == 1) return "one";
                    if (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) return "few";
                    return "many";
                case "fr": case "pt-BR": return n <= 1 ? "one" : "other";
                case "ko": case "ja": case "zh-Hant": case "zh-Hans": return "other";
                default: return n == 1 ? "one" : "other";
            }
        }

        /// <summary>Fills {name} gaps from name/value pairs. A gap with no value is left visible, never blanked.</summary>
        public static string Fill(string text, object[] pairs)
        {
            if (pairs == null || pairs.Length < 2 || text.IndexOf('{') < 0) return text;
            var sb = new StringBuilder(text);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                sb.Replace("{" + pairs[i] + "}", pairs[i + 1] == null ? "" : Convert.ToString(pairs[i + 1], CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>The gap names in a line ("{from}" -> "from"), to check translations keep them.</summary>
        public static List<string> Gaps(string text)
        {
            var list = new List<string>();
            int i = 0;
            while ((i = text.IndexOf('{', i)) >= 0)
            {
                int j = text.IndexOf('}', i);
                if (j < 0) break;
                list.Add(text.Substring(i + 1, j - i - 1));
                i = j + 1;
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        private static readonly Dictionary<char, char> Accents = new Dictionary<char, char>
        {
            { 'a', 'à' }, { 'e', 'é' }, { 'i', 'î' }, { 'o', 'ö' }, { 'u', 'ü' }, { 'c', 'ç' }, { 'n', 'ñ' }, { 's', 'š' },
            { 'A', 'À' }, { 'E', 'É' }, { 'I', 'Î' }, { 'O', 'Ö' }, { 'U', 'Ü' }, { 'C', 'Ç' }, { 'N', 'Ñ' }, { 'S', 'Š' }
        };

        /// <summary>English, accented and ~30% longer, gaps and GTA's ~codes~ untouched.</summary>
        public static string Pseudo(string text)
        {
            var sb = new StringBuilder("[");
            bool inGap = false, inCode = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '{') inGap = true;
                if (ch == '~') inCode = !inCode;
                char o;
                sb.Append(!inGap && !inCode && Accents.TryGetValue(ch, out o) ? o : ch);
                if (ch == '}') inGap = false;
            }
            int pad = Math.Max(1, text.Length * 3 / 10);
            sb.Append(' ').Append(new string('·', pad)).Append(']');
            return sb.ToString();
        }
    }
}
