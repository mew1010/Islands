// Claude ayarına kanca ekleme ve silme, oturum durumları, kullanım limitleri, Bluetooth türü ve toplantı bağlantısı. AudioTest çağırır
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

static class LiveTest
{
    static int fails;
    static void Is(string what, object got, object want) { if (!Equals(got, want)) { fails++; Console.WriteLine("BAŞARISIZ: " + what + "\n  gelen: " + got + "\n  beklenen: " + want); } }

    static long At(int year, int month, int day, int hour, int minute)
    {
        return (long)(new DateTime(year, month, day, hour, minute, 0).ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
    }

    // "yüzde sıfırlanma" ya da "yok"
    static string Limit(string text, string key)
    {
        var o = UsageLimits.Parse(text, new DateTime(2026, 12, 30, 14, 0, 0));
        var l = o == null ? null : (Dictionary<string, object>)o[key];
        return l == null ? "yok" : Json.Stringify(l["pct"]) + " " + l["reset"];
    }

    internal static int Limits()
    {
        string all = "Plan\r\n\r\nCurrent session: 23% used · resets 8pm (Europe/Istanbul)\r\nCurrent week (Opus only): 90% used · resets Jan 3, 9am\r\nCurrent week (all models): 41.5% used · resets Jan 2, 12pm (Europe/Istanbul)\r\n";
        Is("limit oturum", Limit(all, "five"), "23 " + At(2026, 12, 30, 20, 0));
        Is("limit hafta, yıl dönümü, modele ait hafta sayılmaz", Limit(all, "week"), "41.5 " + At(2027, 1, 2, 12, 0));
        Is("limit gün dönümü", Limit("Current session: 5% used · resets 1:30am", "five"), "5 " + At(2026, 12, 31, 1, 30));
        Is("limit az önce sıfırlandı", Limit("Current session: 5% used · resets 1:57pm", "five"), "5 " + At(2026, 12, 30, 13, 57));
        Is("limit yıl yazılı, gece yarısı", Limit("Current week: 100% used · resets January 2, 2027 at 12am", "week"), "100 " + At(2027, 1, 2, 0, 0));
        Is("limit sıfırlanma yok", Limit("Current session: 0% used", "five"), "0 0");
        Is("limit sıfırlanma okunamadı", Limit("Current session: 7% used · resets Foo 3, 9am", "five"), "7 0");
        Is("limit hafta yok", Limit("Current session: 5% used", "week"), "yok");
        Is("limit yalnız modele ait hafta", Limit("Current week (Sonnet only): 5% used", "week"), "yok");
        foreach (string s in new[] { "", "Total cost: $0.00", "Current session: çok% used" }) Is("limit bozuk metin " + s, UsageLimits.Parse(s, DateTime.Now), null);
        string agy = "{\"command\":{\"data\":{\"groups\":[{\"buckets\":[{\"id\":\"3p-5h\",\"remaining_fraction\":0.1}]},{\"buckets\":[{\"id\":\"gemini-weekly\",\"remaining_fraction\":0.68270695,\"reset_time\":\"2027-01-05T11:01:12Z\"},{\"id\":\"gemini-5h\",\"remaining_fraction\":1}]}]}}}";
        Is("agy limitleri: kullanılan, yalnız Gemini", Json.Stringify(UsageLimits.ParseAgy(agy)), "{\"five\":{\"pct\":0,\"reset\":0},\"week\":{\"pct\":31.7,\"reset\":1799146872000}}");
        foreach (string s in new[] { "{}", "[]", "{\"command\":{\"data\":{\"groups\":[{}]}}}" }) Is("agy bozuk çıktı " + s, UsageLimits.ParseAgy(s), null);
        return fails;
    }

    public static int Run()
    {
        Limits();
        string dir = Path.Combine(Path.GetTempPath(), "islands-live-" + Guid.NewGuid().ToString("N")), file = Path.Combine(dir, "settings.json");
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("ISLANDS_PROFILE_DIR", Path.Combine(dir, "profil"));
        try
        {
            // Kullanıcının kendi kancaları ve ayarları olduğu gibi kalır, bizimkiler iki kez eklenmez, silince dosya eski hâline döner
            string mine = "{\n  \"model\": \"opus\",\n  \"n\": 1.50,\n  \"note\": \"ş <&> \\\"q\\\" C:\\\\x\",\n  \"hooks\": {\n    \"Stop\": [\n      {\n        \"hooks\": [\n          {\n            \"type\": \"command\",\n            \"command\": \"ding\"\n          }\n        ]\n      }\n    ]\n  },\n  \"empty\": []\n}\n";
            File.WriteAllText(file, mine);
            ClaudeLink.Install(file, true);
            string once = File.ReadAllText(file);
            ClaudeLink.Install(file, true);
            Is("iki kez ekleme", File.ReadAllText(file), once);
            var hooks = (Dictionary<string, object>)Json.Read(file)["hooks"];
            Is("Stop grupları", ((object[])hooks["Stop"]).Length, 2);
            Is("olay sayısı", hooks.Count, 7);
            ClaudeLink.Install(file, false);
            Is("silince eski hâli", File.ReadAllText(file), mine);
            Is("yedek", File.ReadAllText(file + ".islands-yedek"), mine);

            foreach (string bad in new[] { "{ // yorum\n}", "[]", "{\"hooks\": 5}" })
            {
                File.WriteAllText(file, bad);
                bool threw = false;
                try { ClaudeLink.Install(file, true); } catch (Exception) { threw = true; }
                Is("okunamayan dosya " + bad, threw && File.ReadAllText(file) == bad, true);
            }
            File.Delete(file);
            ClaudeLink.Install(file, false);
            Is("olmayan dosya oluşmaz", File.Exists(file), false);

            // Olaylar gerçek kapıdan gelir
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", dir);
            Dictionary<string, object> last = null;
            using (var link = new ClaudeLink(delegate(Dictionary<string, object> o) { last = o; }))
            {
                Is("başta kapalı", last["on"], false);
                link.Set(true);
                string log = Path.Combine(dir, "a.jsonl");
                File.WriteAllText(log, "{}\n");
                Is("yanıt boş", Post("UserPromptSubmit", ",\"prompt\":\"ilk satır\\nikinci\",\"transcript_path\":\"" + log + "\"", null), "");
                Is("çalışıyor", State(last), "run proje ilk satır");
                Post("PermissionRequest", "", null); Is("onay", State(last), "ask proje ilk satır");
                // İzin sorusu bekletilir, cevap yalnız kendi isteğine gider
                Asked("izin ver", ref last, delegate(string id) { link.Answer("yok", false); link.Answer(id, true); }, "{\"hookSpecificOutput\":{\"hookEventName\":\"PermissionRequest\",\"decision\":{\"behavior\":\"allow\"}}}");
                Is("izinden sonra sürer", State(last), "run proje ilk satır");
                Asked("reddet", ref last, delegate(string id) { link.Answer(id, false); }, "\"behavior\":\"deny\"");
                Asked("Claude'da yanıtlandı", ref last, delegate { Post("PostToolUse", "", null); }, "");
                Asked("satır silindi", ref last, delegate { link.Remove("a"); }, "");
                Is("dontAsk bekletilmez", Post("PermissionRequest", Tool + ",\"permission_mode\":\"dontAsk\"", null), "");
                Is("soru aracı bekletilmez", Post("PermissionRequest", Tool.Replace("Bash", "AskUserQuestion"), null), "");
                Post("UserPromptSubmit", ",\"prompt\":\"ilk satır\\nikinci\",\"transcript_path\":\"" + log + "\"", null);
                Post("PermissionRequest", "", null);
                Post("Stop", "", "https://kotu.example"); Is("web sayfasının isteği sayılmaz", State(last), "ask proje ilk satır");
                Post("Stop", "", null); Is("bitti", State(last), "done proje ilk satır");
                File.WriteAllText(log, "{\"type\":\"custom-title\",\"customTitle\":\"Eski\"}\n{\"type\":\"custom-title\",\"customTitle\":\"Yaz planı\"}\n{}\n");
                Post("UserPromptSubmit", ",\"prompt\":\"x\"", null); Is("sohbetin adı", State(last), "run Yaz planı x");
                File.WriteAllText(log, "{\"message\":\"[Request interrupted by user]\"}\n");
                File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddSeconds(2));
                link.Tick(); Is("Esc ile kesilen düşer", State(last), "");
                Post("UserPromptSubmit", "", null); Post("SessionEnd", "", null); Is("kapanan düşer", State(last), "");
                link.Set(false);
                Is("kapandı", File.ReadAllText(file).Trim(), "{}");
                link.Set(true);
            }
            Is("program çıkınca kancalar silinir", File.ReadAllText(file).Trim(), "{}");
            using (var link = new ClaudeLink(delegate(Dictionary<string, object> o) { last = o; }))
            {
                Is("açılınca yine bağlanır", (bool)last["on"] && File.ReadAllText(file).Contains("47821"), true);
                new ClaudeLink(delegate(Dictionary<string, object> o) { last = o; });
                Is("kapı doluysa bağlı sayılmaz", last["on"] + " " + last["error"], "False port");
                link.Set(false);
            }
        }
        finally { Directory.Delete(dir, true); }

        using (var key = new System.Security.Cryptography.RSACryptoServiceProvider(2048) { PersistKeyInCsp = false })
        {
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("node", "tools/claude-bulut.mjs dene kanal " + ClaudeCloud.PublicKey(key)) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true });
            p.StandardInput.Write("{\"i\":\"a\",\"s\":\"run\",\"t\":1,\"n\":\"proje\",\"p\":\"" + string.Concat(System.Linq.Enumerable.Repeat("\\u015f", 90)) + "\"}"); p.StandardInput.Close();
            Dictionary<string, object> o = ClaudeCloud.Open(key, p.StandardOutput.ReadToEnd().Trim());
            Is("şifreli ileti", o["n"] + " " + ((string)o["p"]).StartsWith("\u015f\u015f"), "proje True");

            var p2 = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("node", "tools/agy-bulut.mjs dene kanal " + ClaudeCloud.PublicKey(key)) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true });
            p2.StandardInput.Write("{\"i\":\"b\",\"s\":\"ask\",\"t\":2,\"n\":\"agy\",\"p\":\"soru\"}"); p2.StandardInput.Close();
            Dictionary<string, object> o2 = ClaudeCloud.Open(key, p2.StandardOutput.ReadToEnd().Trim());
            Is("agy şifreli ileti", o2["n"] + " " + o2["s"] + " " + o2["p"], "agy ask soru");
        }
        {
            string pid, pstate, pname, pnote; DateTime pat;
            DateTime now = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
            Is("bulut eksik alan reddedilir", ClaudeCloud.ParseMessage(Json.Obj("s", "run", "i", "x"), now, out pid, out pstate, out pname, out pnote, out pat), false);
            Is("bulut bozuk zaman reddedilir", ClaudeCloud.ParseMessage(Json.Obj("s", "run", "i", "x", "t", "bad"), now, out pid, out pstate, out pname, out pnote, out pat), false);
            Is("bulut geçersiz durum reddedilir", ClaudeCloud.ParseMessage(Json.Obj("s", "hack", "i", "x", "t", 1000), now, out pid, out pstate, out pname, out pnote, out pat), false);
            double futureMs = (now.AddHours(5) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            Is("bulut gelecek zaman kısılır", ClaudeCloud.ParseMessage(Json.Obj("s", "run", "i", "x", "t", futureMs), now, out pid, out pstate, out pname, out pnote, out pat) && pat == now, true);
        }

        // Antigravity kanca ekleme/silme ve olay işleme
        string agyDir = Path.Combine(Path.GetTempPath(), "islands-agy-" + Guid.NewGuid().ToString("N")), agyFile = Path.Combine(agyDir, "hooks.json");
        Directory.CreateDirectory(agyDir);
        try
        {
            string existing = "{\n  \"user-hook\": {\n    \"Stop\": [\n      {\n        \"type\": \"command\",\n        \"command\": \"echo hi\"\n      }\n    ]\n  }\n}\n";
            File.WriteAllText(agyFile, existing);
            AgyLink.Install(agyFile, true);
            string installed = File.ReadAllText(agyFile);
            AgyLink.Install(agyFile, true);
            Is("agy iki kez ekleme", File.ReadAllText(agyFile), installed);
            var agyRoot = Json.Read(agyFile);
            Is("agy mevcut kanca korunur", agyRoot.ContainsKey("user-hook") && agyRoot.ContainsKey("islands-agy"), true);
            var agyHook = (Dictionary<string, object>)agyRoot["islands-agy"];
            Is("agy olay sayısı", agyHook.Count, 6);
            var preTool = (Dictionary<string, object>)((object[])agyHook["PreToolUse"])[0];
            Is("agy PreToolUse matcher", preTool["matcher"], "ask_question");
            AgyLink.Install(agyFile, false);
            Is("agy silince eski hâli", File.ReadAllText(agyFile), existing);
            Is("agy yedek", File.ReadAllText(agyFile + ".islands-yedek"), existing);

            Dictionary<string, object> agyLast = null;
            using (var agy = new AgyLink(delegate(Dictionary<string, object> o) { agyLast = o; }))
            {
                agy.On(Json.Obj("conversationId", "c1", "hookEventName", "SessionStart", "cwd", "C:\\kod\\deneme", "lastUserInput", "merhaba\nikinci satır"));
                Is("agy SessionStart", State(agyLast), "run deneme merhaba");
                agy.On(Json.Obj("conversationId", "c1", "hookEventName", "PreToolUse", "toolName", "ask_question", "cwd", "C:\\kod\\deneme"));
                Is("agy PreToolUse ask_question", State(agyLast), "ask deneme merhaba");
                agy.On(Json.Obj("conversationId", "c1", "hookEventName", "PreToolUse", "toolCall", Json.Obj("name", "read_file"), "cwd", "C:\\kod\\deneme"));
                Is("agy PreToolUse toolCall other", State(agyLast), "run deneme merhaba");
                agy.On(Json.Obj("conversationId", "c1", "hookEventName", "PreToolUse", "toolCall", Json.Obj("name", "ask_question"), "cwd", "C:\\kod\\deneme"));
                Is("agy PreToolUse toolCall ask_question", State(agyLast), "ask deneme merhaba");
                agy.On(Json.Obj("conversationId", "c1", "hookEventName", "Stop", "cwd", "C:\\kod\\deneme"));
                Is("agy Stop", State(agyLast), "done deneme merhaba");
                agy.Open("c1");
                Is("agy Open removes session", State(agyLast), "");
            }
        }
        finally { Directory.Delete(agyDir, true); }

        Is("kulaklık", IslandLive.KindOf(0x240404), "head"); Is("fare", IslandLive.KindOf(0x002580), "mouse"); Is("klavye", IslandLive.KindOf(0x002540), "keyboard"); Is("kol", IslandLive.KindOf(0x002508), "pad");
        Is("zoom", IslandLive.MeetingLink("https://uni.zoom.us/j/1"), true);
        foreach (string s in new[] { "https://evilzoom.us/j", "http://zoom.us/j", "https://zoom.us.x.com/", "file:///c:/x.exe", "calc.exe", null }) Is("açılmaz " + s, IslandLive.MeetingLink(s), false);
        Is("takvim linki", IslandLive.CalendarEventLink("https://calendar.google.com/calendar/render?action=TEMPLATE&text=Test"), true);
        foreach (string s in new[] { "http://calendar.google.com/calendar/render", "https://calendar.google.com.evil.com/", "https://evil.com/https://calendar.google.com/", "calc.exe", null }) Is("takvim açılmaz " + s, IslandLive.CalendarEventLink(s), false);
        Is("geçici ad", IslandLive.IsPartial("a.pdf.crdownload") && !IslandLive.IsPartial("a.pdf"), true);

        // Akıllı uygulama hariç tutma (HideApps)
        Is("hideApps eşleşir", Settings.IsExcludedApp("obs64", "obs64, valorant"), true);
        Is("hideApps büyük/küçük ve .exe", Settings.IsExcludedApp("VALORANT.exe", " obs64 , Valorant.EXE , "), true);
        Is("hideApps eşleşmez", Settings.IsExcludedApp("chrome", "obs64, valorant"), false);
        Is("hideApps boş", Settings.IsExcludedApp("obs64", " , "), false);

        // İzin metni: hiçbir şey gizlenmez
        Is("izin çok satır", Ask("{\"command\":\"a\\r\\nb\"}"), "a\nb|False");
        Is("izin fazla alan", Ask("{\"command\":\"a\",\"timeout\":5,\"run_in_background\":true}"), "a\ntimeout: 5\nrun_in_background: true|False");
        Is("izin yön çeviren harf", Ask("{\"command\":\"a\\u202eb\\u200b\"}"), "a\uFFFDb\uFFFD|True");
        Is("izin sekmeli komut hapta onaylanmaz", Ask("{\"command\":\"a\\tb\"}"), "a\tb|False");
        Is("izin metin olmayan komut", Ask("{\"command\":[\"rm\"],\"x\":\"y\"}"), "command: [\"rm\"]\nx: y|False");
        Is("izin komutsuz", Ask("{\"file_path\":\"C:/x\"}"), "file_path: C:/x|False");

        // Hızlı kısayollar (openShortcut)
        Is("kısayol https", IslandLive.AllowedShortcut("https://example.com"), true);
        Is("kısayol http", IslandLive.AllowedShortcut("http://localhost:5178"), true);
        Is("kısayol ms-settings", IslandLive.AllowedShortcut("ms-settings:display"), true);
        Is("kısayol klasör", IslandLive.AllowedShortcut(Path.GetTempPath()), true);
        foreach (string s in new[] { "", "   ", "calc.exe", "javascript:alert(1)", "file:///etc/passwd", "/yok/boyle/bir/dosya", null })
            Is("kısayol açılmaz " + s, IslandLive.AllowedShortcut(s), false);
        return fails;
    }

    static string State(Dictionary<string, object> o)
    {
        var items = (List<object>)o["items"];
        if (items.Count == 0) return "";
        var s = (Dictionary<string, object>)items[0];
        return s["state"] + " " + s["name"] + " " + s["note"];
    }

    const string Tool = ",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"npm test\",\"description\":\"d\"}";

    static void Asked(string what, ref Dictionary<string, object> last, Action<string> then, string want)
    {
        string got = null;
        var t = new System.Threading.Thread(delegate() { try { got = Post("PermissionRequest", Tool, null); } catch (Exception ex) { got = ex.Message; } });
        t.Start();
        Dictionary<string, object> ask = null;
        for (int i = 0; i < 100 && ask == null; i++)
        {
            System.Threading.Thread.Sleep(20);
            var items = (List<object>)last["items"];
            if (items.Count > 0) ask = ((Dictionary<string, object>)items[0])["ask"] as Dictionary<string, object>;
        }
        Is(what + ": soru", ask == null ? "yok" : ask["tool"] + " " + ask["text"] + " " + ask["plain"] + " " + (got == null), "Bash npm test True True");
        if (ask == null) return;
        then((string)ask["id"]);
        if (!t.Join(3000)) got = "yanıt gelmedi";
        Is(what + ": yanıt", want == "" ? got == "" : got != null && got.Contains(want), true);
    }

    static string Ask(string json)
    {
        bool plain;
        return ClaudeLink.AskText("Bash", (Dictionary<string, object>)Json.Parse(json), out plain) + "|" + plain;
    }

    static string Post(string ev, string more, string origin)
    {
        var r = (HttpWebRequest)WebRequest.Create("http://localhost:47821/islands/");
        r.Method = "POST"; r.Proxy = null;
        if (origin != null) r.Headers["Origin"] = origin;
        byte[] b = Encoding.UTF8.GetBytes("{\"session_id\":\"a\",\"cwd\":\"C:\\\\kod\\\\proje\",\"hook_event_name\":\"" + ev + "\"" + more + "}");
        using (Stream s = r.GetRequestStream()) s.Write(b, 0, b.Length);
        using (var a = new StreamReader(r.GetResponse().GetResponseStream())) return a.ReadToEnd();
    }
}
