// Claude Code oturumlarının durumu: çalışıyor, onay bekliyor, bitti. Kullanıcı adada açınca Claude ayarına (~/.claude/settings.json) "http" kancaları eklenir;
// Claude Code olayları bu bilgisayardaki 47821 numaralı kapıya yollar. Yanıt boştur; yalnız izin sorusunda, kullanıcı adadaki düğmeye basarsa o cevap döner. Oturumlar yalnız bellekte durur.
// Kancalar ancak kapı dinlenirken ayarda durur: program çıkarken silinir, açılınca yine eklenir. Yoksa boş kapıyı başka bir program açıp istemleri okuyabilir.
// Kapatınca (ve programı kaldırınca, --claude-off) yalnız buranın eklediği kancalar silinir.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

sealed class ClaudeLink : IDisposable
{
    const string Url = "http://localhost:47821/islands/";
    // Olay → eşleştirici (null: hepsi). Yalnız eski sürümlerin de tanıdığı olaylar: bilinmeyen ad bütün ayar dosyasını geçersiz sayabilir
    static readonly string[,] Events = { { "UserPromptSubmit", null }, { "PreToolUse", "AskUserQuestion|ExitPlanMode" }, { "PostToolUse", null }, { "PermissionRequest", null },
        { "Notification", "permission_prompt|elicitation_dialog|agent_needs_input" }, { "Stop", null }, { "SessionEnd", null } };

    sealed class Session { public string Id, Name, Title = "", Note = "", State = "run", Log = ""; public DateTime At, Since, Read; public bool Seen, Cloud, Quiet; }
    // Bekletilen izin sorusu. Cevap yalnız bu isteğe yazılır: başka bir soruya basılmış düğme sayılmaz
    sealed class Ask { public string Id, Session, Agent, Tool, Text; public bool Plain; public DateTime At; public HttpListenerContext To; }
    const int AskWait = 300;                               // sn: kanca bu kadar bekler, sonra soru yalnız Claude'da kalır
    readonly List<Ask> asks = new List<Ask>();             // sessions kilidiyle korunur, eskisi önde
    readonly Action<Dictionary<string, object>> send;
    readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();   // kilidi kendisi
    HttpListener listener;
    volatile bool on;
    string error = "";
    static readonly string Marker = Path.Combine(Log.DataDir, "claude-link");   // kullanıcı bağladıysa vardır

    readonly ClaudeCloud cloud;                            // bulut oturumları, ayrı açılır

    public ClaudeLink(Action<Dictionary<string, object>> send)
    {
        this.send = send;
        cloud = new ClaudeCloud(OnCloud, Send);
        if (File.Exists(Marker)) Set(true); else Send();
    }

    public static string SettingsPath
    {
        get
        {
            string dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            return Path.Combine(string.IsNullOrEmpty(dir) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude") : dir, "settings.json");
        }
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
        catch (Exception ex) { if (!want) on = false; error = "settings"; Log.Write("Claude ayarı değiştirilemedi: " + ex.GetType().Name); }
        if (!on) { Close(); Forget(false); }
        Send();
    }

    void Forget(bool clouds) { lock (sessions) foreach (Session s in new List<Session>(sessions.Values)) if (s.Cloud == clouds) sessions.Remove(s.Id); }

    public void SetCloud(bool want)
    {
        try { cloud.Set(want); if (!want) Forget(true); }
        catch (Exception ex) { Log.Write("Bulut bağlantısı kurulamadı: " + ex.GetType().Name); }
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
            else sessions[id] = new Session { Id = id, Name = name, Note = note, State = state, At = at, Since = s != null && s.State != "done" ? s.Since : at, Cloud = true, Seen = state == "done" && (DateTime.UtcNow - at).TotalMinutes > 2 };
        }
        Tick();                                            // çoktan eskimişse hemen düşer
        Send();
    }

    // Takılmış ya da artık istenmeyen satır; oturumdan yeni haber gelirse yeniden görünür
    public void Remove(string id) { lock (sessions) { sessions.Remove(id ?? ""); Drop(delegate(Ask a) { return a.Session == id; }); } Send(); }

    // Adadaki "İzin ver" ve "Reddet"
    public void Answer(string ask, bool allow)
    {
        Ask a;
        lock (sessions)
        {
            a = asks.Find(delegate(Ask x) { return x.Id == ask; });
            if (a == null) return;                         // soru bu arada Claude'da yanıtlandı ya da süresi doldu
            asks.Remove(a);
            Session s;
            if (sessions.TryGetValue(a.Session, out s) && s.State == "ask" && !asks.Exists(delegate(Ask x) { return x.Session == a.Session; })) { s.State = "run"; s.At = DateTime.UtcNow; }
        }
        Reply(a.To, Json.Stringify(Json.Obj("hookSpecificOutput", Json.Obj("hookEventName", "PermissionRequest", "decision",
            allow ? Json.Obj("behavior", "allow") : Json.Obj("behavior", "deny", "message", "Kullanıcı Islands'tan reddetti (denied by the user)")))));
        Send();
    }
    // Karar vermeden bırakır: soru Claude'un kendi penceresinde sürer. Kilit içinde çağrılır
    void Drop(Predicate<Ask> which)
    {
        foreach (Ask a in asks.FindAll(which)) { asks.Remove(a); HttpListenerContext to = a.To; ThreadPool.QueueUserWorkItem(delegate { Reply(to, ""); }); }
    }
    static void Reply(HttpListenerContext c, string json)
    {
        try
        {
            byte[] b = Encoding.UTF8.GetBytes(json);
            c.Response.StatusCode = 200;
            if (b.Length > 0) c.Response.ContentType = "application/json";
            c.Response.ContentLength64 = b.Length;
            if (b.Length > 0) c.Response.OutputStream.Write(b, 0, b.Length);
            c.Response.Close();
        }
        catch (Exception) { }                              // Claude beklemeyi bırakmış
    }
    // Onaylanacak şeyin tamamı: komut önce, kalan alanlar altında. Görünmeyen harfler (yazı yönünü çevirenler de) komutu gizleyemesin diye işaretlenir
    internal static string AskText(string tool, Dictionary<string, object> input, out bool plain)
    {
        var b = new StringBuilder();
        object cmd;
        plain = input.TryGetValue("command", out cmd) && cmd is string;
        bool text = plain, shell = tool == "Bash" || tool == "PowerShell";   // yalnız bunların açıklaması atlanır: komutun kendisi görünür
        if (plain) b.Append(Str(input, "command"));
        foreach (var kv in input)
        {
            if (text && (kv.Key == "command" || kv.Key == "description" && shell)) continue;
            if (kv.Key != "timeout") plain = false;
            if (b.Length > 0) b.Append('\n');
            b.Append(kv.Key).Append(": ").Append(kv.Value as string ?? Json.Stringify(kv.Value));
        }
        string s = Regex.Replace(b.ToString().Replace("\r\n", "\n"), @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}-[\n\t]]", "\uFFFD");
        if (s.IndexOfAny(new[] { '\n', '\t' }) >= 0) plain = false;
        return s;
    }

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
        string local = isCloud ? null : AppSession(id);
        if (local != null) try { System.Diagnostics.Process.Start("claude://code/continue?session=" + local); return; } catch (Exception ex) { Log.Write("Claude sohbeti açılamadı: " + ex.GetType().Name); }
        Native.FocusAppWindow(name, new[] { "Claude" }, isCloud);
    }
    // Masaüstü uygulaması sohbeti kendi kimliğiyle açar; Claude Code kimliğinin karşılığı oturum dosyasındadır. Terminalde açılan oturumun dosyası yoktur
    static string AppSession(string id)
    {
        try
        {
            var roots = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude") };
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
            if (Directory.Exists(data)) roots.AddRange(Directory.GetDirectories(data));
            var files = new List<FileInfo>();
            foreach (string r in roots)
            {
                var d = new DirectoryInfo(Path.Combine(r, "claude-code-sessions"));
                if (d.Exists) files.AddRange(d.GetFiles("local_*.json", SearchOption.AllDirectories));
            }
            files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
            var mine = new Regex("\"cliSessionId\"\\s*:\\s*\"" + Regex.Escape(id) + "\"");
            foreach (FileInfo f in files)
            {
                string name = Path.GetFileNameWithoutExtension(f.Name);
                if (!Regex.IsMatch(name, "^local_[A-Za-z0-9-]{1,64}$")) continue;
                try { if (mine.IsMatch(File.ReadAllText(f.FullName))) return name; } catch (IOException) { }   // yazılan ya da silinen dosya
            }
        }
        catch (Exception ex) { Log.Write("Claude sohbeti aranamadı: " + ex.GetType().Name); }
        return null;
    }

    // Sohbetin adı kayda sık sık yeniden yazılır, sonuna bakmak yeter
    static string Title(string log)
    {
        try
        {
            using (var f = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                f.Seek(-Math.Min(f.Length, 256 << 10), SeekOrigin.End);
                using (var sr = new StreamReader(f, Encoding.UTF8))
                {
                    string[] lines = sr.ReadToEnd().Split('\n');
                    for (int i = lines.Length - 1; i >= 0; i--)
                    {
                        if (!lines[i].StartsWith("{\"type\":\"custom-title\"") && !lines[i].StartsWith("{\"type\":\"ai-title\"")) continue;
                        var m = Json.Parse(lines[i]) as Dictionary<string, object>;
                        string t = m == null ? "" : Str(m, "customTitle") + Str(m, "aiTitle");
                        if (t.Trim() != "") return t.Trim();
                    }
                }
            }
        }
        catch (Exception) { }                              // kayıt henüz yok ya da satır yarım: klasör adı kalır
        return "";
    }

    public void Dispose()
    {
        if (on) try { Install(SettingsPath, false); } catch (Exception ex) { Log.Write("Claude kancaları silinemedi: " + ex.GetType().Name); }
        on = false;
        cloud.Dispose();
        Close();
    }
    void Close()
    {
        var open = new List<Ask>();
        lock (sessions) { open.AddRange(asks); asks.Clear(); }
        foreach (Ask a in open) Reply(a.To, "");           // kapı kapanmadan: Claude hata görmesin
        HttpListener l = listener; listener = null;
        if (l != null) try { l.Close(); } catch (Exception) { }
    }

    // ---- Ayar dosyası ----
    // Kullanıcının dosyası: okunamayan dosyaya dokunulmaz, ilk değişiklikten önce yanına yedeği alınır, buranın kancaları dışında hiçbir şey değişmez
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
        if (want == Has(root) && (!want || SameEvents(root))) return;
        object v;
        root.TryGetValue("hooks", out v);
        var hooks = v as Dictionary<string, object>;
        if (v != null && hooks == null) throw new InvalidDataException();
        if (hooks == null) hooks = new Dictionary<string, object>();
        Remove(hooks);
        if (want)
            for (int i = 0; i < Events.GetLength(0); i++)
            {
                var group = new Dictionary<string, object>();
                if (Events[i, 1] != null) group["matcher"] = Events[i, 1];
                group["hooks"] = new object[] { Json.Obj("type", "http", "url", Url, "timeout", Wait(Events[i, 0])) };
                var list = new List<object>();
                var arr = hooks.TryGetValue(Events[i, 0], out v) ? v as object[] : null;
                if (arr != null) list.AddRange(arr);
                list.Add(group);
                hooks[Events[i, 0]] = list.ToArray();
            }
        if (hooks.Count > 0) root["hooks"] = hooks; else root.Remove("hooks");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        if (File.Exists(path) && !File.Exists(path + ".islands-yedek")) File.Copy(path, path + ".islands-yedek");
        var b = new StringBuilder();
        Write(b, root, "");
        string tmp = path + ".islands-tmp";
        File.WriteAllText(tmp, b.Append('\n').ToString(), new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }

    static int Wait(string name) { return name == "PermissionRequest" ? AskWait : 2; }

    static bool Mine(object hook)
    {
        var h = hook as Dictionary<string, object>;
        object url;
        return h != null && h.TryGetValue("url", out url) && Url.Equals(url);
    }

    static bool Has(Dictionary<string, object> root)
    {
        object v;
        if (root == null || !root.TryGetValue("hooks", out v) || !(v is Dictionary<string, object>)) return false;
        return Remove(new Dictionary<string, object>((Dictionary<string, object>)v));
    }

    static bool SameEvents(Dictionary<string, object> root)
    {
        object v;
        if (root == null || !root.TryGetValue("hooks", out v) || !(v is Dictionary<string, object>)) return false;
        var hooks = (Dictionary<string, object>)v;
        int found = 0;
        for (int i = 0; i < Events.GetLength(0); i++)
        {
            object evVal;
            var groups = hooks.TryGetValue(Events[i, 0], out evVal) ? evVal as object[] : null;
            if (groups == null) return false;
            bool ok = false;
            foreach (object g in groups)
            {
                var gd = g as Dictionary<string, object>;
                object gv, mv;
                object[] list = gd != null && gd.TryGetValue("hooks", out gv) ? gv as object[] : null;
                string matcher = gd != null && gd.TryGetValue("matcher", out mv) ? mv as string : null;
                if (list != null && Array.Exists(list, delegate(object h) { object w; return Mine(h) && ((Dictionary<string, object>)h).TryGetValue("timeout", out w) && Wait(Events[i, 0]).Equals(w); }) && matcher == Events[i, 1]) { ok = true; found++; }
            }
            if (!ok) return false;
        }
        return found == Events.GetLength(0);
    }

    // Buranın kancalarını çıkarır; boş kalan grubu ve olayı da. Bir şey çıktıysa true. Grupların kendisi değiştirilmez, yenisi konur
    static bool Remove(Dictionary<string, object> hooks)
    {
        bool any = false;
        foreach (string name in new List<string>(hooks.Keys))
        {
            var groups = hooks[name] as object[];
            if (groups == null) continue;
            var keep = new List<object>();
            foreach (object g in groups)
            {
                var group = g as Dictionary<string, object>;
                object v = null;
                object[] list = group != null && group.TryGetValue("hooks", out v) ? v as object[] : null;
                if (list == null || !Array.Exists(list, Mine)) { keep.Add(g); continue; }
                any = true;
                object[] rest = Array.FindAll(list, delegate(object h) { return !Mine(h); });
                if (rest.Length == 0) continue;
                var copy = new Dictionary<string, object>(group);
                copy["hooks"] = rest;
                keep.Add(copy);
            }
            if (keep.Count > 0 || groups.Length == 0) hooks[name] = keep.ToArray(); else hooks.Remove(name);
        }
        return any;
    }

    // Okunaklı, iki boşluk girintili JSON (Json.Stringify tek satır yazar ve & < > ' harflerini kaçırır; bu dosyayı kullanıcı elle de düzenler)
    internal static void Write(StringBuilder b, object o, string pad)
    {
        var d = o as Dictionary<string, object>;
        var a = o as IList;
        string inner = pad + "  ";
        if (o == null) b.Append("null");
        else if (o is bool) b.Append((bool)o ? "true" : "false");
        else if (d != null)
        {
            if (d.Count == 0) { b.Append("{}"); return; }
            string sep = "{\n";
            foreach (var kv in d) { b.Append(sep).Append(inner); Text(b, kv.Key); b.Append(": "); Write(b, kv.Value, inner); sep = ",\n"; }
            b.Append('\n').Append(pad).Append('}');
        }
        else if (a != null)
        {
            if (a.Count == 0) { b.Append("[]"); return; }
            string sep = "[\n";
            foreach (object x in a) { b.Append(sep).Append(inner); Write(b, x, inner); sep = ",\n"; }
            b.Append('\n').Append(pad).Append(']');
        }
        else if (o is double) b.Append(((double)o).ToString("R", CultureInfo.InvariantCulture));
        else if (o is IFormattable) b.Append(((IFormattable)o).ToString(null, CultureInfo.InvariantCulture));
        else Text(b, o.ToString());
    }
    static void Text(StringBuilder b, string s)
    {
        b.Append('"');
        foreach (char c in s)
            if (c == '"' || c == '\\') b.Append('\\').Append(c);
            else if (c == '\n') b.Append("\\n");
            else if (c == '\t') b.Append("\\t");
            else if (c < ' ' || char.IsSurrogate(c) || c == '\u2028' || c == '\u2029') b.Append("\\u").Append(((int)c).ToString("x4"));
            else b.Append(c);
        b.Append('"');
    }

    // ---- Olaylar ----
    bool Listen()
    {
        if (listener != null) return true;
        var l = new HttpListener();
        l.Prefixes.Add(Url);
        try { l.Start(); }
        catch (Exception ex) { error = "port"; Log.Write("Claude olayları dinlenemedi: " + ex.Message); return false; }
        listener = l;
        new Thread(delegate()
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = l.GetContext(); } catch (Exception) { return; }   // kapatıldı
                bool held = false;                         // cevabı kullanıcı verecek
                try
                {
                    // Origin taşıyan istek bir web sayfasındandır, Claude Code'dan gelmez
                    if (c.Request.HttpMethod == "POST" && c.Request.IsLocal && c.Request.Headers["Origin"] == null && c.Request.ContentLength64 < 4 << 20)
                    {
                        string body = CloudSync.ReadCapped(c.Request.InputStream, 4 << 20);
                        if (body != null) held = On(Json.Parse(body) as Dictionary<string, object>, c);
                    }
                }
                catch (Exception) { }                      // çok uzun ya da bozuk olay: bir sonraki düzeltir
                if (!held) Reply(c, "");
            }
        }) { IsBackground = true, Name = "Claude olayları" }.Start();
        return true;
    }

    static string Str(Dictionary<string, object> m, string key) { object v; return m.TryGetValue(key, out v) ? v as string ?? "" : ""; }

    bool On(Dictionary<string, object> m, HttpListenerContext from)
    {
        if (m == null) return false;
        string id = Str(m, "session_id"), ev = Str(m, "hook_event_name"), cwd = Str(m, "cwd");
        if (id == "") return false;
        string agent = Str(m, "agent_id");
        Ask ask = null;
        lock (sessions)
        {
            // Aynı işin yeni olayı: soru Claude'da yanıtlanmış. Yan işlerin olayları soruyu düşürmez
            if (ev != "PermissionRequest" && ev != "Notification" && ev != "PreToolUse") Drop(delegate(Ask a) { return a.Session == id && (ev == "SessionEnd" || a.Agent == agent); });
            if (ev == "SessionEnd") sessions.Remove(id);
            else
            {
                Session s;
                if (!sessions.TryGetValue(id, out s)) sessions[id] = s = new Session { Id = id };
                string name = cwd.TrimEnd('\\', '/');
                name = name.Substring(name.LastIndexOfAny(new[] { '\\', '/' }) + 1);
                if (Str(m, "transcript_path").EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) s.Log = Str(m, "transcript_path");
                string title = s.Log == "" ? "" : Title(s.Log);
                if (title != "") s.Title = title;
                if (s.Title != "") s.Name = s.Title; else if (name != "") s.Name = name;
                if (ev == "UserPromptSubmit")
                {
                    string note = Str(m, "prompt").Trim().Split('\n')[0].Trim();
                    s.Note = note.Length > 90 ? note.Substring(0, 90) + "…" : note;
                }
                if (s.State == "done" || ev == "UserPromptSubmit" || s.Since == DateTime.MinValue) s.Since = DateTime.UtcNow;   // bitmiş oturum yeniden işe başlıyor
                s.State = ev == "Stop" ? "done" : ev == "PermissionRequest" || ev == "Notification" || ev == "PreToolUse" ? "ask" : "run";
                object input;
                string tool = Str(m, "tool_name");
                // Soru soran ve plan sunan araçlar düz bir "evet" ile yanıtlanamaz; dontAsk kipinde bekletmek yalnız işi durdurur
                if (ev == "PermissionRequest" && tool != "" && tool != "AskUserQuestion" && tool != "ExitPlanMode" && Str(m, "permission_mode") != "dontAsk" && m.TryGetValue("tool_input", out input) && input is Dictionary<string, object>)
                {
                    bool plain;
                    string text = AskText(tool, (Dictionary<string, object>)input, out plain);
                    if (text.Trim() != "" && text.Length <= 20000)   // tamamı gösterilemeyen şey adadan onaylanmaz
                        asks.Add(ask = new Ask { Id = Guid.NewGuid().ToString("N"), Session = id, Agent = agent, Tool = tool, Text = text, Plain = plain, At = DateTime.UtcNow, To = from });
                }
                if (asks.Exists(delegate(Ask a) { return a.Session == id; })) s.State = "ask";
                s.At = DateTime.UtcNow;
                s.Seen = false;
            }
        }
        Send();
        return ask != null;
    }

    // 5 sn'de bir: Esc ile kesilen ve API hatasıyla duran oturum olay yollamaz, kaydının sonundan anlaşılır. Eskiyenler düşer
    public void Tick()
    {
        bool changed = false;
        var check = new List<Session>();
        lock (sessions)
        {
            int before = asks.Count;
            Drop(delegate(Ask a) { return (DateTime.UtcNow - a.At).TotalSeconds > AskWait - 10; });   // kancanın süresi dolmadan
            if (asks.Count != before) changed = true;
            foreach (Session s in new List<Session>(sessions.Values))
            {
                double old = (DateTime.UtcNow - s.At).TotalMinutes;
                bool expired = s.State == "done" ? s.Seen && old > 60 || old > 720 : old > (s.Cloud && s.State == "run" ? 30 : 180);   // çalışan bulut oturumu 10 dakikada bir haber verir
                if (expired) { Drop(delegate(Ask a) { return a.Session == s.Id; }); sessions.Remove(s.Id); changed = true; continue; }
                bool quiet = Quiet(s);
                if (quiet != s.Quiet) { s.Quiet = quiet; changed = true; }
                if (s.State != "done" && !string.IsNullOrEmpty(s.Log)) check.Add(s);
            }
        }
        var stoppedIds = new List<string>();
        foreach (Session s in check) if (Stopped(s)) stoppedIds.Add(s.Id);
        if (stoppedIds.Count > 0)
            lock (sessions)
                foreach (string id in stoppedIds)
                {
                    Drop(delegate(Ask a) { return a.Session == id; });
                    if (sessions.Remove(id)) changed = true;
                }
        if (changed) Send();
    }

    // Haber vermeden kesilen iş "çalışıyor" diye kalmasın. Uzun süren tek bir komut da kaydı susturur, o yüzden satır silinmez
    static bool Quiet(Session s)
    {
        if (s.State != "run") return false;
        DateTime last = s.At;
        try { if (s.Log != "") { DateTime w = File.GetLastWriteTimeUtc(s.Log); if (w > last) last = w; } } catch (Exception) { }
        return (DateTime.UtcNow - last).TotalMinutes > (s.Cloud ? 20 : 10);   // çalışan bulut oturumu 10 dakikada bir haber verir
    }

    static double Ms(DateTime at) { return (at - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

    static bool Stopped(Session s)
    {
        if (string.IsNullOrEmpty(s.Log)) return false;
        try
        {
            DateTime at = File.GetLastWriteTimeUtc(s.Log);
            if (at == s.Read || at < s.At) return false;
            s.Read = at;
            using (var f = new FileStream(s.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                f.Seek(-Math.Min(f.Length, 4096), SeekOrigin.End);
                using (var sr = new StreamReader(f, Encoding.UTF8))
                {
                    string[] lines = sr.ReadToEnd().TrimEnd().Split('\n');
                    string tail = lines[lines.Length - 1];
                    return tail.Contains("[Request interrupted by user") || tail.Contains("\"isApiErrorMessage\":true");
                }
            }
        }
        catch (Exception) { return false; }
    }

    void Send()
    {
        var items = new List<object>();
        lock (sessions)
        {
            var all = new List<Session>(sessions.Values);
            all.Sort(delegate(Session a, Session b) { return b.At.CompareTo(a.At); });
            foreach (Session s in all)
            {
                Ask a = asks.FindLast(delegate(Ask x) { return x.Session == s.Id; });   // eskisi Claude'da yanıtlanmış olabilir
                items.Add(Json.Obj("id", s.Id, "ask", a == null ? null : Json.Obj("id", a.Id, "tool", a.Tool, "text", a.Text, "plain", a.Plain), "name", s.Name ?? "", "note", s.Note, "state", Quiet(s) ? "quiet" : s.State, "seen", s.Seen, "cloud", s.Cloud, "at", Ms(s.At), "since", Ms(s.Since)));
            }
            send(Json.Obj("on", on, "cloud", cloud == null ? "" : cloud.State, "error", error, "items", items));   // kilit içinde: sonra kurulan liste önce gitmesin
        }
    }
}
