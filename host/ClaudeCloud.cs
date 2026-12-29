// Buluttaki Claude Code oturumları (claude.ai, telefon). Bulut oturumu bu bilgisayara ulaşamaz; durumunu eşitleme veritabanında rastgele adlı bir belgeye şifreli yazar (firestore.rules, claudeStatus), burası okur.
// Gönderen tools/claude-bulut.mjs'tir; satırını (Line) kullanıcı bulut ortamının kurulum betiğine koyar. İletiyi yalnız buradaki gizli anahtar açar; anahtar DPAPI ile saklanır.
// Belgeyi yalnız sahibi kurar ve okur, bu yüzden Google ile giriş gerekir. Kullanıcı açmadıkça ağa çıkılmaz.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

sealed class ClaudeCloud : IDisposable
{
    public delegate void Status(string id, string state, string name, string note, DateTime at);
    readonly string filePath, scriptUrl, localScript;
    readonly Status status;
    readonly Action changed;
    Dictionary<string, object> saved;                      // {topic, key: XML, ok: ileti geldi}; null: kapalı
    readonly object setting = new object();                // iki kez basılan düğme iki kanal açmasın
    RSACryptoServiceProvider rsa;
    string error = "";                                     // signin | rules | net: kurulamadı ya da kalıcı okuma hatası
    DateTime busy;                                         // son haberden 20 dakika sonrasına dek sık bakılır
    int run;                                               // her aç/kapa artırır, eski dinleyici durur (Interlocked ile okunur/artırılır)

    public ClaudeCloud(Status status, Action changed)
        : this(status, changed, "claude-cloud.dat", "tools/claude-bulut.mjs", ".claude/islands-bulut.mjs") { }

    public ClaudeCloud(Status status, Action changed, string fileName, string repoScript, string localScript)
    {
        this.status = status; this.changed = changed;
        filePath = Path.Combine(Log.DataDir, fileName);
        scriptUrl = "https://raw.githubusercontent.com/mew1010/Islands/main/" + repoScript;
        this.localScript = localScript;
        try
        {
            if (!File.Exists(filePath)) return;
            byte[] plain = Native.Unprotect(File.ReadAllBytes(filePath));
            if (plain != null) Start(Json.Parse(Encoding.UTF8.GetString(plain)) as Dictionary<string, object>);
        }
        catch (Exception ex) { Log.Write("Bulut bağlantısı okunamadı: " + ex.GetType().Name); }
    }

    public string State
    {
        get
        {
            var s = saved;
            if (s == null) return error;
            if (!CloudSync.SignedIn) return "signin";
            if (!string.IsNullOrEmpty(error)) return error;
            object ok;
            return s.TryGetValue("ok", out ok) && true.Equals(ok) ? "ok" : "wait";
        }
    }

    // Ağ işidir, arka planda çağrılır
    public void Set(bool on) { lock (setting) Change(on); }
    void Change(bool on)
    {
        var old = saved;
        error = "";
        int code;
        if (!on)
        {
            Dispose();
            saved = null;
            if (File.Exists(filePath)) File.Delete(filePath);
            changed();
            if (old != null) CloudSync.ClaudeDoc("DELETE", (string)old["topic"], out code);
            return;
        }
        if (old != null) return;
        var random = new byte[24];
        using (var r = new RNGCryptoServiceProvider()) r.GetBytes(random);
        string topic = Url(random);                        // 32 harf
        if (!CloudSync.SignedIn) error = "signin";
        else
        {
            CloudSync.ClaudeDoc("PATCH", topic, out code);
            error = code == 200 ? "" : code == 403 ? "rules" : "net";
            if (error != "") Log.Write("Bulut bağlantısı kurulamadı: " + code);
        }
        if (error == "")
            using (var made = new RSACryptoServiceProvider(2048) { PersistKeyInCsp = false })
            {
                var s = Json.Obj("topic", topic, "key", made.ToXmlString(true), "ok", false);
                Save(s);
                Start(s);
            }
        changed();
    }

    void Save(Dictionary<string, object> s)
    {
        byte[] secret = Native.Protect(Encoding.UTF8.GetBytes(Json.Stringify(s)));
        if (secret == null) throw new CryptographicException();
        Directory.CreateDirectory(Log.DataDir);
        File.WriteAllBytes(filePath, secret);
    }

    static string Url(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

    // Bulut ortamının kurulum betiğine eklenecek satır; içinde gizli bilgi yoktur
    public string Line
    {
        get
        {
            lock (setting)
            {
                var s = saved;
                if (s == null || rsa == null) return "";
                object topic;
                if (!s.TryGetValue("topic", out topic) || !(topic is string)) return "";
                return "F=\"${HOME:-/root}/" + localScript + "\"; curl -fsSL --create-dirs " + scriptUrl + " -o \"$F\" && node \"$F\" kur " + topic + " " + PublicKey(rsa) + " || echo \"islands kurulamadi\"";
            }
        }
    }
    internal static string PublicKey(RSA key) { return Url(key.ExportParameters(false).Modulus); }

    void Start(Dictionary<string, object> s)
    {
        if (s == null) return;
        object keyXml, topicObj;
        if (!s.TryGetValue("key", out keyXml) || !(keyXml is string) || !s.TryGetValue("topic", out topicObj) || !(topicObj is string)) return;
        var next = new RSACryptoServiceProvider { PersistKeyInCsp = false };
        next.FromXmlString((string)keyXml);
        RSACryptoServiceProvider oldRsa;
        lock (setting)
        {
            oldRsa = rsa;
            rsa = next;
            saved = s;
        }
        if (oldRsa != null) oldRsa.Dispose();
        int mine = Interlocked.Increment(ref run);
        new Thread(delegate() { Listen(mine, (string)topicObj); }) { IsBackground = true, Name = "Bulut oturumları" }.Start();
    }

    public void Dispose()
    {
        Interlocked.Increment(ref run);
        RSACryptoServiceProvider oldRsa;
        lock (setting) { oldRsa = rsa; rsa = null; }
        if (oldRsa != null) oldRsa.Dispose();
    }

    void Listen(int mine, string topic)
    {
        var seen = new Dictionary<string, string>();       // yuva → son okunan ileti
        bool logged = false;
        while (Interlocked.CompareExchange(ref run, 0, 0) == mine)
        {
            int code, wait = 15;
            try
            {
                var doc = Json.Parse(CloudSync.ClaudeDoc("GET", topic, out code) ?? "") as Dictionary<string, object>;
                object v;
                if (code == 200 && doc != null && doc.TryGetValue("fields", out v) && v is Dictionary<string, object>)
                {
                    if (error == "rules" || error == "net") { error = ""; changed(); }
                    foreach (var f in (Dictionary<string, object>)v)
                    {
                        if (f.Key == "ownerId") continue;
                        var fv = f.Value as Dictionary<string, object>;
                        object mv;
                        if (fv == null || !fv.TryGetValue("stringValue", out mv)) continue;
                        string message = mv as string, old;
                        if (message == null || (seen.TryGetValue(f.Key, out old) && old == message)) continue;
                        seen[f.Key] = message;
                        if (Interlocked.CompareExchange(ref run, 0, 0) == mine) Read(message);
                    }
                }
                else if (code != 200)
                {
                    wait = 60;
                    if (code == 403 || code == 404) error = code == 403 ? "rules" : "net";
                    changed();
                    if (!logged) { logged = true; Log.Write("Bulut oturumları okunamadı, yeniden denenecek: " + code); }
                }
                if (DateTime.UtcNow < busy) wait = 5;      // günlük ücretsiz okuma hakkı için boştayken seyrek
            }
            catch (Exception ex) { if (!logged) { logged = true; Log.Write("Bulut oturumları okunamadı: " + ex.GetType().Name); } wait = 60; }
            for (int i = 0; i < wait && Interlocked.CompareExchange(ref run, 0, 0) == mine; i++) Thread.Sleep(1000);
        }
    }

    internal static bool ParseMessage(Dictionary<string, object> o, DateTime nowUtc, out string id, out string state, out string name, out string note, out DateTime at)
    {
        id = state = name = note = "";
        at = nowUtc;
        if (o == null) return false;
        object sv, iv, tv, nv, pv;
        if (!o.TryGetValue("s", out sv) || !o.TryGetValue("i", out iv) || !o.TryGetValue("t", out tv)) return false;
        state = sv as string;
        if (state != "run" && state != "ask" && state != "done" && state != "end") return false;
        id = iv as string;
        if (string.IsNullOrEmpty(id)) return false;
        double ms;
        try { ms = Convert.ToDouble(tv); } catch (Exception) { return false; }
        if (double.IsNaN(ms) || double.IsInfinity(ms) || ms < 0) return false;
        try { at = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms); } catch (Exception) { at = nowUtc; }
        if (at > nowUtc) at = nowUtc;
        name = o.TryGetValue("n", out nv) ? (nv as string ?? "") : "";
        note = o.TryGetValue("p", out pv) ? (pv as string ?? "") : "";
        return true;
    }

    void Read(string message)
    {
        Dictionary<string, object> o;
        lock (setting)
        {
            if (rsa == null) return;
            try { o = Open(rsa, message); } catch (Exception) { return; }   // başkasının ya da eski anahtarın iletisi
        }
        string id, state, name, note;
        DateTime at;
        if (!ParseMessage(o, DateTime.UtcNow, out id, out state, out name, out note, out at)) return;
        lock (setting)
        {
            var s = saved;
            if (s != null && !true.Equals(s["ok"])) { s["ok"] = true; try { Save(s); } catch (Exception) { } }
        }
        if (state != "end" && at.AddMinutes(20) > busy) busy = at.AddMinutes(20);
        status("cloud-" + id, state, name, note, at);
    }

    internal static Dictionary<string, object> Open(RSACryptoServiceProvider key, string message)
    {
        return (Dictionary<string, object>)Json.Parse(Encoding.UTF8.GetString(key.Decrypt(Convert.FromBase64String(message), true)));
    }
}
