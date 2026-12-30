// Antigravity oturumlarının durumu: çalışıyor, soru bekliyor, bitti. Kullanıcı adada açınca ~/.gemini/config/hooks.json dosyasına "islands-agy" kancası eklenir;
// Antigravity olayları 47822 numaralı yerel kapıya yollar. Yanıt hep boştur, komut stdout'a "{}" yazar. Oturumlar yalnız bellekte durur.
// Kancalar ancak kapı dinlenirken ayarda durur: program çıkarken silinir, açılınca yine eklenir. Kapatınca (ve --agy-off ile) yalnız "islands-agy" silinir.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

sealed class AgyLink : IDisposable
{
    const string Url = "http://localhost:47822/islands/agy/";
    const string HookName = "islands-agy";
    const string Command = "curl.exe -sS -m 2 -X POST -H \"Content-Type: application/json\" --data-binary @- " + Url + " >nul 2>&1 & echo {}";

    sealed class Session { public string Id, Name, Note = "", State = "run"; public DateTime At, Since; public bool Seen, Cloud, Quiet; }
    readonly Action<Dictionary<string, object>> send;
    readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();   // kilidi kendisi
    HttpListener listener;
    volatile bool on;
    string error = "";
    static readonly string Marker = Path.Combine(Log.DataDir, "agy-link");             // kullanıcı bağladıysa vardır

    readonly ClaudeCloud cloud;                            // bulut oturumları, ayrı açılır

    public AgyLink(Action<Dictionary<string, object>> send)
    {
        this.send = send;
        cloud = new ClaudeCloud(OnCloud, Send, "agy-cloud.dat", "tools/agy-bulut.mjs", ".gemini/config/islands-agy-bulut.mjs");
        if (File.Exists(Marker)) Set(true); else Send();
    }

    public static string SettingsPath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "config", "hooks.json"); }
    }

    public void Set(bool want)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(Log.DataDir);
            bool listening = want && Listen();             // önce kapı, sonra kancalar
            Install(SettingsPath, listening);
            on = listening;
            if (on) File.WriteAllText(Marker, "");
            else if (!want && File.Exists(Marker)) File.Delete(Marker);
        }
        catch (Exception ex) { if (!want) on = false; error = "settings"; Log.Write("Antigravity ayarı değiştirilemedi: " + ex.GetType().Name); }
        if (!on) { Close(); Forget(false); }
        Send();
    }

    void Forget(bool clouds) { lock (sessions) foreach (Session s in new List<Session>(sessions.Values)) if (s.Cloud == clouds) sessions.Remove(s.Id); }

    public void SetCloud(bool want)
    {
        try { cloud.Set(want); if (!want) Forget(true); }
        catch (Exception ex) { Log.Write("Antigravity bulut bağlantısı kurulamadı: " + ex.GetType().Name); }
        Send();
    }
    public string CloudLine { get { return cloud.Line; } }

    // İletiler sırasız gelebilir: eskisi yenisini ezmez. Program açılırken okunan eski "bitti" haber sayılmaz
    void OnCloud(string id, string state, string name, string note, DateTime at)
    {
        if (at > DateTime.UtcNow) at = DateTime.UtcNow;
        lock (sessions)
        {
            Session s;
            if (sessions.TryGetValue(id, out s) && s.At > at) return;
            if (state == "end") sessions.Remove(id);
            else sessions[id] = new Session { Id = id, Name = string.IsNullOrEmpty(name) ? "Antigravity" : name, Note = note, State = state, At = at, Since = s != null && s.State != "done" ? s.Since : at, Cloud = true, Seen = state == "done" && (DateTime.UtcNow - at).TotalMinutes > 2 };
        }
        Tick();
        Send();
    }

    // Takılmış ya da artık istenmeyen satır; oturumdan yeni haber gelirse yeniden görünür
    public void Remove(string id) { lock (sessions) sessions.Remove(id ?? ""); Send(); }

    public void Seen() { lock (sessions) foreach (Session s in sessions.Values) if (s.State == "done") s.Seen = true; Send(); }
    public void Open(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        string name = "";
        bool isCloud = false, found;
        lock (sessions)
        {
            Session s;
            found = sessions.TryGetValue(id, out s);
            if (found) { name = s.Name ?? ""; isCloud = s.Cloud; if (s.State == "done") sessions.Remove(id); }   // süren iş listede kalır
        }
        if (!found) return;
        Send();
        Native.FocusAppWindow(name, new[] { "Antigravity" }, isCloud);
    }
    public void Dispose()
    {
        if (on) try { Install(SettingsPath, false); } catch (Exception ex) { Log.Write("Antigravity kancaları silinemedi: " + ex.GetType().Name); }
        on = false;
        cloud.Dispose();
        Close();
    }
    void Close() { HttpListener l = listener; listener = null; if (l != null) try { l.Close(); } catch (Exception) { } }

    // ---- Ayar dosyası (~/.gemini/config/hooks.json) ----
    // Kullanıcının dosyası: okunamayan dosyaya dokunulmaz, ilk değişiklikten önce yanına yedeği alınır, "islands-agy" dışında hiçbir şey değişmez
    internal static void Install(string path, bool want)
    {
        Dictionary<string, object> root = null;
        if (File.Exists(path))
        {
            string text = File.ReadAllText(path, Encoding.UTF8);
            root = text.Trim() == "" ? new Dictionary<string, object>() : Json.Parse(text) as Dictionary<string, object>;
            if (root == null) throw new InvalidDataException();
        }
        else if (!want) return;
        else root = new Dictionary<string, object>();
        if (!want && !root.ContainsKey(HookName)) return;
        if (want)
        {
            object handler = Json.Obj("type", "command", "command", Command, "timeout", 5);
            root[HookName] = Json.Obj(
                "SessionStart", new object[] { handler },
                "PreInvocation", new object[] { handler },
                "PreToolUse", new object[] { Json.Obj("matcher", "ask_question", "hooks", new object[] { handler }) },
                "PostToolUse", new object[] { Json.Obj("matcher", "*", "hooks", new object[] { handler }) },
                "PostInvocation", new object[] { handler },
                "Stop", new object[] { handler }
            );
        }
        else root.Remove(HookName);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        if (File.Exists(path) && !File.Exists(path + ".islands-yedek")) File.Copy(path, path + ".islands-yedek");
        var b = new StringBuilder();
        ClaudeLink.Write(b, root, "");
        string tmp = path + ".islands-tmp";
        File.WriteAllText(tmp, b.Append('\n').ToString(), new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }

    // ---- Olaylar ----
    bool Listen()
    {
        if (listener != null) return true;
        var l = new HttpListener();
        l.Prefixes.Add(Url);
        try { l.Start(); }
        catch (Exception ex) { error = "port"; Log.Write("Antigravity olayları dinlenemedi: " + ex.Message); return false; }
        listener = l;
        new Thread(delegate()
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = l.GetContext(); } catch (Exception) { return; }   // kapatıldı
                try
                {
                    if (c.Request.HttpMethod == "POST" && c.Request.IsLocal && c.Request.Headers["Origin"] == null && c.Request.ContentLength64 < 4 << 20)
                    {
                        string body = CloudSync.ReadCapped(c.Request.InputStream, 4 << 20);
                        if (body != null) On(Json.Parse(body) as Dictionary<string, object>);
                    }
                }
                catch (Exception) { }
                try { c.Response.StatusCode = 200; c.Response.ContentLength64 = 0; c.Response.Close(); } catch (Exception) { }
            }
        }) { IsBackground = true, Name = "Antigravity olayları" }.Start();
        return true;
    }

    static string Str(Dictionary<string, object> m, string key) { object v; return m.TryGetValue(key, out v) ? v as string ?? "" : ""; }

    internal void On(Dictionary<string, object> m)
    {
        if (m == null) return;
        string id = Str(m, "conversationId"), ev = Str(m, "hookEventName"), cwd = Str(m, "cwd");
        if (id == "") return;
        lock (sessions)
        {
            Session s;
            if (!sessions.TryGetValue(id, out s)) sessions[id] = s = new Session { Id = id };
            string name = cwd.TrimEnd('\\', '/');
            name = name.Substring(name.LastIndexOfAny(new[] { '\\', '/' }) + 1);
            if (name != "") s.Name = name;
            else if (string.IsNullOrEmpty(s.Name)) s.Name = "Antigravity";
            string input = Str(m, "lastUserInput").Trim();
            if (input != "")
            {
                string note = input.Split('\n')[0].Trim();
                s.Note = note.Length > 90 ? note.Substring(0, 90) + "…" : note;
            }
            string tool = Str(m, "toolName");
            if (tool == "")
            {
                object tc;
                if (m.TryGetValue("toolCall", out tc) && tc is Dictionary<string, object>)
                    tool = Str((Dictionary<string, object>)tc, "name");
            }
            if (s.State == "done" || s.Since == DateTime.MinValue) s.Since = DateTime.UtcNow;   // bitmiş oturum yeniden işe başlıyor
            s.State = ev == "Stop" ? "done" : ev == "PreToolUse" && (tool == "" || tool == "ask_question") ? "ask" : "run";
            s.At = DateTime.UtcNow;
            s.Seen = false;
        }
        Send();
    }

    // Haber vermeden kesilen iş "çalışıyor" diye kalmasın; Antigravity'nin okunacak kaydı yok, son olaya bakılır
    static bool Quiet(Session s) { return s.State == "run" && (DateTime.UtcNow - s.At).TotalMinutes > (s.Cloud ? 20 : 10); }

    static double Ms(DateTime at) { return (at - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

    public void Tick()
    {
        bool changed = false;
        lock (sessions)
            foreach (Session s in new List<Session>(sessions.Values))
            {
                double old = (DateTime.UtcNow - s.At).TotalMinutes;
                bool drop = s.State == "done" ? s.Seen && old > 60 || old > 720 : old > (s.Cloud && s.State == "run" ? 30 : 180);
                if (drop) { sessions.Remove(s.Id); changed = true; continue; }
                bool quiet = Quiet(s);
                if (quiet != s.Quiet) { s.Quiet = quiet; changed = true; }
            }
        if (changed) Send();
    }

    void Send()
    {
        var items = new List<object>();
        lock (sessions)
        {
            var all = new List<Session>(sessions.Values);
            all.Sort(delegate(Session a, Session b) { return b.At.CompareTo(a.At); });
            foreach (Session s in all)
                items.Add(Json.Obj("id", s.Id, "name", s.Name ?? "Antigravity", "note", s.Note, "state", Quiet(s) ? "quiet" : s.State, "seen", s.Seen, "cloud", s.Cloud, "at", Ms(s.At), "since", Ms(s.Since)));
            send(Json.Obj("on", on, "cloud", cloud == null ? "" : cloud.State, "error", error, "items", items));
        }
    }
}
