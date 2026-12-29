// Adanın canlı verileri: çalan müzik, uygulama sesleri, Wi-Fi / Bluetooth / parlaklık, sistem ve pano.
// Tek arka plan iş parçacığı yalnız gerekeni okur: müzik hep (hapta görünür), ötekiler yalnız kendi bölümü açıkken; ada gizliyken hiçbiri.
// İletiler island.html'in başındaki yorumda listelidir. Pano geçmişi yalnız bellekte durur, dosyaya ve günlüğe yazılmaz.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// WinRT'ye yansımayla erişim: .winmd başvurusu gerekmez, özellik o Windows'ta yoksa derleme değil yalnız o bölüm düşer
static class Rt
{
    public static Type Type(string ns, string name)
    {
        return System.Type.GetType(ns + "." + name + ", " + ns + ", ContentType=WindowsRuntime", true);
    }
    static Type Ext(string name)
    {
        return System.Type.GetType(name + ", System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", true);
    }
    public static object Get(Type t, object o, string property) { return t.GetProperty(property).GetValue(o, null); }

    // Yöntemi çağırır, eşzamansız sonucu bekler (en çok 4 sn); sonucun bildirilen türü type'a yazılır
    public static object Wait(ref Type type, object o, string method, params object[] args) { return WaitFor(4000, ref type, o, method, args); }
    public static object WaitFor(int ms, ref Type type, object o, string method, params object[] args)
    {
        MethodInfo m = type.GetMethod(method, System.Type.GetTypeArray(args));
        object op = m.Invoke(o, args);
        type = m.ReturnType.GetGenericArguments()[0];
        foreach (MethodInfo a in Ext("System.WindowsRuntimeSystemExtensions").GetMethods())
        {
            ParameterInfo[] p = a.GetParameters();
            if (a.Name != "AsTask" || p.Length != 1 || p[0].ParameterType.Name != "IAsyncOperation`1") continue;
            var task = (Task)a.MakeGenericMethod(type).Invoke(null, new[] { op });
            if (!task.Wait(ms)) throw new TimeoutException(method);
            return task.GetType().GetProperty("Result").GetValue(task, null);
        }
        throw new MissingMethodException("AsTask");
    }
    public static Stream Read(object inputStream)
    {
        foreach (MethodInfo a in Ext("System.IO.WindowsRuntimeStreamExtensions").GetMethods())
            if (a.Name == "AsStreamForRead" && a.GetParameters().Length == 1) return (Stream)a.Invoke(null, new[] { inputStream });
        throw new MissingMethodException("AsStreamForRead");
    }
}

sealed class IslandFeeds : IDisposable
{
    readonly Action<string> post;
    readonly Dictionary<string, Action> jobs = new Dictionary<string, Action>();   // aynı işten yalnız sonuncusu: kaydırıcı kuyruk biriktirmesin
    readonly Dictionary<string, string> sent = new Dictionary<string, string>();   // ileti türü → son gönderilen
    readonly HashSet<string> failed = new HashSet<string>();                       // bir hata günlüğe bir kez yazılır
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    readonly AudioWatch audio = new AudioWatch();
    readonly List<string> clips = new List<string>();
    volatile string view = "";
    volatile bool hidden, stop, keepClips;      // keepClips: Pano bölümü gizliyken kopyalananlar hiç okunmaz

    public IslandFeeds(Action<string> post)
    {
        this.post = post;
        var t = new Thread(Loop) { IsBackground = true, Name = "Ada verileri" };
        t.Start();
    }

    public void SetHidden(bool on) { if (hidden == on) return; hidden = on; wake.Set(); }
    public void Dispose() { stop = true; wake.Set(); }

    void Do(string key, Action a) { lock (jobs) jobs[key] = a; wake.Set(); }
    // Komuttan sonra gerçek durum aynı kalsa da yeniden gönderilir: sayfa değişikliği olmuş sayar, Windows reddettiyse düzelsin
    void Command(string key, string feed, Action a)
    {
        Do(key, delegate { try { a(); } finally { if (feed == "media") sent.Remove(feed); else { sent.Remove("ctrl"); sent.Remove("vol"); if (view == "music") sent.Remove("media"); } } });
    }

    // Adanın iletisi buraya aitse true (arayüz iş parçacığında çağrılır)
    public bool OnPage(string t, Dictionary<string, object> m)
    {
        object v, id;
        m.TryGetValue("v", out v); m.TryGetValue("id", out id);
        string s = v as string, key = id as string;
        int n = v is int ? (int)v : -1;
        switch (t)
        {
            case "hello": view = ""; Do("hello", delegate { sent.Clear(); }); return true;
            case "view": view = s ?? ""; Do("view", delegate { sent.Remove(view); }); return true;
            case "media": Command("media", "media", delegate { MediaCommand(s); }); return true;
            case "mediaFocus": try { FocusMedia(); } catch (Exception ex) { Log.Write("Müzik penceresi öne alınamadı: " + ex.Message); } return true;
            case "seek": if (n >= 0) Command("seek", "media", delegate { Seek(n); }); return true;
            case "master": if (n >= 0 && n <= 100) Command("master", "", delegate { audio.SetMaster(n / 100f); }); return true;
            case "appVol": if (key != null && n >= 0 && n <= 100) Command("app " + key, "", delegate { audio.SetApp(key, n / 100f); }); return true;
            case "bright": if (n >= 0 && n <= 100) Command("bright", "", delegate { SetBrightness(n); }); return true;
            case "radio": if (key == "wifi" || key == "bt") Command("radio " + key, "", delegate { SetRadio(key, n == 1); }); return true;
            case "winSettings":
                string page = s == "focus" ? "ms-settings:quiethours" : s == "night" ? "ms-settings:nightlight" : null;
                if (page != null) try { Process.Start(page); } catch (Exception ex) { Log.Write("Windows ayarı açılamadı: " + ex.Message); }
                return true;
            case "clip":
                if (!string.IsNullOrEmpty(s)) try { Clipboard.SetText(s); } catch (ExternalException) { }   // pano o an başka programda
                return true;
            case "locate": ThreadPool.QueueUserWorkItem(delegate { Locate(); }); return true;   // izin sorusu ve konum uzun sürebilir: veri iş parçacığı beklemez
            case "clipClear": lock (clips) clips.Clear(); wake.Set(); return true;
            case "clipKeep": keepClips = n == 1; if (n != 1) lock (clips) clips.Clear(); return true;
        }
        return false;
    }

    void Loop()
    {
        while (!stop)
        {
            Action[] todo;
            lock (jobs) { todo = new Action[jobs.Count]; jobs.Values.CopyTo(todo, 0); jobs.Clear(); }
            foreach (Action a in todo) Try("komut", a);
            string v = view;
            if (!hidden)
            {
                Try("müzik", delegate { Send("media", Media()); });
                if (v == "ctrl") Control();
                else if (v == "vol") Try("sesler", delegate { Send(v, Json.Obj("master", audio.Master(), "apps", audio.Apps())); });
                else if (v == "sys") Try("sistem", delegate { Send(v, Sys()); });
                else if (v == "clip") lock (clips) Send(v, Json.Obj("items", clips.ToArray()));
            }
            wake.WaitOne(hidden ? Timeout.Infinite : v == "" ? 2000 : 1000);
        }
    }

    void Try(string what, Action a)
    {
        try { a(); }
        catch (Exception ex)
        {
            Exception e = ex;
            while (e.InnerException != null) e = e.InnerException;
            if (failed.Add(what + e.GetType().Name)) Log.Write("Ada verisi alınamadı (" + what + "): " + e.Message);
        }
    }

    void Send(string t, Dictionary<string, object> o)
    {
        o["t"] = t;
        string json = Json.Stringify(o), old;
        if (sent.TryGetValue(t, out old) && old == json) return;
        sent[t] = json;
        post(json);
    }

    // ---- Müzik: Windows'un medya oturumu (Spotify, tarayıcı, oynatıcılar) ----
    const string MediaNs = "Windows.Media.Control", MediaType = "GlobalSystemMediaTransportControlsSession";
    object manager;
    Type managerType;
    string coverFor, cover;
    int coverTries;
    string volFor;                              // vol ve volId'nin okunduğu uygulama
    object vol, volId;
    volatile string lastMediaApp = "", lastMediaTitle = "";

    object Session(out Type t)
    {
        if (manager == null)
        {
            Type mt = Rt.Type(MediaNs, MediaType + "Manager");
            manager = Rt.Wait(ref mt, null, "RequestAsync");
            managerType = mt;
        }
        MethodInfo cur = managerType.GetMethod("GetCurrentSession");
        t = cur.ReturnType;
        try
        {
            MethodInfo all = managerType.GetMethod("GetSessions");
            if (all != null)
            {
                var list = all.Invoke(manager, null) as IEnumerable;
                if (list != null)
                {
                    MethodInfo getInfo = t.GetMethod("GetPlaybackInfo");
                    PropertyInfo statusProp = getInfo.ReturnType.GetProperty("PlaybackStatus");
                    foreach (object s in list)
                    {
                        if (s == null) continue;
                        object info = getInfo.Invoke(s, null);
                        if (info != null && Convert.ToInt32(statusProp.GetValue(info, null)) == 4) return s;
                    }
                }
            }
        }
        catch (Exception) { }
        return cur.Invoke(manager, null);
    }

    Dictionary<string, object> Media()
    {
        Type t;
        object s = Session(out t);
        if (s == null) { lastMediaApp = ""; lastMediaTitle = ""; return Json.Obj("title", ""); }
        PropertyInfo status = t.GetMethod("GetPlaybackInfo").ReturnType.GetProperty("PlaybackStatus");
        bool playing = Convert.ToInt32(status.GetValue(t.GetMethod("GetPlaybackInfo").Invoke(s, null), null)) == 4;
        MethodInfo tl = t.GetMethod("GetTimelineProperties");
        object time = tl.Invoke(s, null);
        var pos = (TimeSpan)Rt.Get(tl.ReturnType, time, "Position");
        var end = (TimeSpan)Rt.Get(tl.ReturnType, time, "EndTime");
        var at = (DateTimeOffset)Rt.Get(tl.ReturnType, time, "LastUpdatedTime");
        Type pt = t;
        object p = Rt.Wait(ref pt, s, "TryGetMediaPropertiesAsync");
        string title = (string)Rt.Get(pt, p, "Title"), artist = (string)Rt.Get(pt, p, "Artist"), app = (string)Rt.Get(t, s, "SourceAppUserModelId");
        lastMediaApp = app ?? "";
        lastMediaTitle = title ?? "";
        string song = app + "\n" + title + "\n" + artist;
        if (song != coverFor) { coverFor = song; cover = null; coverTries = 0; }
        if (cover == null && coverTries++ < 5) Try("kapak", delegate { cover = Cover(pt.GetProperty("Thumbnail"), p); });   // kapak şarkıdan birkaç saniye geç gelebilir
        if (app != volFor) { volFor = app; vol = volId = null; }
        // Ses yalnız kaydırıcısı görünürken okunur; aygıt yoksa vol null kalır, müzik çalışmayı sürdürür
        if (view == "music") Try("müzik sesi", delegate
        {
            vol = volId = null;
            Dictionary<string, object> a = audio.MediaApp(app);
            if (a == null) vol = audio.Master(); else { vol = a["vol"]; volId = a["id"]; }
        });
        return Json.Obj("title", title, "artist", artist, "app", AppName(app), "playing", playing, "cover", cover ?? "",
            "pos", (int)pos.TotalSeconds, "dur", (int)end.TotalSeconds,
            "at", at.Year < 2000 ? 0 : (at.UtcDateTime - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds,
            "vol", vol, "volId", volId);
    }

    static string Cover(PropertyInfo thumbnail, object media)
    {
        object reference = thumbnail.GetValue(media, null);
        if (reference == null) return null;
        Type t = thumbnail.PropertyType;
        object stream = Rt.Wait(ref t, reference, "OpenReadAsync");
        using (Stream input = Rt.Read(stream))
        using (var copy = new MemoryStream())
        {
            input.CopyTo(copy);
            using (Image image = Image.FromStream(copy)) return DataUri(image, 344, ImageFormat.Jpeg);
        }
    }

    // En çok size piksellik karesi (ortadan kesilir)
    internal static string DataUri(Image image, int size, ImageFormat format)
    {
        int side = Math.Min(image.Width, image.Height);
        size = Math.Min(size, side);
        using (var b = new Bitmap(size, size))
        using (Graphics g = Graphics.FromImage(b))
        using (var o = new MemoryStream())
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(image, new Rectangle(0, 0, size, size), new Rectangle((image.Width - side) / 2, (image.Height - side) / 2, side, side), GraphicsUnit.Pixel);
            b.Save(o, format);
            return "data:image/" + (format == ImageFormat.Png ? "png" : "jpeg") + ";base64," + Convert.ToBase64String(o.ToArray());
        }
    }

    // "Spotify.exe" → Spotify, "SpotifyAB.SpotifyMusic_zpdn!Spotify" → Spotify, "Microsoft.ZuneMusic_8we!App" → ZuneMusic
    internal static string AppName(string id)
    {
        id = id ?? "";
        int bang = id.IndexOf('!');
        if (bang >= 0 && id.Substring(bang + 1) != "App") return id.Substring(bang + 1);
        if (bang >= 0) { id = id.Substring(0, bang); int u = id.LastIndexOf('_'); if (u > 0) id = id.Substring(0, u); return id.Substring(id.LastIndexOf('.') + 1); }
        return id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? id.Substring(0, id.Length - 4) : id;
    }

    void MediaCommand(string v)
    {
        string method = v == "play" ? "TryTogglePlayPauseAsync" : v == "next" ? "TrySkipNextAsync" : v == "prev" ? "TrySkipPreviousAsync" : null;
        if (method == null) return;
        bool ok = false;
        try
        {
            Type t;
            object s = Session(out t);
            if (s != null)
            {
                object res = Rt.Wait(ref t, s, method);
                ok = res is bool && (bool)res;
            }
        }
        catch (Exception) { ok = false; }
        if (!ok && (v == "next" || v == "prev"))
        {
            byte vk = v == "next" ? (byte)0xB0 : (byte)0xB1;
            Native.keybd_event(vk, 0, 0, UIntPtr.Zero);
            Native.keybd_event(vk, 0, 2 /* KEYEVENTF_KEYUP */, UIntPtr.Zero);
        }
        Thread.Sleep(150);                              // yeni durum hemen okunursa eskisi gelir
    }

    static string[] TargetProcs(string app)
    {
        string a = AppName(app).ToLowerInvariant(), raw = (app ?? "").ToLowerInvariant();
        if (a.Contains("spotify") || raw.Contains("spotify")) return new[] { "spotify" };
        if (a.Contains("chrome") || raw.Contains("chrome")) return new[] { "chrome" };
        if (a.Contains("msedge") || a.Contains("edge") || raw.Contains("msedge")) return new[] { "msedge" };
        if (a.Contains("brave") || raw.Contains("brave")) return new[] { "brave" };
        if (a.Contains("firefox") || raw.Contains("firefox")) return new[] { "firefox" };
        if (a.Contains("opera") || raw.Contains("opera")) return new[] { "opera" };
        if (a.Contains("vivaldi") || raw.Contains("vivaldi")) return new[] { "vivaldi" };
        if (a.Contains("youtube") || raw.Contains("youtube")) return new[] { "chrome", "msedge", "brave", "firefox", "opera", "vivaldi" };
        return a == "" ? new string[0] : new[] { a };
    }

    void FocusMedia()
    {
        string app = lastMediaApp, title = lastMediaTitle;
        if (string.IsNullOrEmpty(app) && string.IsNullOrEmpty(title)) return;
        string[] procs = TargetProcs(app);
        var pidNames = new Dictionary<uint, string>();
        IntPtr bestTitle = IntPtr.Zero, bestProc = IntPtr.Zero;
        bool bestTitleProc = false;
        Native.EnumWindows(delegate(IntPtr h, IntPtr lParam)
        {
            if (!Native.IsWindowVisible(h) || Native.IsCloaked(h)) return true;
            string wt = Native.TitleOf(h);
            if (wt == "") return true;
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            string pname;
            if (!pidNames.TryGetValue(pid, out pname))
            {
                pname = "";
                try { using (Process pr = Process.GetProcessById((int)pid)) pname = pr.ProcessName.ToLowerInvariant(); }
                catch (Exception) { }
                pidNames[pid] = pname;
            }
            bool procMatch = pname != "" && Array.IndexOf(procs, pname) >= 0;
            if (!string.IsNullOrEmpty(title) && wt.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0 && (procMatch || title.Length >= 5))
            {
                if (bestTitle == IntPtr.Zero || (procMatch && !bestTitleProc)) { bestTitle = h; bestTitleProc = procMatch; }
            }
            else if (bestProc == IntPtr.Zero && procMatch) bestProc = h;
            return true;
        }, IntPtr.Zero);
        IntPtr target = bestTitle != IntPtr.Zero ? bestTitle : bestProc;
        if (target != IntPtr.Zero)
        {
            if (Native.IsIconic(target)) Native.ShowWindow(target, Native.SW_RESTORE);
            Native.SetForegroundWindow(target);
        }
    }

    void Seek(int seconds)
    {
        Type t;
        object s = Session(out t);
        if (s != null) Rt.Wait(ref t, s, "TryChangePlaybackPositionAsync", TimeSpan.FromSeconds(seconds).Ticks);
    }

    // ---- Kontrol ----
    static IEnumerable Radios(out Type t)
    {
        t = Rt.Type("Windows.Devices.Radios", "Radio");
        Type list = t;
        return (IEnumerable)Rt.Wait(ref list, null, "GetRadiosAsync");
    }
    static string RadioKey(Type t, object r)
    {
        int kind = Convert.ToInt32(Rt.Get(t, r, "Kind"));
        return kind == 1 ? "wifi" : kind == 3 ? "bt" : "";
    }

    readonly Dictionary<string, object> control = Json.Obj("vol", null, "wifi", null, "bt", null, "bright", null, "battery", null, "charging", false);   // null: bu bilgisayarda yok ya da henüz okunmadı

    // Hazır olan hemen gönderilir: radyo ve parlaklığın ilk okunuşu birkaç saniye sürebilir
    void Control()
    {
        PowerStatus power = SystemInformation.PowerStatus;
        bool hasBatt = (power.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && power.BatteryLifePercent <= 1;
        control["battery"] = hasBatt ? (object)(int)Math.Round(power.BatteryLifePercent * 100) : null;
        control["charging"] = power.PowerLineStatus == PowerLineStatus.Online;
        Try("ses", delegate { control["vol"] = audio.Master(); });
        Send("ctrl", control);
        Try("radyo", delegate
        {
            Type t;
            foreach (object r in Radios(out t))
            {
                string key = RadioKey(t, r);
                if (key != "") control[key] = Convert.ToInt32(Rt.Get(t, r, "State")) == 1;
            }
        });
        Send("ctrl", control);
        Try("parlaklık", ReadBrightness);
        Send("ctrl", control);
    }

    static void SetRadio(string key, bool on)
    {
        Type t;
        IEnumerable all = Radios(out t);
        Type access = t;
        Rt.Wait(ref access, null, "RequestAccessAsync");
        foreach (object r in all)
        {
            if (RadioKey(t, r) != key) continue;
            Type rt = t;
            Rt.Wait(ref rt, r, "SetStateAsync", Enum.ToObject(Rt.Type("Windows.Devices.Radios", "RadioState"), on ? 1 : 2));
        }
    }

    // Dizüstünün kendi ekranı WMI ile; o yoksa (masaüstü, kapağı kapalı dizüstü) monitörler DDC/CI ile, hepsi birlikte.
    // DDC/CI yavaştır (monitöre kablodan sorulur, 40 ms ve üstü): seyrek okunur, yanıt vermeyen monitöre dakikada bir bakılır
    bool ddc, missed;                                      // missed: son DDC okuması boşa gitti
    DateTime ddcAt;                                        // bundan önce yeniden okunmaz

    void ReadBrightness()
    {
        try { foreach (dynamic b in Wmi("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE")) { control["bright"] = (int)b.CurrentBrightness; ddc = false; return; } }
        catch (Exception) { }                              // "Desteklenmiyor": kendi ekranı yok
        if (DateTime.UtcNow < ddcAt) return;
        int v = -1;
        Monitors(delegate(IntPtr h)
        {
            uint type, now, max;
            if (v < 0 && Vcp(h, out type, out now, out max)) v = (int)Math.Round(now * 100.0 / max);
        });
        bool keep = v < 0 && ddc && !missed;               // meşgul ya da uyanan monitör: kaydırıcı ikinci hatada kalkar
        missed = v < 0;
        ddc = v >= 0 || keep;
        if (!keep) control["bright"] = ddc ? (object)v : null;
        ddcAt = DateTime.UtcNow.AddSeconds(ddc ? 5 : 60);
    }

    // 0x10: parlaklık. Hat meşgulken ilk soru boşa gidebilir
    static bool Vcp(IntPtr h, out uint type, out uint now, out uint max)
    {
        type = now = max = 0;
        for (int i = 0; i < 3; i++) { if (GetVCPFeatureAndVCPFeatureReply(h, 0x10, out type, out now, out max) && max > 0) return true; Thread.Sleep(50); }
        return false;
    }

    static void Monitors(Action<IntPtr> each)
    {
        foreach (System.Windows.Forms.Screen s in System.Windows.Forms.Screen.AllScreens)
        {
            IntPtr m = MonitorFromPoint(new POINT { X = s.Bounds.X + s.Bounds.Width / 2, Y = s.Bounds.Y + s.Bounds.Height / 2 }, 0);
            uint n;
            if (m == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(m, out n) || n == 0) continue;
            var all = new PhysicalMonitor[n];
            if (!GetPhysicalMonitorsFromHMONITOR(m, n, all)) continue;
            try { foreach (PhysicalMonitor p in all) each(p.Handle); } finally { DestroyPhysicalMonitors(n, all); }
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)] struct PhysicalMonitor { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] all);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] all);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, out uint type, out uint now, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);

    static dynamic Wmi(string query) { dynamic w = Marshal.BindToMoniker(@"winmgmts:\\.\root\wmi"); return w.ExecQuery(query); }
    void SetBrightness(int v)
    {
        if (ddc)
        {
            Monitors(delegate(IntPtr h)
            {
                uint type, now, max;
                if (Vcp(h, out type, out now, out max)) SetVCPFeature(h, 0x10, (uint)Math.Round(v * max / 100.0));
            });
            control["bright"] = v;
            ddcAt = DateTime.UtcNow.AddSeconds(5);         // monitör yeni değeri hemen bildirmeyebilir, kaydırıcı geri sıçramasın
            return;
        }
        foreach (dynamic m in Wmi("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE")) m.WmiSetBrightness(0, v);
    }

    // ---- Konum (hava bölümü): yaklaşık 1 km'ye yuvarlanır, dosyaya ve günlüğe yazılmaz. Veri iş parçacığının dışında çalışır; sent, failed ve Try kullanılmaz ----
    void Locate()
    {
        var o = Json.Obj("t", "location", "fail", true);
        try
        {
            Type locator = Rt.Type("Windows.Devices.Geolocation", "Geolocator"), access = locator, t = locator;
            if (Convert.ToInt32(Rt.WaitFor(60000, ref access, null, "RequestAccessAsync")) == 1)     // Allowed; Windows izin sorusu gösterebilir
            {
                object p = Rt.WaitFor(20000, ref t, Activator.CreateInstance(locator), "GetGeopositionAsync", TimeSpan.FromHours(1), TimeSpan.FromSeconds(15));
                foreach (string name in new[] { "Coordinate", "Point", "Position" }) { p = Rt.Get(t, p, name); t = t.GetProperty(name).PropertyType; }
                // BasicGeoposition bir struct'tır: enlem ve boylam özellik değil alandır
                o = Json.Obj("t", "location", "lat", Math.Round((double)t.GetField("Latitude").GetValue(p), 2), "lon", Math.Round((double)t.GetField("Longitude").GetValue(p), 2));
            }
        }
        catch (Exception ex) { Log.Write("Konum alınamadı: " + ex.GetBaseException().Message); }
        post(Json.Stringify(o));
    }

    // ---- Sistem ----
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint Length, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    long lastIdle, lastTotal;

    Dictionary<string, object> Sys()
    {
        long idle, kernel, user;
        GetSystemTimes(out idle, out kernel, out user);
        long total = kernel + user, span = total - lastTotal;       // kernel, boşta süresini de içerir
        int cpu = lastTotal == 0 || span <= 0 ? -1 : (int)Math.Round(100.0 * (span - (idle - lastIdle)) / span);
        lastIdle = idle; lastTotal = total;
        var mem = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
        GlobalMemoryStatusEx(ref mem);
        PowerStatus power = SystemInformation.PowerStatus;
        bool battery = (power.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && power.BatteryLifePercent <= 1;
        const double GB = 1073741824;
        var disks = new List<object>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            DriveInfo disk = d;
            Try("disk", delegate
            {
                // Ağ sürücüsü bağlantı koptuğunda bekletir, CD'nin doluluğu anlamsızdır
                if (disk.DriveType != DriveType.Fixed && disk.DriveType != DriveType.Removable || !disk.IsReady || disk.TotalSize == 0) return;
                disks.Add(Json.Obj("name", disk.Name.TrimEnd('\\'), "used", (int)Math.Round(100.0 * (disk.TotalSize - disk.TotalFreeSpace) / disk.TotalSize),
                    "free", Math.Round(disk.TotalFreeSpace / GB), "total", Math.Round(disk.TotalSize / GB)));
            });
        }
        return Json.Obj("cpu", cpu, "cores", Environment.ProcessorCount,
            "ram", (int)mem.Load, "ramUsed", Math.Round((mem.Total - mem.Avail) / GB, 1), "ramTotal", Math.Round(mem.Total / GB),
            "disks", disks,
            "battery", battery ? (object)(int)Math.Round(power.BatteryLifePercent * 100) : null, "charging", power.PowerLineStatus == PowerLineStatus.Online,
            "upMin", (int)(Stopwatch.GetTimestamp() / Stopwatch.Frequency / 60));
    }

    // ---- Pano: son kopyalanan metinler. Parola yöneticilerinin "geçmişe alma" diye işaretledikleri hiç okunmaz ----
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);

    public void ClipChanged() { if (keepClips) Do("pano", ReadClip); }

    void ReadClip()
    {
        bool opened = false;
        for (int i = 0; i < 10 && !(opened = OpenClipboard(IntPtr.Zero)); i++) Thread.Sleep(30);   // kopyalayan program panoyu henüz bırakmamış olabilir
        if (!opened) return;
        string text;
        try
        {
            if (IsClipboardFormatAvailable(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"))
                || IsClipboardFormatAvailable(RegisterClipboardFormat("Clipboard Viewer Ignore"))) return;
            IntPtr h = GetClipboardData(RegisterClipboardFormat("CanIncludeInClipboardHistory")), p = h == IntPtr.Zero ? h : GlobalLock(h);
            if (p != IntPtr.Zero) { int allowed = Marshal.ReadInt32(p); GlobalUnlock(h); if (allowed == 0) return; }
            h = GetClipboardData(13 /* CF_UNICODETEXT */);
            p = h == IntPtr.Zero ? h : GlobalLock(h);
            if (p == IntPtr.Zero) return;
            text = Marshal.PtrToStringUni(p);
            GlobalUnlock(h);
        }
        finally { CloseClipboard(); }
        if (text.Trim() == "" || text.Length > 20000) return;
        lock (clips)
        {
            clips.Remove(text);
            clips.Insert(0, text);
            if (clips.Count > 12) clips.RemoveAt(12);
        }
    }

    // Uygulamanın simgesi (karıştırıcı); bulunamazsa boş
    readonly static Dictionary<string, string> icons = new Dictionary<string, string>();
    internal static string IconOf(string path)
    {
        string uri;
        lock (icons)
        {
            if (icons.TryGetValue(path, out uri)) return uri;
            try { using (Icon i = Icon.ExtractAssociatedIcon(path)) using (Bitmap b = i.ToBitmap()) uri = DataUri(b, 32, ImageFormat.Png); }
            catch { uri = ""; }
            return icons[path] = uri;
        }
    }
}
