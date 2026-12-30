// Ev paneli bağlantısı: adres ve komut doğrulaması, sahte yerel panelle giriş, durum, komut ve oturum bitişi
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

static class HomeTest
{
    const string Password = "cok-gizli-parola";
    static int fails;
    static void Is(string what, object got, object want) { if (!Equals(got, want)) { fails++; Console.WriteLine("BAŞARISIZ: " + what + "\n  gelen: " + got + "\n  beklenen: " + want); } }
    static string Url(string s) { Uri u = HomeLink.Address(s); return u == null ? null : u.ToString(); }

    // Sahte panel
    static volatile string mode = "";                      // "", locked, expired, error, big, redirect
    static readonly List<string> calls = new List<string>();
    static bool lamp;
    static int Calls() { lock (calls) return calls.Count; }
    static string LastPost() { lock (calls) return calls.FindLast(delegate(string s) { return s.StartsWith("POST /api/devices"); }); }

    static void Serve(HttpListener web)
    {
        while (true)
        {
            HttpListenerContext c;
            try { c = web.GetContext(); } catch (Exception) { return; }
            string body = new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEnd(), path = c.Request.RawUrl, reply;
            lock (calls) calls.Add(c.Request.HttpMethod + " " + path + " " + body);
            int code = 200;
            if (path == "/api/login")
            {
                code = mode == "locked" ? 429 : body == "{\"password\":\"" + Password + "\"}" ? 200 : 401;
                if (code == 200) c.Response.Headers.Add("Set-Cookie", "session=eyJhIjoxfQ==.imza; Path=/; Max-Age=1209600; HttpOnly; SameSite=lax");
                reply = "{}";
            }
            else if (mode == "expired" || c.Request.Headers["Cookie"] != "session=eyJhIjoxfQ==.imza") { code = 401; reply = "{\"detail\":\"giriş\"}"; }
            else if (mode == "error") { code = 502; reply = "{\"detail\":\"" + new string('x', 300) + "\"}"; }
            else if (mode == "big") reply = new string(' ', 2 << 20) + "{}";
            else if (mode == "redirect") { code = 302; c.Response.Headers["Location"] = "/baska"; reply = ""; }
            else
            {
                if (path.StartsWith("/api/devices/")) lamp = body.Contains("true");
                reply = "{\"ready\":true,\"auth\":true,\"rooms\":[\"Salon\",5],\"devices\":[{\"id\":\"l:1\",\"type\":\"light\",\"on\":" + (lamp ? "true" : "false") + "},{\"id\":\"k\",\"type\":\"camera\"},{\"id\":\"../x\",\"type\":\"light\"}]}";
            }
            byte[] data = Encoding.UTF8.GetBytes(reply);
            try { c.Response.StatusCode = code; c.Response.OutputStream.Write(data, 0, data.Length); c.Response.Close(); } catch (Exception) { }
        }
    }

    static readonly List<string> got = new List<string>();
    static void Post(object o) { lock (got) got.Add(Json.Stringify(o)); }
    static void Clear() { lock (got) got.Clear(); }
    static bool Wait(string part)
    {
        for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 7000; Thread.Sleep(20))
            lock (got) if (got.Exists(delegate(string s) { return s.Contains(part); })) return true;
        return false;
    }
    static void Expect(string what, string part) { if (!Wait(part)) lock (got) Is(what, string.Join("\n", got.ToArray()), part); }
    static string S(string state) { return "\"state\":\"" + state + "\""; }

    static int Main()
    {
        string dir = Path.Combine(Path.GetTempPath(), "islands-home-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("ISLANDS_PROFILE_DIR", dir);
        return Run(dir);
    }

    // Ayrı yöntem: HomeLink'in durağan alanları, onu kullanan yöntem derlenirken kurulur; profil klasörü o sırada belli olmalı
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(string dir)
    {
        if (Log.DataDir != Path.GetFullPath(dir)) { Console.WriteLine("BAŞARISIZ: test gerçek profile yazacaktı"); return 1; }
        string file = Path.Combine(dir, "home.dat");
        Directory.CreateDirectory(dir);
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            HomeLink.Protect = HomeLink.Unprotect = delegate(byte[] b) { byte[] x = (byte[])b.Clone(); for (int i = 0; i < x.Length; i++) x[i] ^= 90; return x; };

        Is("https eklenir", Url(" ev.example "), "https://ev.example/");
        Is("kapı kalır, yol atılır", Url("https://ev.example:8443/a/b?c=1#d"), "https://ev.example:8443/");
        Is("yerel http", Url("http://localhost:8080/x"), "http://localhost:8080/");
        Is("yerel http 127", Url("http://127.0.0.1:8080"), "http://127.0.0.1:8080/");
        foreach (string bad in new[] { null, "", "  ", "http://ev.example", "http://192.168.1.5", "http://localhost.ev.example", "ftp://ev.example", "file:///C:/x", "https://ali:sifre@ev.example", "ali@ev.example", "https://" })
            Is("geçersiz adres " + bad, Url(bad), null);

        Is("kimlik", HomeLink.Allowed("fan_10:a.b-c", "level"), true);
        foreach (string bad in new[] { null, "", ".", "..", "a/b", "a b", "a\n", "ç", new string('a', 81) }) Is("geçersiz kimlik " + bad, HomeLink.Allowed(bad, "set"), false);
        foreach (string bad in new[] { null, "", "SET", "privacy", "alarm", "reboot" }) Is("geçersiz komut " + bad, HomeLink.Allowed("a", bad), false);
        Is("cihaz listesi değil", HomeLink.Devices("x"), null);

        var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        string url = "http://localhost:" + port + "/";
        var web = new HttpListener(); web.Prefixes.Add(url); web.Start();
        new Thread(delegate() { Serve(web); }) { IsBackground = true }.Start();
        try
        {
            using (var home = new HomeLink(Post))
            {
                Expect("başta bağlı değil", S("off"));
                home.Login("http://ev.example", "x"); Expect("adres", S("url"));
                Clear(); home.Login("http://ev.example", "x"); Expect("aynı hata yeniden söylenir", S("url"));
                home.Login(url, "yanlis"); Expect("yanlış parola", S("wrong"));
                mode = "locked"; home.Login(url, Password); Expect("kilitli", S("locked"));
                mode = ""; Is("girilmeden dosya yok", File.Exists(file), false);
                Clear(); home.Login(url, Password);
                for (int i = 0; i < 200 && !File.Exists(file); i++) Thread.Sleep(20);
                Thread.Sleep(300);
                int before = Calls();
                Thread.Sleep(3500);
                Is("bölüm kapalıyken istek yok", Calls(), before);
                home.Open(true); Expect("durum", S("ok"));
                Expect("yalnız geçerli oda ve cihazlar", "\"host\":\"localhost\",\"rooms\":[\"Salon\"],\"devices\":[{\"id\":\"l:1\",\"type\":\"light\",\"on\":false}]");

                Clear(); before = Calls(); Thread.Sleep(3500);
                Is("yoklama sürer", Calls() > before, true);
                lock (got) Is("değişmeyen durum gitmez", got.Count, 0);

                home.Command("l:1", "alarm", true); home.Command("../x", "set", true);
                home.Command("l:1", "set", Json.Obj("on", true)); Expect("komut", "\"on\":true");
                Is("komut gövdesi", Uri.UnescapeDataString(LastPost()), "POST /api/devices/l:1 {\"command\":\"set\",\"value\":{\"on\":true}}");
                home.Command("l:1", "start", null);
                home.Command("l:1", "level", 2);
                for (int i = 0; i < 200 && !LastPost().Contains("level"); i++) Thread.Sleep(20);
                lock (calls)
                {
                    List<string> sent = calls.FindAll(delegate(string s) { return s.StartsWith("POST /api/devices"); });
                    Is("sıra, değersiz komut", sent.Count + " " + sent[1].EndsWith("{\"command\":\"start\"}"), "3 True");
                }
                Clear(); home.Resend(); Expect("yeniden gönder", S("ok"));

                Clear(); mode = "error"; home.Command("l:1", "set", true);
                Expect("komut hatası", "{\"t\":\"homeErr\",\"text\":\"" + new string('x', 200) + "\"}");
                Expect("ulaşılamıyor, cihazlar durur", S("net") + ",\"host\":\"localhost\",\"rooms\":[\"Salon\"],\"devices\":[{\"id\"");
                mode = ""; Clear(); Expect("geri geldi", S("ok"));
                mode = "big"; Clear(); Expect("büyük yanıt", S("net"));
                mode = ""; Clear(); Expect("büyükten sonra", S("ok"));
                mode = "redirect"; Clear(); Expect("yönlendirme", S("net"));
                lock (calls) Is("yönlendirme izlenmez", calls.Exists(delegate(string s) { return s.Contains("/baska"); }), false);
                mode = "";
            }
            string raw = Encoding.UTF8.GetString(File.ReadAllBytes(file)), plain = Encoding.UTF8.GetString(HomeLink.Unprotect(File.ReadAllBytes(file)));
            Is("dosya şifreli", raw.Contains("session") || raw.Contains("localhost"), false);
            Is("dosyada çerez var, parola yok", plain.Contains("session=") && !plain.Contains(Password), true);

            Clear();
            using (var home = new HomeLink(Post))
            {
                home.Open(true); Expect("yeniden açılınca bağlı", S("ok"));
                mode = "expired"; Expect("oturum bitti", S("login"));
                int before = Calls(); Thread.Sleep(3500);
                Is("oturum bitince yoklama durur", Calls(), before);
                mode = ""; Clear(); home.Login("", Password); Expect("yalnız parolayla giriş", S("ok"));
                home.Open(false); Clear(); home.Login("localhost", "yanlis"); Expect("bilinen ad bağlı adrese gider", S("wrong"));
                home.Logout(); Expect("çıkış", S("off") + ",\"host\":\"\",\"rooms\":[],\"devices\":[]");
                Is("dosya silindi", File.Exists(file), false);
            }
            File.WriteAllText(file, "bozuk"); Clear();
            using (new HomeLink(Post)) Expect("bozuk dosya", S("off"));
            string log = Path.Combine(dir, "host.log");
            if (File.Exists(log)) { string all = File.ReadAllText(log); Is("günlükte parola ve adres yok", all.Contains(Password) || all.Contains("localhost"), false); }
        }
        finally { web.Close(); Thread.Sleep(100); Directory.Delete(dir, true); }
        Console.WriteLine(fails == 0 ? "Tüm testler geçti" : fails + " test başarısız");
        return fails == 0 ? 0 : 1;
    }
}
