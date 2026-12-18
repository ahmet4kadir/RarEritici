using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RarEritici
{
    /// <summary>
    /// Arşivdeki adları hedef klasörün dışına çıkamayan, Windows'ta geçerli ve çakışmayan göreli yollara çevirir.
    /// Doğrulama sırasında çalışır; böylece silme başladıktan sonra ad yüzünden hata çıkmaz.
    /// </summary>
    internal sealed class PathPlanner
    {
        static readonly Regex Reserved = new Regex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase);
        static readonly char[] Invalid = Path.GetInvalidFileNameChars();
        readonly Dictionary<string, string> dirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // istenen -> verilen
        readonly HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public string Add(string name, bool directory)
        {
            var parts = name.Split('\\', '/').Select(Clean).Where(p => p != null).ToList();
            if (parts.Count == 0)
            {
                if (directory) return "";
                parts.Add(Lang.T("adsiz", "unnamed"));
            }
            string parent = "";
            for (int i = 0; i < parts.Count - (directory ? 0 : 1); i++)
            {
                string want = Path.Combine(parent, parts[i]);
                if (!dirs.TryGetValue(want, out var real)) dirs[want] = real = Unique(want);
                parent = real;
            }
            return directory ? parent : Unique(Path.Combine(parent, parts[parts.Count - 1]));
        }

        string Unique(string path)
        {
            string result = path;
            for (int n = 2; !taken.Add(result); n++)
                result = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + " (" + n + ")" + Path.GetExtension(path));
            return result;
        }

        static string Clean(string part)
        {
            if (part == "" || part == "." || part == "..") return null;
            part = new string(part.Select(c => Invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
            if (part == "") return "_";
            if (Reserved.IsMatch(part)) part = "_" + part;
            if (part.Length > 240)
            {
                string ext = Path.GetExtension(part);
                if (ext.Length > 20) ext = "";
                part = part.Substring(0, 240 - ext.Length).TrimEnd('.', ' ') + ext;
            }
            return part;
        }
    }
}
