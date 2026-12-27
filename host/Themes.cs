using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;

// Tema listesi: prototype/themes.json
static class Themes
{
    static readonly object CacheGate = new object();
    static string cachedPath;
    static DateTime cachedMtime;
    static List<Dictionary<string, object>> cachedReady;

    // Listedeki hazır temalar (liste sırasıyla, dosya değişmedikçe önbellekten)
    static List<Dictionary<string, object>> Ready(string pageDir)
    {
        string path = Path.Combine(pageDir, "themes.json");
        lock (CacheGate)
        {
            DateTime mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (cachedReady != null && cachedPath == path && cachedMtime == mtime)
                return cachedReady;
            var list = new List<Dictionary<string, object>>();
            try
            {
                var root = Json.Read(path);
                if (root != null)
                {
                    foreach (object o in (System.Collections.IEnumerable)root["themes"])
                    {
                        var theme = o as Dictionary<string, object>;
                        if (theme != null && theme.ContainsKey("status") && (theme["status"] as string) == "ready")
                            list.Add(theme);
                    }
                    cachedPath = path;
                    cachedMtime = mtime;
                    cachedReady = list;
                }
            }
            catch (Exception ex) { Log.Write("themes.json okunamadı: " + ex.Message); }
            return list;
        }
    }

    static Dictionary<string, object> Find(string pageDir, string id)
    {
        if (id == null) return null;
        return Ready(pageDir).Find(delegate(Dictionary<string, object> t) { return (t["id"] as string) == id; });
    }

    public static string PageFor(string pageDir, string id)
    {
        var theme = Find(pageDir, id);
        return theme == null ? null : theme["page"] as string;
    }

    public static Color BgFor(string pageDir, string id)
    {
        var theme = Find(pageDir, id);
        string bg = theme != null && theme.ContainsKey("bg") ? theme["bg"] as string : null;
        try { if (!string.IsNullOrEmpty(bg)) return ColorTranslator.FromHtml(bg); }
        catch { }
        return Color.FromArgb(26, 163, 196);
    }
}
