// Ev bölümü: kullanıcının kendi akıllı ev paneline (ışık, vantilatör, süpürge) ada adına bağlanır; sayfa panele doğrudan ulaşamaz.
// Giden iletiler: {t:'home', state, host, rooms, devices} ve {t:'homeErr', text}; text boşsa komut panele ulaşmamış olabilir.
// Yalnız adres ve oturum çerezi saklanır (DPAPI). Parola saklanmaz; parola da adres de günlüğe yazılmaz.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

sealed class HomeLink : IDisposable
{
    const int Every = 3000, Timeout = 8000, MaxBody = 1 << 20;
    static readonly string FilePath = Path.Combine(Log.DataDir, "home.dat");
    internal static Func<byte[], byte[]> Protect = Native.Protect, Unprotect = Native.Unprotect;   // Linux testinde DPAPI yok

    sealed class Link { public Uri At; public string Cookie; }   // Cookie null: oturum bitti, adres biliniyor

    readonly Action<object> post;
    readonly object gate = new object();                   // aşağıdaki her şeyi korur; ağ beklerken tutulmaz
    readonly Queue<Action> jobs = new Queue<Action>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    Link link;
    int epoch;                                             // bağlantı değişince artar: eskisinin yanıtı ve bekleyen komutları düşer
    long next, dropBefore = -1;
    bool open, stop;
    List<object> rooms = new List<object>(), devices = new List<object>();
    Dictionary<string, object> last;
    string sent, logged;
    volatile HttpWebRequest current;

    public HomeLink(Action<object> post)
    {
        this.post = post;
        new Thread(Loop) { IsBackground = true, Name = "Ev" }.Start();
    }

    public void Open(bool on)
    {
        lock (gate) { if (on && !open) next = 0; open = on; Monitor.Pulse(gate); }
    }

    // Adres boşsa ya da kutuda duran bilinen ad geldiyse bağlı adrese girilir: ad, http'yi ve kapı numarasını taşımaz
    public void Login(string url, string password)
    {
        lock (gate)
        {
            sent = null;                                   // yanıt öncekiyle aynı olsa da gider: sayfa bekliyor
            url = (url ?? "").Trim();
            bool known = url == "" || link != null && string.Equals(url, link.At.Host, StringComparison.OrdinalIgnoreCase);
            Uri at = known ? (link == null ? null : link.At) : Address(url);
            if (at == null) { Send("url", null); return; }
            if (string.IsNullOrEmpty(password)) { Send("wrong", at); return; }
            int asked = epoch;
            Queue(delegate { SignIn(at, password, asked); });
        }
    }

    public void Command(string id, string command, object value)
    {
        if (!Allowed(id, command)) return;
        lock (gate)
        {
            if (!open) return;
            int asked = epoch;
            long when = clock.ElapsedMilliseconds;
            Queue(delegate { Do(id, command, value, asked, when); });
        }
    }

    public void Logout()
    {
        lock (gate)
        {
            epoch++;
            link = null;
            jobs.Clear();
            rooms = new List<object>(); devices = new List<object>();
            try { File.Delete(FilePath); } catch (Exception ex) { Log.Write("Ev bağlantısı silinemedi: " + ex.GetType().Name); }
            Send("off", null);
        }
    }

    // Ağ geri geldi: açıksa sırası beklenmeden sorulur
    public void Retry() { lock (gate) { next = 0; Monitor.Pulse(gate); } }
    public void Resend() { lock (gate) if (last != null && !stop) post(last); }

    public void Dispose()
    {
        lock (gate) { stop = true; Monitor.Pulse(gate); }
        HttpWebRequest r = current;
        if (r != null) r.Abort();
    }

    // ---- Doğrulama ----
    static readonly string[] Commands = { "set", "color", "temp",                                   // ışık (set vantilatörde de var)
        "level", "speed", "natural", "swing", "angle", "timer", "led", "beep",                      // vantilatör
        "start", "pause", "stop", "dock", "locate", "fan", "rooms" };                               // süpürge
    static readonly string[] Kinds = { "light", "group", "fan", "vacuum" };                         // kamera yayını adresleri sayfaya gitmesin

    internal static bool Allowed(string id, string command)
    {
        // "." ve ".." adreste üst klasöre çıkar
        return id != null && Regex.IsMatch(id, @"^[A-Za-z0-9_.:-]{1,80}\z") && id.Trim('.') != "" && Array.IndexOf(Commands, command) >= 0;
    }

    // Panelin kök adresi; geçersizse null
    internal static Uri Address(string text)
    {
        text = (text ?? "").Trim();
        if (text.IndexOf("://", StringComparison.Ordinal) < 0) text = "https://" + text;
        Uri u;
        if (!Uri.TryCreate(text, UriKind.Absolute, out u) || u.Host == "" || u.UserInfo != "") return null;
        if (u.Scheme != "https" && !(u.Scheme == "http" && (u.Host == "localhost" || u.Host == "127.0.0.1"))) return null;
        return new Uri(u.GetLeftPart(UriPartial.Authority));
    }

    // Adanın gösterdiği türler; liste değilse null
    internal static List<object> Devices(object raw)
    {
        var all = raw as object[];
        if (all == null) return null;
        var list = new List<object>();
        foreach (object o in all)
        {
            var d = o as Dictionary<string, object>;
            object id, type;
            if (d != null && d.TryGetValue("id", out id) && d.TryGetValue("type", out type) && Allowed(id as string, "set") && Array.IndexOf(Kinds, type as string) >= 0) list.Add(d);
        }
        return list;
    }

    static Dictionary<string, object> Parse(string text)
    {
        try { return Json.Parse(text) as Dictionary<string, object>; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
    static object Get(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) ? v : null; }

    // ---- Arka plan ----
    void Queue(Action job) { jobs.Enqueue(job); Monitor.Pulse(gate); }

    void Loop()
    {
        lock (gate) if (link == null && epoch == 0) Load();
        while (true)
        {
            Action job;
            lock (gate)
            {
                while (!stop && jobs.Count == 0)
                {
                    long wait = open && link != null && link.Cookie != null ? next - clock.ElapsedMilliseconds : -1;
                    if (wait <= 0 && open && link != null && link.Cookie != null) break;
                    Monitor.Wait(gate, (int)wait);         // -1: uyandırılana dek
                }
                if (stop) return;
                job = jobs.Count > 0 ? jobs.Dequeue() : Poll;
            }
            try { job(); }
            catch (Exception ex) { Log.Write("Ev işi yarıda kaldı: " + ex.GetType().Name); }
        }
    }

    void Poll()
    {
        Link l; int asked;
        lock (gate)
        {
            next = clock.ElapsedMilliseconds + Every;      // iş beklenmedik biçimde düşse de dönüp durmasın
            l = link; asked = epoch;
            if (l == null || l.Cookie == null) return;
            if (last == null) Send("busy", null);
        }
        string text, cookie;
        int code = Request(l.At, "/api/state", l.Cookie, null, out text, out cookie);
        Dictionary<string, object> o = code == 200 ? Parse(text) : null;
        List<object> found = Devices(Get(o, "devices"));
        lock (gate)
        {
            if (asked != epoch) return;
            next = clock.ElapsedMilliseconds + Every;
            if (code == 401) { Expire(); return; }
            if (found == null || !string.IsNullOrEmpty(Get(o, "error") as string)) { Send("net", null); return; }
            devices = found;
            rooms = new List<object>();
            var names = Get(o, "rooms") as object[];
            if (names != null) foreach (object n in names) if (n is string) rooms.Add(n);
            Send(false.Equals(Get(o, "ready")) ? "busy" : "ok", null);   // panel cihazları hâlâ arıyor
        }
    }

    void SignIn(Uri at, string password, int asked)
    {
        lock (gate) { if (asked != epoch) return; Send("busy", at); }
        string text, cookie;
        int code = Request(at, "/api/login", null, Json.Obj("password", password), out text, out cookie);
        lock (gate)
        {
            if (asked != epoch) return;
            if (code == 200 && cookie != "")
            {
                epoch++;
                if (link == null || link.At != at) { rooms = new List<object>(); devices = new List<object>(); }
                link = new Link { At = at, Cookie = cookie };
                Save();
                next = 0;
            }
            else Send(code == 401 ? "wrong" : code == 429 ? "locked" : "net", at);
        }
    }

    void Do(string id, string command, object value, int asked, long when)
    {
        Link l;
        lock (gate)
        {
            l = link;
            // Panele ulaşılamazken biriken komutlar sonradan topluca uygulanmasın
            if (asked != epoch || l == null || l.Cookie == null || when < dropBefore) return;
        }
        Dictionary<string, object> body = Json.Obj("command", command);
        if (value != null) body["value"] = value;
        string text, cookie;
        int code = Request(l.At, "/api/devices/" + Uri.EscapeDataString(id), l.Cookie, body, out text, out cookie);
        Dictionary<string, object> o = Parse(text);
        List<object> found = code == 200 ? Devices(Get(o, "devices")) : null;
        lock (gate)
        {
            if (asked != epoch || stop) return;
            sent = null;                                   // sayfa sonucu önceden çizmiş olabilir: durum aynı kalsa da gider
            if (code == 401) { Expire(); return; }
            if (found != null) { devices = found; Send("ok", null); return; }
            string why = Get(o, "detail") as string ?? "";
            post(Json.Obj("t", "homeErr", "text", why.Length > 200 ? why.Substring(0, 200) : why));
            if (code == 0) { dropBefore = clock.ElapsedMilliseconds; Send("net", null); }
            next = 0;
        }
    }

    void Expire()
    {
        epoch++;
        link = new Link { At = link.At };
        Save();
        Send("login", null);
    }

    void Send(string state, Uri at)                        // gate içinde çağrılır; at: henüz bağlanılmamış adres
    {
        if (at == null && link != null) at = link.At;
        var o = Json.Obj("t", "home", "state", state, "host", at == null ? "" : at.Host, "rooms", rooms, "devices", devices);
        string json = Json.Stringify(o);
        if (stop || json == sent) return;
        sent = json; last = o;
        post(o);
    }

    // ---- Saklama ----
    void Load()
    {
        try
        {
            byte[] plain = File.Exists(FilePath) ? Unprotect(File.ReadAllBytes(FilePath)) : null;
            Dictionary<string, object> o = plain == null ? null : Parse(Encoding.UTF8.GetString(plain));
            Uri at = o == null ? null : Address(Get(o, "url") as string);
            if (at != null) link = new Link { At = at, Cookie = Get(o, "cookie") as string };
        }
        catch (Exception ex) { Log.Write("Ev bağlantısı okunamadı: " + ex.GetType().Name); }
        if (link == null) Send("off", null); else if (link.Cookie == null) Send("login", null);
    }

    void Save()
    {
        try
        {
            byte[] secret = Protect(Encoding.UTF8.GetBytes(Json.Stringify(Json.Obj("url", link.At.ToString(), "cookie", link.Cookie))));
            if (secret == null) throw new IOException();
            Directory.CreateDirectory(Log.DataDir);
            File.WriteAllBytes(FilePath, secret);
        }
        catch (Exception ex) { Log.Write("Ev bağlantısı kaydedilemedi: " + ex.GetType().Name); }   // bu oturumda yine çalışır
    }

    // ---- Ağ: HTTP durumu, panele ulaşılamazsa 0. Yönlendirme izlenmez, sertifika denetimi Windows'undur ----
    int Request(Uri at, string path, string cookie, object body, out string text, out string newCookie)
    {
        text = ""; newCookie = "";
        try
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;   // TLS 1.2
            var req = (HttpWebRequest)WebRequest.Create(new Uri(at, path));
            current = req;
            lock (gate) if (stop) return 0;
            req.Timeout = req.ReadWriteTimeout = Timeout;
            req.UserAgent = "Islands";
            req.AllowAutoRedirect = false;
            req.ServicePoint.Expect100Continue = false;
            if (cookie != null) req.Headers["Cookie"] = cookie; else req.CookieContainer = new CookieContainer();
            var spent = Stopwatch.StartNew();
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(Json.Stringify(body));
                req.Method = "POST";
                req.ContentType = "application/json";
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            HttpWebResponse r;
            try { r = (HttpWebResponse)req.GetResponse(); }
            catch (WebException ex) { r = ex.Response as HttpWebResponse; if (r == null) throw; }   // 4xx ve 5xx de yanıttır
            using (r)
            using (Stream input = r.GetResponseStream())
            using (var copy = new MemoryStream())
            {
                var part = new byte[16384];
                for (int n; (n = input.Read(part, 0, part.Length)) > 0; )
                {
                    copy.Write(part, 0, n);
                    if (copy.Length > MaxBody || spent.ElapsedMilliseconds > 2 * Timeout) { req.Abort(); throw new IOException(); }
                }
                text = Encoding.UTF8.GetString(copy.ToArray());
                var pairs = new List<string>();
                foreach (Cookie c in r.Cookies) if (!c.Expired) pairs.Add(c.Name + "=" + c.Value);
                newCookie = string.Join("; ", pairs.ToArray());
                logged = null;
                return (int)r.StatusCode;
            }
        }
        catch (Exception ex)                               // iletide adres geçebilir: yalnız türü yazılır
        {
            var web = ex as WebException;
            string what = ex.GetType().Name + (web == null ? "" : " " + web.Status);
            if (what != logged && !stop) Log.Write("Ev paneline ulaşılamadı: " + what);
            logged = what;
            text = "";
            return 0;
        }
        finally { current = null; }
    }
}
