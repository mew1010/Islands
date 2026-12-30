// Yan adaların verileri: ses/parlaklık göstergesi, kullanılan mikrofon ve kamera, cihaz pilleri, indirmeler, dosya rafı ve takvim adresi.
// Claude oturumları ClaudeLink.cs'te, kullanım limitleri Limits.cs'tedir. İletiler island.html'in başındaki yorumda listelidir. Raftaki dosyaların yalnız yolu, o da yalnız bellekte tutulur.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class IslandLive : IDisposable
{
    readonly Action<string> post;
    readonly Dictionary<string, string> sent = new Dictionary<string, string>();   // ileti türü → son gönderilen; kilidi kendisi
    readonly HashSet<string> failed = new HashSet<string>();
    readonly AudioWatch audio = new AudioWatch();
    readonly UsageLimits limits, agyLimits;
    readonly ClaudeLink claude;
    readonly AgyLink agy;
    readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
    volatile bool hidden, stop;

    public IslandLive(Action<string> post)
    {
        this.post = post;
        limits = new UsageLimits(false, delegate(Dictionary<string, object> o) { Send("limits", o); });
        agyLimits = new UsageLimits(true, delegate(Dictionary<string, object> o) { Send("agyLimits", o); });
        claude = new ClaudeLink(delegate(Dictionary<string, object> o) { Send("claude", o); limits.Set((bool)o["on"]); });
        agy = new AgyLink(delegate(Dictionary<string, object> o) { Send("agy", o); agyLimits.Set((bool)o["on"]); });
        Run("Yan adalar", Loop);
        Run("Parlaklık", WatchBrightness);
    }

    internal static void Run(string name, ThreadStart work) { new Thread(work) { IsBackground = true, Name = name }.Start(); }
    public void SetHidden(bool on) { hidden = on; }
    public void Dispose()
    {
        stop = true;
        limits.Dispose();
        agyLimits.Dispose();
        claude.Dispose();
        agy.Dispose();
        lock (watchers) { foreach (FileSystemWatcher w in watchers) w.Dispose(); watchers.Clear(); }
    }

    // Adanın iletisi buraya aitse true (arayüz iş parçacığında çağrılır)
    public bool OnPage(string t, Dictionary<string, object> m)
    {
        object v, id;
        m.TryGetValue("v", out v); m.TryGetValue("id", out id);
        string s = v as string;
        switch (t)
        {
            case "hello":                                  // sayfa yeni açıldı: bilinen her şey yeniden gider
                lock (sent) foreach (string json in sent.Values) post(json);
                ThreadPool.QueueUserWorkItem(delegate { LoadCalendar(); });
                return false;                              // IslandFeeds de görsün
            case "claudeLink": claude.Set(v is int && (int)v == 1); return true;
            case "claudeCloud": bool cloudOn = v is int && (int)v == 1; ThreadPool.QueueUserWorkItem(delegate { claude.SetCloud(cloudOn); }); return true;
            case "cloudCopy": if (claude.CloudLine != "") try { Clipboard.SetText(claude.CloudLine); } catch (ExternalException) { } return true;
            case "claudeSeen": claude.Seen(); return true;
            case "limitsRead": limits.Opened(); agyLimits.Opened(); return true;
            case "claudeOpen": claude.Open(id as string); return true;
            case "claudeDel": claude.Remove(id as string); return true;
            case "claudeAnswer": claude.Answer(id as string, v is int && (int)v == 1); return true;
            case "agyDel": agy.Remove(id as string); return true;
            case "micMute":
                bool micOff = v is int && (int)v == 1;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    Try("mikrofonu kapatma", delegate { AudioWatch.MuteMics(micOff); MicByUs(micOff); });
                    lock (sent) sent.Remove("inUse");      // sayfa sonucu peşin çizdi: olmadıysa da gerçek durum gider
                    Try("mikrofon ve kamera", SendInUse);
                });
                return true;
            case "agyLink": agy.Set(v is int && (int)v == 1); return true;
            case "agyCloud": bool agyCloudOn = v is int && (int)v == 1; ThreadPool.QueueUserWorkItem(delegate { agy.SetCloud(agyCloudOn); }); return true;
            case "agyCloudCopy": if (agy.CloudLine != "") try { Clipboard.SetText(agy.CloudLine); } catch (ExternalException) { } return true;
            case "agySeen": agy.Seen(); return true;
            case "agyOpen": agy.Open(id as string); return true;
            case "drop":
                object paths;
                if (m.TryGetValue("paths", out paths)) foreach (string p in (string[])paths) AddLater(p, "drop");
                return true;
            case "shelfOpen": case "shelfShow":
                string path = PathOf(id as string);
                if (path != null) try { if (t == "shelfOpen") Process.Start(path); else Process.Start("explorer.exe", "/select,\"" + path + "\""); }
                    catch (Exception ex) { Log.Write("Raftaki dosya açılamadı: " + ex.GetType().Name); }
                return true;
            case "shelfDel": lock (shelf) shelf.RemoveAll(delegate(Item i) { return i.Id == id as string; }); SendShelf(""); return true;
            case "shelfClear": lock (shelf) shelf.Clear(); SendShelf(""); return true;
            case "calUrl": ThreadPool.QueueUserWorkItem(delegate { Try("takvim", delegate { SetCalendar(s ?? ""); }); }); return true;
            case "join": if (MeetingLink(s)) try { Process.Start(s); } catch (Exception ex) { Log.Write("Toplantı bağlantısı açılamadı: " + ex.GetType().Name); } return true;
            case "openUrl":
                if (CalendarEventLink(s)) try { Process.Start(s); } catch (Exception ex) { Log.Write("Takvim bağlantısı açılamadı: " + ex.GetType().Name); }
                return true;
            case "openShortcut":
            {
                string target = (s ?? "").Trim();
                if (AllowedShortcut(target))
                    try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
                    catch (Exception ex) { Log.Write("Kısayol açılamadı: " + ex.GetType().Name); }
                return true;
            }
        }
        return false;
    }

    void Loop()
    {
        int tick = 0;
        DateTime quiet = DateTime.MinValue;                // ses aygıtı yokken 5 sn'de bir denenir
        while (!stop)
        {
            if (!hidden && DateTime.UtcNow > quiet && !Try("ses", Volume)) quiet = DateTime.UtcNow.AddSeconds(5);
            if (tick % 5 == 0) Try("indirme", Downloads);
            if (!hidden && tick % 7 == 0)
            {
                Try("mikrofon ve kamera", SendInUse);
                Try("piller", Batteries);
                Try("raf", Prune);
            }
            if (tick % 17 == 0) { Try("Claude", claude.Tick); Try("Antigravity", agy.Tick); if (!hidden) { Try("Claude limitleri", limits.Tick); Try("Antigravity limitleri", agyLimits.Tick); } }
            if (tick % 200 == 0) Try("indirme klasörü", WatchDownloads);
            if (tick % (calendarFails > 0 && calendarFails < 10 ? 100 : 2000) == 99) ThreadPool.QueueUserWorkItem(delegate { LoadCalendar(); });   // 10 dakikada bir; alınamadıysa 30 sn sonra yeniden
            tick = (tick + 1) % 2000000;
            Thread.Sleep(300);
        }
    }

    bool Try(string what, Action a)
    {
        try { a(); return true; }
        catch (Exception ex)
        {
            bool first;
            lock (failed) first = failed.Add(what + ex.GetType().Name);
            if (first) Log.Write("Yan ada verisi alınamadı (" + what + "): " + ex.GetBaseException().Message);
            return false;
        }
    }

    void Send(string t, Dictionary<string, object> o)
    {
        o["t"] = t;
        string json = Json.Stringify(o), old;
        lock (sent)
        {
            if (sent.TryGetValue(t, out old) && old == json) return;
            sent[t] = json;
            post(json);
        }
    }

    // ---- Ses ve parlaklık göstergesi: hangi yoldan değişirse değişsin ----
    int volume = -1;
    void Volume()
    {
        int v = audio.Master();
        if (volume >= 0 && v != volume) post(Json.Stringify(Json.Obj("t", "hud", "k", "vol", "v", v)));
        volume = v;
    }

    // Yalnız dizüstünün kendi ekranı bildirir. Ortam ışığına göre ağır ağır kayan parlaklık gösterilmez, tuşla gelen adım gösterilir
    void WatchBrightness()
    {
        try
        {
            dynamic wmi = Marshal.BindToMoniker(@"winmgmts:\\.\root\wmi");
            int last = -1, from = -1;
            foreach (dynamic b in wmi.ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE")) { last = (int)b.CurrentBrightness; break; }
            dynamic events = wmi.ExecNotificationQuery("SELECT * FROM WmiMonitorBrightnessEvent");
            DateTime at = DateTime.MinValue;
            while (!stop)
            {
                dynamic e = events.NextEvent();
                int v = (int)e.Brightness;
                if ((DateTime.UtcNow - at).TotalMilliseconds > 1500) from = last;
                at = DateTime.UtcNow; last = v;
                if (from >= 0 && Math.Abs(v - from) >= 5 && !hidden) post(Json.Stringify(Json.Obj("t", "hud", "k", "bright", "v", v)));
            }
        }
        catch (Exception ex) { Log.Write("Parlaklık değişimi izlenemiyor: " + ex.GetBaseException().Message); }
    }

    // Mikrofonu ada kapattıysa kullanan uygulama kalmasa da söylenir, yoksa kapalı unutulur
    // İşaret dosyada durur: Islands güncellenince açık bir görüşmede mikrofon kendiliğinden açılmaz, kapalı olduğu yine yazar
    static readonly string MicMarker = Path.Combine(Log.DataDir, "mic-off");
    volatile bool micByUs = File.Exists(MicMarker);
    void MicByUs(bool on)
    {
        micByUs = on;
        if (on) { Directory.CreateDirectory(Log.DataDir); File.WriteAllText(MicMarker, ""); }
        else File.Delete(MicMarker);
    }
    void SendInUse()
    {
        List<string> mic = InUse("microphone");
        bool off = (mic.Count > 0 || micByUs) && AudioWatch.MicsMuted();
        if (!off && micByUs) MicByUs(false);
        Send("inUse", Json.Obj("mic", mic, "cam", InUse("webcam"), "micOff", off));
    }

    // ---- Mikrofon ve kamera: Windows'un gizlilik kaydında kullanımı sürenlerin "bitiş" değeri 0'dır ----
    static List<string> InUse(string what)
    {
        var apps = new List<string>();
        foreach (string sub in new[] { "", @"\NonPackaged" })
            using (RegistryKey all = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + what + sub))
            {
                if (all == null) continue;
                foreach (string key in all.GetSubKeyNames())
                    using (RegistryKey app = all.OpenSubKey(key))
                    {
                        if (app == null) continue;
                        object start = app.GetValue("LastUsedTimeStart"), end = app.GetValue("LastUsedTimeStop");
                        if (!(start is long) || (long)start == 0 || !(end is long) || (long)end != 0) continue;
                        string name = sub == "" ? IslandFeeds.AppName(key + "!App") : Path.GetFileNameWithoutExtension(key.Replace('#', '\\'));
                        if (sub != "")                     // çöken program bitişini yazamaz: süreci yoksa sayılmaz
                        {
                            Process[] running = Process.GetProcessesByName(name);
                            foreach (Process p in running) p.Dispose();
                            if (running.Length == 0) continue;
                        }
                        if (!apps.Contains(name)) apps.Add(name);
                    }
            }
        return apps;
    }

    // ---- Piller: dizüstü ile pilini Windows'a bildiren bağlı Bluetooth cihazları ----
    // shortcut: USB alıcılı fare ve klavyeler pilini yalnız kendi programına söyler, görünmez; istenirse marka marka HID++ gibi protokoller eklenir
    [StructLayout(LayoutKind.Sequential)] struct DevInfo { public int Size; public Guid Class; public int Inst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Set; public int Id; public PropKey(string set, int id) { Set = new Guid(set); Id = id; } }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevsW(IntPtr cls, string enumerator, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref DevInfo info);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref DevInfo info, ref PropKey key, out int type, byte[] data, int size, out int needed, int flags);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    static PropKey battery = new PropKey("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2), connected = new PropKey("83DA6326-97A6-4088-9453-A1923F573B29", 15),
        container = new PropKey("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C", 2), instance = new PropKey("78C34FC8-104A-4ACA-9EA4-524D52996E57", 256),
        devName = new PropKey("B725F130-47EF-101A-A5F1-02608C9EEBAC", 10), devClass = new PropKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 9),
        deviceKind = new PropKey("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A", 10);

    sealed class Device { public string Name = ""; public int Percent = -1; public bool On; public string Kind = "other"; }
    DateTime batteriesAt;
    List<object> devices = new List<object>();

    void Batteries()
    {
        if ((DateTime.UtcNow - batteriesAt).TotalSeconds > 20) { batteriesAt = DateTime.UtcNow; devices = BluetoothDevices(); }
        var items = new List<object>();
        PowerStatus power = SystemInformation.PowerStatus;
        if ((power.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && power.BatteryLifePercent <= 1)
            items.Add(Json.Obj("id", "pc", "name", "", "kind", "pc", "pct", (int)Math.Round(power.BatteryLifePercent * 100), "charging", power.PowerLineStatus == PowerLineStatus.Online));
        items.AddRange(devices);
        Send("batt", Json.Obj("items", items));
    }

    static byte[] Prop(IntPtr set, ref DevInfo info, PropKey key)
    {
        int type, needed;
        var data = new byte[1024];
        if (!SetupDiGetDevicePropertyW(set, ref info, ref key, out type, data, data.Length, out needed, 0)) return null;
        Array.Resize(ref data, needed);
        return data;
    }
    static string Text(byte[] data) { return data == null ? "" : Encoding.Unicode.GetString(data).TrimEnd('\0'); }

    // Bir cihazın düğümleri aynı kapsayıcı kimliğini taşır: pil birinde, ad ve bağlantı ötekinde olabilir
    static List<object> BluetoothDevices()
    {
        var found = new Dictionary<string, Device>();
        foreach (string enumerator in new[] { "BTHENUM", "BTHLE", "HID" })
        {
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, 2 | 4 /* bağlı olanlar, bütün sınıflar */);
            if (set == new IntPtr(-1)) continue;
            try
            {
                var info = new DevInfo { Size = Marshal.SizeOf(typeof(DevInfo)) };
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref info); i++)
                {
                    byte[] group = Prop(set, ref info, container);
                    if (group == null || group.Length != 16) continue;
                    string key = new Guid(group).ToString("N");
                    Device d;
                    if (!found.TryGetValue(key, out d)) { if (enumerator == "HID") continue; found[key] = d = new Device(); }
                    if (enumerator == "HID")
                    {
                        string c = Text(Prop(set, ref info, devClass));
                        if (c == "Mouse" && d.Kind != "keyboard") d.Kind = "mouse"; else if (c == "Keyboard" && d.Kind == "other") d.Kind = "keyboard";
                        continue;
                    }
                    byte[] b = Prop(set, ref info, battery), on = Prop(set, ref info, connected), kind = Prop(set, ref info, deviceKind);
                    if (b != null && b.Length > 0 && b[0] <= 100) d.Percent = b[0];
                    if (on != null && on.Length > 0 && on[0] != 0) d.On = true;
                    if (kind != null && kind.Length == 4) d.Kind = KindOf(BitConverter.ToInt32(kind, 0));
                    string name = Text(Prop(set, ref info, devName));
                    if (name != "" && (d.Name == "" || Text(Prop(set, ref info, instance)).IndexOf("\\DEV_", StringComparison.OrdinalIgnoreCase) > 0)) d.Name = name;
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
        var list = new List<object>();
        foreach (var kv in found)
            if (kv.Value.On && kv.Value.Percent >= 0) list.Add(Json.Obj("id", kv.Key, "name", kv.Value.Name, "kind", kv.Value.Kind, "pct", kv.Value.Percent, "charging", false));
        return list;
    }

    // Bluetooth "cihaz sınıfı": 8-12. bitler ana tür, çevre birimlerinde 6-7. bitler klavye ve işaretçi
    internal static string KindOf(int cod)
    {
        int major = cod >> 8 & 31, minor = cod >> 2 & 63;
        if (major == 4) return "head";
        if (major == 2) return "phone";
        if (major != 5) return "other";
        return (minor & 32) != 0 ? "mouse" : (minor & 16) != 0 ? "keyboard" : (minor & 15) == 1 || (minor & 15) == 2 ? "pad" : "other";
    }

    // ---- İndirmeler ----
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    static string Folder(string id)
    {
        var guid = new Guid(id);
        IntPtr p;
        if (SHGetKnownFolderPath(ref guid, 0x4000 /* henüz oluşmamışsa da yolunu ver */, IntPtr.Zero, out p) != 0) return "";
        try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
    }
    readonly string downloadDir = Folder("374DE290-123F-4565-9164-39C4925E467B");
    static readonly string[] Partial = { ".crdownload", ".part", ".opdownload", ".download" };
    internal static bool IsPartial(string path) { return Array.IndexOf(Partial, Path.GetExtension(path).ToLowerInvariant()) >= 0; }

    // İzleyici hata verip düşebilir, klasör sonradan oluşabilir: dakikada bir bakılır
    void WatchDownloads()
    {
        lock (watchers)
        {
            if (stop || watchers.Count > 0 || !Directory.Exists(downloadDir)) return;
            var w = new FileSystemWatcher(downloadDir) { NotifyFilter = NotifyFilters.FileName };
            // Tarayıcı bitince geçici adı kaldırır: "rapor.pdf.crdownload" → "rapor.pdf"
            w.Renamed += delegate(object s, RenamedEventArgs e) { if (IsPartial(e.OldFullPath) && !IsPartial(e.FullPath)) AddLater(e.FullPath, "dl"); };
            w.Error += delegate { lock (watchers) { watchers.Remove(w); w.Dispose(); } };   // dakikalık bakış yeniden kurar
            w.EnableRaisingEvents = true;
            watchers.Add(w);
        }
    }

    readonly Dictionary<string, KeyValuePair<long, DateTime>> growing = new Dictionary<string, KeyValuePair<long, DateTime>>();   // süren indirme → boyu, son büyüdüğü an
    void Downloads()
    {
        var items = new List<object>();
        var seen = new HashSet<string>();
        if (Directory.Exists(downloadDir))
            foreach (string ext in Partial)
                foreach (string path in Directory.GetFiles(downloadDir, "*" + ext))
                {
                    long size;
                    try { using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) size = f.Length; }   // açık dosyanın klasördeki boyu geç güncellenir
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    seen.Add(path);
                    KeyValuePair<long, DateTime> was;
                    if (!growing.TryGetValue(path, out was)) was = new KeyValuePair<long, DateTime>(size, DateTime.MinValue);   // ilk görülüş: yarım kalmış eski dosya olabilir
                    if (size > was.Key) was = new KeyValuePair<long, DateTime>(size, DateTime.UtcNow);
                    growing[path] = was;
                    if ((DateTime.UtcNow - was.Value).TotalSeconds > 15) continue;                                              // duraklatılmış ya da unutulmuş
                    string name = Path.GetFileNameWithoutExtension(path);
                    items.Add(Json.Obj("name", Path.GetExtension(name) == "" || ext == ".crdownload" && name.EndsWith(".tmp") ? "" : name, "mb", Math.Round(size / 1048576.0, size < 10485760 ? 1 : 0)));
                }
        foreach (string gone in new List<string>(growing.Keys)) if (!seen.Contains(gone)) growing.Remove(gone);
        Send("dl", Json.Obj("items", items));
    }

    // ---- Dosya rafı ----
    sealed class Item { public string Id, Path, Kind, Thumb; }
    readonly List<Item> shelf = new List<Item>();          // en yeni başta
    int nextId;

    public string PathOf(string id)
    {
        lock (shelf) { Item i = shelf.Find(delegate(Item x) { return x.Id == id; }); return i == null ? null : i.Path; }
    }

    static bool IsImage(string path) { return Array.IndexOf(new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif" }, Path.GetExtension(path).ToLowerInvariant()) >= 0; }

    // Küçük resim dosya yazımı bitince okunabilir; beklerken arayüz ve veri iş parçacığı durmaz
    void AddLater(string path, string kind)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            Try("raf", delegate
            {
                string thumb = "";
                for (int i = 0; IsImage(path) && i < 15; i++)
                {
                    try
                    {
                        if (new FileInfo(path).Length > 40 << 20) break;
                        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (Image image = Image.FromStream(f)) thumb = IslandFeeds.DataUri(image, 256, ImageFormat.Jpeg);
                        break;
                    }
                    catch (FileNotFoundException) { return; }
                    catch (Exception) { Thread.Sleep(200); }   // yarım dosya: IOException ya da ArgumentException
                }
                if (thumb == "" && File.Exists(path)) thumb = IslandFeeds.IconOf(path);
                if (!File.Exists(path) && !Directory.Exists(path)) return;
                Item item;
                lock (shelf)
                {
                    Item old = shelf.Find(delegate(Item x) { return string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase); });
                    if (old != null && old.Kind == kind && kind != "drop") return;   // aynı dosya için iki olay gelebilir
                    shelf.Remove(old);
                    item = new Item { Id = "f" + ++nextId, Path = path, Kind = kind, Thumb = thumb };
                    shelf.Insert(0, item);
                    if (shelf.Count > 24) shelf.RemoveAt(shelf.Count - 1);
                }
                SendShelf(item.Id);
            });
        });
    }

    void SendShelf(string fresh)                           // fresh: az önce eklenen, sayfa haber verir
    {
        var items = new List<object>();
        lock (shelf)
        {
            foreach (Item i in shelf) items.Add(Json.Obj("id", i.Id, "name", Path.GetFileName(i.Path.TrimEnd('\\')), "kind", i.Kind, "thumb", i.Thumb, "dir", Directory.Exists(i.Path)));
            Send("shelf", Json.Obj("items", items));       // kilit içinde: birlikte bırakılan dosyalarda eski liste sonra gitmesin
        }
        if (fresh != "") post(Json.Stringify(Json.Obj("t", "fresh", "id", fresh)));
    }

    void Prune()
    {
        List<Item> all;
        lock (shelf) all = new List<Item>(shelf);
        List<Item> gone = all.FindAll(delegate(Item i) { return !File.Exists(i.Path) && !Directory.Exists(i.Path); });
        if (gone.Count == 0) return;
        lock (shelf) foreach (Item i in gone) shelf.Remove(i);
        SendShelf("");
    }

    // ---- Takvim: kullanıcının yapıştırdığı gizli iCal adresi. DPAPI ile şifreli saklanır, günlüğe ve eşitlemeye girmez; metni sayfa ayrıştırır (ics.js) ----
    static readonly string CalendarFile = Path.Combine(Log.DataDir, "calendar.dat");
    readonly object calendarLock = new object();

    void SetCalendar(string url)
    {
        url = url.Trim();
        lock (sent) sent.Remove("ics");                  // aynı yanıt yine gitsin, sayfa bekliyor
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url.Substring(9);
        Uri u;
        if (url == "") { lock (calendarLock) { File.Delete(CalendarFile); Send("ics", Json.Obj("state", "none", "text", "")); } return; }
        if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != "https") { Send("ics", Json.Obj("state", "bad", "text", "")); return; }
        string text = Fetch(url);
        if (text == null) { Send("ics", Json.Obj("state", "bad", "text", "")); return; }   // çalışmayan adres eskisinin yerine geçmez
        byte[] secret = Native.Protect(Encoding.UTF8.GetBytes(url));
        lock (calendarLock)
        {
            if (secret != null) File.WriteAllBytes(CalendarFile, secret);
            Send("ics", Json.Obj("state", "ok", "text", text));
        }
    }

    volatile int calendarFails;
    // Bilgisayar uyandı ya da ağ geri geldi: beklemeden yenilenir
    public void Refresh() { calendarFails = 0; LoadCalendar(); }

    void LoadCalendar()
    {
        Try("takvim", delegate
        {
            string url;
            byte[] file;
            lock (calendarLock)
            {
                if (!File.Exists(CalendarFile)) { Send("ics", Json.Obj("state", "none", "text", "")); return; }
                byte[] plain = Native.Unprotect(file = File.ReadAllBytes(CalendarFile));
                if (plain == null) { Send("ics", Json.Obj("state", "none", "text", "")); return; }
                url = Encoding.UTF8.GetString(plain);
            }
            string text = Fetch(url);
            calendarFails = text == null ? calendarFails + 1 : 0;
            lock (calendarLock) if (text != null && File.Exists(CalendarFile) && Convert.ToBase64String(File.ReadAllBytes(CalendarFile)) == Convert.ToBase64String(file)) Send("ics", Json.Obj("state", "ok", "text", text));   // alınamazsa eldeki etkinlikler durur, bu sırada değişen adresin eskisi gösterilmez
        });
    }

    // Takvim metni; ağ hatasında ya da takvim değilse null. Yönlendirmelerde yalnız https:// ve yerel olmayan hedefler izlenir
    string Fetch(string url)
    {
        try
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;   // TLS 1.2
            Uri cur;
            if (!Uri.TryCreate(url, UriKind.Absolute, out cur) || cur.Scheme != "https" || cur.IsLoopback) return null;
            for (int hops = 0; hops < 5; hops++)
            {
                var req = (HttpWebRequest)WebRequest.Create(cur);
                req.Timeout = req.ReadWriteTimeout = 20000;
                req.UserAgent = "Islands";
                req.AllowAutoRedirect = false;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                using (var r = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)r.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        string loc = r.Headers["Location"];
                        Uri next;
                        if (string.IsNullOrEmpty(loc) || !Uri.TryCreate(cur, loc, out next) || next.Scheme != "https" || next.IsLoopback) return null;
                        cur = next;
                        continue;
                    }
                    using (Stream input = r.GetResponseStream())
                    using (var copy = new MemoryStream())
                    {
                        var part = new byte[65536];
                        for (int n; (n = input.Read(part, 0, part.Length)) > 0; ) { copy.Write(part, 0, n); if (copy.Length > 20 << 20) return null; }
                        string text = Encoding.UTF8.GetString(copy.ToArray());
                        return text.IndexOf("BEGIN:VCALENDAR", StringComparison.Ordinal) < 0 ? null : text;
                    }
                }
            }
            return null;
        }
        catch (Exception ex)                               // adres gizlidir, iletide geçebilir: yalnız türü yazılır
        {
            lock (failed) if (failed.Add("ics" + ex.GetType().Name)) Log.Write("Takvim alınamadı: " + ex.GetType().Name);
            return null;
        }
    }

    // Davet metnini başkası yazar: yalnız bilinen toplantı hizmetleri açılır (ics.js aynı listeyi kullanır)
    internal static bool MeetingLink(string s)
    {
        Uri u;
        if (!Uri.TryCreate(s, UriKind.Absolute, out u) || u.Scheme != "https") return false;
        foreach (string host in new[] { "zoom.us", "meet.google.com", "teams.microsoft.com", "teams.live.com", "webex.com" })
            if (u.Host == host || u.Host.EndsWith("." + host, StringComparison.Ordinal)) return true;
        return false;
    }

    internal static bool CalendarEventLink(string s)
    {
        Uri u;
        return !string.IsNullOrEmpty(s)
            && s.StartsWith("https://calendar.google.com/", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(s, UriKind.Absolute, out u)
            && u.Scheme == "https"
            && string.Equals(u.Host, "calendar.google.com", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool AllowedShortcut(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        string t = s.Trim();
        if (t.Length == 0) return false;
        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
        {
            Uri u;
            return Uri.TryCreate(t, UriKind.Absolute, out u);
        }
        return File.Exists(t) || Directory.Exists(t);
    }
}
