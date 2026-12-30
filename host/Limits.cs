// Claude'un 5 saatlik ve haftalık kullanım limitleri: claude.exe'nin /usage çıktısından okunur, yalnız Claude bağlıyken (ClaudeLink) çalışır.
// Adaya {t:'limits'} gider: five ve week {pct, reset} ya da null, at; hiç okunamadıysa error:1, bağlantı kapalıysa off:1. Zamanlar unix ms, reset 0: bilinmiyor.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

sealed class ClaudeLimits : IDisposable
{
    readonly Action<Dictionary<string, object>> send;
    readonly object gate = new object();                   // aşağıdakilerin kilidi
    bool known, on, busy, good, stop;
    DateTime tried;
    Process running;
    string logged = "";

    public ClaudeLimits(Action<Dictionary<string, object>> send) { this.send = send; }

    public void Set(bool want)
    {
        lock (gate)
        {
            if (known && on == want) return;
            known = true; on = want; good = false; tried = DateTime.MinValue;
            if (!want) send(Json.Obj("off", 1));
        }
    }

    public void Tick() { ReadIfOlder(10); }
    public void Opened() { ReadIfOlder(2); }

    void ReadIfOlder(int minutes)
    {
        lock (gate)
        {
            if (!on || busy || stop || (DateTime.UtcNow - tried).TotalMinutes < minutes) return;
            busy = true; tried = DateTime.UtcNow;
        }
        IslandLive.Run("Claude limitleri", Read);
    }

    void Read()
    {
        Dictionary<string, object> o = null;
        string error = "limit satırı yok";
        try { o = Parse(Usage(), DateTime.Now); }
        catch (Exception ex) { error = ex.GetBaseException().Message; }
        lock (gate)
        {
            busy = false;
            if (!on || stop) return;                       // okurken bağlantı kapandı
            if (o != null) { good = true; o["at"] = Ms(DateTime.UtcNow); send(o); return; }
            if (!good) send(Json.Obj("error", 1));
            if (error != logged) Log.Write("Claude limitleri okunamadı: " + (logged = error));
        }
    }

    public void Dispose() { lock (gate) { stop = true; Kill(); } }
    void Kill() { if (running != null) try { running.Kill(); } catch (Exception) { } }   // o anda kendisi kapanmış olabilir

    string Usage()
    {
        string exe = FindExe();
        if (exe == null) throw new FileNotFoundException("claude.exe bulunamadı");
        var info = new ProcessStartInfo(exe, "-p /usage --output-format json --no-session-persistence --safe-mode")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
            RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        };
        using (var p = new Process { StartInfo = info })
        {
            lock (gate)
            {
                if (stop) return "";
                p.Start();
                running = p;
            }
            try
            {
                p.StandardInput.Close();
                var output = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(60000)) throw new TimeoutException("claude 60 saniyede yanıt vermedi");
                if (!output.Wait(5000)) throw new TimeoutException("claude çıktısı kapanmadı");   // arkada kalan alt süreç açık tutabilir
                object text = null;
                var json = Json.Parse(output.Result) as Dictionary<string, object>;
                if (json != null) json.TryGetValue("result", out text);
                return text as string ?? "";
            }
            finally { lock (gate) { if (!p.HasExited) Kill(); running = null; } }
        }
    }

    // Masaüstü uygulaması claude.exe'yi sürüm adlı klasörde tutar ve güncellemede değiştirir: en yenisi alınır
    static string FindExe()
    {
        var dirs = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data") };
        foreach (string part in new[] { "*", "claude-code", "*", "*" })
        {
            var next = new List<string>();
            foreach (string d in dirs) if (Directory.Exists(d)) next.AddRange(Directory.GetDirectories(d, part));
            dirs = next;
        }
        string best = null;
        foreach (string d in dirs)
        {
            string exe = Path.Combine(d, "claude.exe");
            if (File.Exists(exe) && (best == null || File.GetLastWriteTimeUtc(exe) > File.GetLastWriteTimeUtc(best))) best = exe;
        }
        if (best != null) return best;
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin\claude.exe");
        if (File.Exists(local)) return local;
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            string dir = entry.Trim().Trim('"').TrimEnd('\\') + "\\";
            if (dir == "\\" || dir.IndexOf(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0) continue;   // oradaki, masaüstü uygulamasıdır
            // shortcut: npm kurulumunun claude.cmd'si zaman aşımında öldürülünce altındaki node kalabilir; görülürse süreç ağacı öldürülür
            foreach (string name in new[] { "claude.exe", "claude.cmd" }) if (File.Exists(dir + name)) return dir + name;
        }
        return null;
    }

    // ---- Ayrıştırma (LiveTest dener). now yerel saattir; hiç limit satırı yoksa null ----
    const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    internal static Dictionary<string, object> Parse(string text, DateTime now)
    {
        object five = null, week = null;
        foreach (Match m in Regex.Matches(text.Replace("\r", ""), @"^\W*Current (session|week)(?: \(([^)]+)\))?:?\s*(\d+(?:\.\d+)?)% used(?:.*?resets (.+))?$", Loose | RegexOptions.Multiline))
        {
            string scope = m.Groups[2].Value;
            var limit = Json.Obj("pct", Math.Min(100, double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)), "reset", Reset(m.Groups[4].Value, now));
            if (m.Groups[1].Value.Equals("session", StringComparison.OrdinalIgnoreCase)) five = five ?? limit;
            else if (scope == "" || scope.Equals("all models", StringComparison.OrdinalIgnoreCase)) week = week ?? limit;   // tek modele ait hafta sayılmaz
        }
        return five == null && week == null ? null : Json.Obj("five", five, "week", week);
    }

    // "Dec 30, 12pm (Europe/Istanbul)" ya da "8pm (Europe/Istanbul)"; saat dilimi bu bilgisayarınki
    static long Reset(string text, DateTime now)
    {
        Match m = Regex.Match(text, @"^(?:([a-z]{3})[a-z]* (\d{1,2})(?:,? (\d{4}))?(?:,| at)? )?(\d{1,2})(?::(\d{2}))?\s?([ap])m", Loose);
        if (!m.Success) return 0;
        double minutes = (int.Parse(m.Groups[4].Value) % 12 + (m.Groups[6].Value.ToLowerInvariant() == "p" ? 12 : 0)) * 60 + (m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 0);
        DateTime d;
        if (m.Groups[1].Success)
        {
            int month = "janfebmaraprmayjunjulaugsepoctnovdec".IndexOf(m.Groups[1].Value.ToLowerInvariant(), StringComparison.Ordinal);
            int year = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : now.Year;
            if (month < 0 || month % 3 != 0 || year < 2000 || year > 9000) return 0;
            d = new DateTime(year, month / 3 + 1, 1).AddDays(int.Parse(m.Groups[2].Value) - 1).AddMinutes(minutes);
            if (!m.Groups[3].Success && (now - d).TotalDays > 180) d = d.AddYears(1);
        }
        else
        {
            d = now.Date.AddMinutes(minutes);
            if ((now - d).TotalMinutes > 5) d = d.AddDays(1);
        }
        return Ms(d.ToUniversalTime());
    }

    static long Ms(DateTime utc) { return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
}
