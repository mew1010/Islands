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
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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
    sealed class ClipItem { public string Id, Kind, Text, Thumb, Path, Hash; public bool Pinned; }

    readonly Action<string> post;
    readonly Dictionary<string, Action> jobs = new Dictionary<string, Action>();   // aynı işten yalnız sonuncusu: kaydırıcı kuyruk biriktirmesin
    readonly Dictionary<string, string> sent = new Dictionary<string, string>();   // ileti türü → son gönderilen
    readonly HashSet<string> failed = new HashSet<string>();                       // bir hata günlüğe bir kez yazılır
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    readonly AudioWatch audio = new AudioWatch();
    readonly List<ClipItem> clips = new List<ClipItem>();
    static readonly string ClipDir = Path.Combine(Path.Combine(Path.GetTempPath(), "Islands"), "clip");
    int nextClipId;
    DateTime ignoreClipUntil = DateTime.MinValue;
    volatile Dictionary<object, string> views = new Dictionary<object, string>();   // ada → açık bölümü; yerinde değişmez, yenisi konur
    volatile bool hidden, stop, keepClips;      // keepClips: Pano bölümü gizliyken kopyalananlar hiç okunmaz

    public IslandFeeds(Action<string> post)
    {
        this.post = post;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (Directory.Exists(ClipDir))
                    foreach (string f in Directory.GetFiles(ClipDir, "ss_*.png")) TryDeleteFile(f);
            }
            catch (Exception) { }
        });
        var t = new Thread(Loop) { IsBackground = true, Name = "Ada verileri" };
        t.Start();
    }

    public void SetHidden(bool on) { if (hidden == on) return; hidden = on; wake.Set(); }
    public void Dispose() { stop = true; wake.Set(); ClearClips(true); }

    public string ClipPathOf(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (clips)
        {
            ClipItem c = clips.Find(delegate(ClipItem x) { return x.Id == id; });
            return c != null && c.Kind == "img" && !string.IsNullOrEmpty(c.Path) && File.Exists(c.Path) ? c.Path : null;
        }
    }

    void Do(string key, Action a) { lock (jobs) jobs[key] = a; wake.Set(); }
    // Komuttan sonra gerçek durum aynı kalsa da yeniden gönderilir: sayfa değişikliği olmuş sayar, Windows reddettiyse düzelsin
    void Command(string key, string feed, Action a)
    {
        Do(key, delegate { try { a(); } finally { if (feed == "media") sent.Remove(feed); else { sent.Remove("ctrl"); sent.Remove("vol"); if (Viewing("music")) sent.Remove("media"); } } });
    }

    bool Viewing(string v) { return views.ContainsValue(v); }
    // Bir ekrandaki ada kapanınca ötekinin canlı bilgisi kesilmesin; kaldırılan ada null ile düşer (arayüz iş parçacığında)
    public void SetView(object island, string v)
    {
        var next = new Dictionary<object, string>(views);
        if (string.IsNullOrEmpty(v)) next.Remove(island); else next[island] = v;
        views = next;
    }

    // Adanın iletisi buraya aitse true (arayüz iş parçacığında çağrılır)
    public bool OnPage(string t, Dictionary<string, object> m, object sender)
    {
        object v, id;
        m.TryGetValue("v", out v); m.TryGetValue("id", out id);
        string s = v as string, key = id as string;
        int n = v is int ? (int)v : -1;
        switch (t)
        {
            case "hello": SetView(sender ?? this, ""); Do("hello", delegate { sent.Clear(); }); return true;
            case "view": SetView(sender ?? this, s); Do("view", delegate { if (s != null) sent.Remove(s); }); return true;
            case "media": Command("media", "media", delegate { MediaCommand(s); }); return true;
            case "mediaFocus": try { FocusMedia(); } catch (Exception ex) { Log.Write("Müzik penceresi öne alınamadı: " + ex.Message); } return true;
            case "seek": if (n >= 0) Command("seek", "media", delegate { Seek(n); }); return true;
            case "master": if (n >= 0 && n <= 100) Command("master", "", delegate { audio.SetMaster(n / 100f); }); return true;
            case "masterStep":
            {
                int step = v is int ? (int)v : 0;
                if (step != 0 && step >= -20 && step <= 20)
                    Command("master", "", delegate
                    {
                        int cur = audio.Master();
                        if (cur < 0) return;
                        int next = Math.Max(0, Math.Min(100, cur + step));
                        audio.SetMaster(next / 100f);
                        post(Json.Stringify(Json.Obj("t", "hud", "k", "vol", "v", next)));
                    });
                return true;
            }
            case "audioOut": if (!string.IsNullOrEmpty(key)) Command("audioOut", "", delegate { AudioWatch.SetOutput(key); }); return true;
            case "appVol": if (key != null && n >= 0 && n <= 100) Command("app " + key, "", delegate { audio.SetApp(key, n / 100f); }); return true;
            case "bright": if (n >= 0 && n <= 100) Command("bright " + (key ?? ""), "", delegate { SetBrightness(n, key); }); return true;
            case "radio": if (key == "wifi" || key == "bt") Command("radio " + key, "", delegate { SetRadio(key, n == 1); }); return true;
            case "wifiScan": ThreadPool.QueueUserWorkItem(delegate { ScanWifi(); }); return true;
            case "wifiConnect":
                if (!string.IsNullOrEmpty(s)) { string ssid = s; ThreadPool.QueueUserWorkItem(delegate { ConnectWifi(ssid); }); }
                return true;
            case "btScan": ThreadPool.QueueUserWorkItem(delegate { ScanBt(); }); return true;
            case "winSettings":
                string page = s == "focus" ? "ms-settings:quiethours"
                    : s == "night" ? "ms-settings:nightlight"
                    : s == "ethernet" ? "ms-settings:network-ethernet"
                    : s == "wifi" ? "ms-settings:network-wifi"
                    : s == "bt" ? "ms-settings:bluetooth"
                    : null;
                if (page != null) try { Process.Start(page); } catch (Exception ex) { Log.Write("Windows ayarı açılamadı: " + ex.Message); }
                return true;
            case "clip":
            {
                ClipItem item = null;
                if (!string.IsNullOrEmpty(key)) lock (clips) item = clips.Find(delegate(ClipItem x) { return x.Id == key; });
                try
                {
                    if (item != null && item.Kind == "img" && !string.IsNullOrEmpty(item.Path) && File.Exists(item.Path))
                    {
                        ignoreClipUntil = DateTime.UtcNow.AddMilliseconds(1200);
                        using (Image im = Image.FromFile(item.Path)) Clipboard.SetImage(im);
                    }
                    else if (item != null && !string.IsNullOrEmpty(item.Text))
                    {
                        ignoreClipUntil = DateTime.UtcNow.AddMilliseconds(1200);
                        Clipboard.SetText(item.Text);
                    }
                    else if (!string.IsNullOrEmpty(s))
                    {
                        ignoreClipUntil = DateTime.UtcNow.AddMilliseconds(1200);
                        Clipboard.SetText(s);
                    }
                }
                catch (Exception) { }   // pano o an başka programda
                return true;
            }
            case "clipDel":
                if (!string.IsNullOrEmpty(key))
                {
                    string delPath = null;
                    lock (clips)
                    {
                        int idx = clips.FindIndex(delegate(ClipItem x) { return x.Id == key; });
                        if (idx >= 0) { delPath = clips[idx].Path; clips.RemoveAt(idx); }
                    }
                    TryDeleteFile(delPath);
                    wake.Set();
                }
                return true;
            case "locate": ThreadPool.QueueUserWorkItem(delegate { Locate(); }); return true;   // izin sorusu ve konum uzun sürebilir: veri iş parçacığı beklemez
            case "clipPin":
                lock (clips)
                {
                    ClipItem c = clips.Find(delegate(ClipItem x) { return x.Id == key; });
                    if (c != null) c.Pinned = !c.Pinned && clips.FindAll(delegate(ClipItem x) { return x.Pinned; }).Count < ClipMax;
                }
                Do("clipPin", delegate { sent.Remove("clip"); });
                return true;
            case "clipClear": ClearClips(false); wake.Set(); return true;
            case "clipKeep": keepClips = n == 1; if (n != 1) { ClearClips(true); wake.Set(); } return true;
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
            var shown = new HashSet<string>(views.Values);   // iki ekranda iki ayrı bölüm açık olabilir
            if (!hidden)
            {
                Try("örnek", Sample);
                Try("müzik", delegate { Send("media", Media()); });
                if (shown.Contains("ctrl")) Control();
                if (shown.Contains("vol")) Try("sesler", delegate
                {
                    string used;
                    List<object> outs = AudioWatch.Outputs(out used);
                    Send("vol", Json.Obj("master", audio.Master(), "apps", audio.Apps(), "outs", outs, "out", used));
                });
                if (shown.Contains("sys")) Try("sistem", delegate { Send("sys", Sys()); });
                if (shown.Contains("clip")) Send("clip", ClipPayload());
            }
            wake.WaitOne(hidden ? Timeout.Infinite : shown.Count == 0 ? 2000 : 1000);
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
        if (Viewing("music")) Try("müzik sesi", delegate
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
            using (Image image = Image.FromStream(copy)) return DataUri(image, 512, ImageFormat.Jpeg);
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

    // En uzun kenarı en çok maxSide piksel olan oran korumalı küçük resim
    internal static string DataUriRect(Image image, int maxSide, ImageFormat format)
    {
        int w = image.Width, h = image.Height;
        if (w <= 0 || h <= 0) return "";
        double k = Math.Min(1.0, (double)maxSide / Math.Max(w, h));
        int dw = Math.Max(1, (int)Math.Round(w * k)), dh = Math.Max(1, (int)Math.Round(h * k));
        using (var b = new Bitmap(dw, dh))
        using (Graphics g = Graphics.FromImage(b))
        using (var o = new MemoryStream())
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(image, new Rectangle(0, 0, dw, dh), new Rectangle(0, 0, w, h), GraphicsUnit.Pixel);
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

    string CurrentMediaTitle()
    {
        try
        {
            Type t;
            object s = Session(out t);
            if (s == null) return "";
            Type pt = t;
            object p = Rt.Wait(ref pt, s, "TryGetMediaPropertiesAsync");
            return (string)Rt.Get(pt, p, "Title") ?? "";
        }
        catch (Exception) { return ""; }
    }

    void MediaCommand(string v)
    {
        string method = v == "play" ? "TryTogglePlayPauseAsync" : v == "next" ? "TrySkipNextAsync" : v == "prev" ? "TrySkipPreviousAsync" : null;
        if (method == null) return;
        string prevTitle = lastMediaTitle, app = lastMediaApp;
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
        if (v == "next" || v == "prev")
        {
            Thread.Sleep(180);
            if (!ok)                                    // oynatıcı "geçtim" dediyse ikinci komut yollanmaz: şarkı iki kez atlardı
            {
                string curTitle;
                IntPtr hwnd = FindMediaWindow(app, prevTitle);
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr res;                         // takılmış program adayı da bekletmesin
                    Native.SendMessageTimeout(hwnd, 0x0319 /* WM_APPCOMMAND */, hwnd, new IntPtr((v == "next" ? 11 : 12) << 16), 0x2 /* SMTO_ABORTIFHUNG */, 500, out res);
                }
                byte vk = v == "next" ? (byte)0xB0 : (byte)0xB1;
                Native.keybd_event(vk, 0, 0, UIntPtr.Zero);
                Native.keybd_event(vk, 0, 2 /* KEYEVENTF_KEYUP */, UIntPtr.Zero);
                Thread.Sleep(220);
                curTitle = CurrentMediaTitle();
                if (string.Equals(curTitle, prevTitle, StringComparison.Ordinal)
                    && hwnd != IntPtr.Zero
                    && !Native.IsIconic(hwnd)
                    && (Native.GetAsyncKeyState(0x11 /* VK_CONTROL */) & 0x8000) == 0
                    && (Native.GetAsyncKeyState(0x12 /* VK_MENU */) & 0x8000) == 0
                    && Native.TitleOf(hwnd).IndexOf("YouTube", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    IntPtr prevFg = Native.GetForegroundWindow();
                    Native.SetForegroundWindow(hwnd);
                    Thread.Sleep(60);
                    if (Native.GetForegroundWindow() == hwnd)
                    {
                        byte key = v == "next" ? (byte)0x4E : (byte)0x50;
                        Native.keybd_event(0x10 /* VK_SHIFT */, 0, 0, UIntPtr.Zero);
                        Native.keybd_event(key, 0, 0, UIntPtr.Zero);
                        Native.keybd_event(key, 0, 2 /* KEYEVENTF_KEYUP */, UIntPtr.Zero);
                        Native.keybd_event(0x10 /* VK_SHIFT */, 0, 2 /* KEYEVENTF_KEYUP */, UIntPtr.Zero);
                        Thread.Sleep(80);
                    }
                    if (prevFg != IntPtr.Zero && prevFg != hwnd && Native.IsWindow(prevFg))
                        Native.SetForegroundWindow(prevFg);
                }
            }
            return;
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

    static IntPtr FindMediaWindow(string app, string title)
    {
        if (string.IsNullOrEmpty(app) && string.IsNullOrEmpty(title)) return IntPtr.Zero;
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
        return bestTitle != IntPtr.Zero ? bestTitle : bestProc;
    }

    void FocusMedia()
    {
        IntPtr target = FindMediaWindow(lastMediaApp, lastMediaTitle);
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

    readonly Dictionary<string, object> control = Json.Obj("vol", null, "eth", null, "wifi", null, "bt", null, "bright", null, "brights", new List<object>(), "battery", null, "charging", false);   // null: bu bilgisayarda yok ya da henüz okunmadı

    // Hazır olan hemen gönderilir: radyo ve parlaklığın ilk okunuşu birkaç saniye sürebilir
    void Control()
    {
        PowerStatus power = SystemInformation.PowerStatus;
        bool hasBatt = (power.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && power.BatteryLifePercent <= 1;
        control["battery"] = hasBatt ? (object)(int)Math.Round(power.BatteryLifePercent * 100) : null;
        control["charging"] = power.PowerLineStatus == PowerLineStatus.Online;
        Try("ses", delegate { control["vol"] = audio.Master(); });
        Try("kablolu ağ", delegate { control["eth"] = EthernetSpeed(); });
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

    // Kablo takılıysa hızı (Mbit/s), değilse null. Ağ geçidi aranır: VPN ve sanal makinelerin iç ağları sayılmaz
    static object EthernetSpeed()
    {
        foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            if (n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType == NetworkInterfaceType.Ethernet && n.Speed > 0
                && n.Description.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) < 0 && n.GetIPProperties().GatewayAddresses.Count > 0) return n.Speed / 1000000;
        return null;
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

    // Dizüstünün kendi ekranı WMI ile, harici monitörler DDC/CI ile ayrı ayrı okunur ve ayarlanır.
    // DDC/CI yavaştır (monitöre kablodan sorulur, 40 ms ve üstü): seyrek okunur, yanıt vermeyen monitöre dakikada bir bakılır
    sealed class BrightEntry { public string Id, Name, Res; public int Val; }
    bool ddc, missed, hasWmi;                              // missed: son DDC okuması boşa gitti
    int wmiVal = -1;
    string wmiName, wmiRes;
    readonly Dictionary<string, string> monNames = new Dictionary<string, string>();   // aygıt kimliği → ekranın adı
    readonly Dictionary<string, uint> ddcMaxMap = new Dictionary<string, uint>();
    List<BrightEntry> ddcEntries = new List<BrightEntry>();
    DateTime ddcAt, brightHoldUntil;                       // bundan önce yeniden okunmaz

    void SyncBrightControl()
    {
        var list = new List<object>();
        if (hasWmi && wmiVal >= 0)
            list.Add(Json.Obj("id", "wmi", "idx", list.Count + 1, "name", wmiName, "res", wmiRes, "val", wmiVal));
        for (int i = 0; i < ddcEntries.Count; i++)
            list.Add(Json.Obj("id", ddcEntries[i].Id, "idx", list.Count + 1, "name", ddcEntries[i].Name, "res", ddcEntries[i].Res, "val", ddcEntries[i].Val));
        control["brights"] = list;
        control["bright"] = list.Count > 0 ? ((Dictionary<string, object>)list[0])["val"] : null;
    }

    void ReadBrightness()
    {
        if (DateTime.UtcNow >= brightHoldUntil)
        {
            bool foundWmi = false;
            try
            {
                foreach (dynamic b in Wmi("SELECT CurrentBrightness, InstanceName FROM WmiMonitorBrightness WHERE Active=TRUE"))
                {
                    wmiVal = (int)b.CurrentBrightness;
                    foundWmi = true;
                    foreach (Screen s in Screen.AllScreens) if (DeviceId(s) == Instance((string)b.InstanceName)) { wmiName = MonName(s); wmiRes = Res(s); }
                    break;
                }
            }
            catch (Exception) { }                          // "Desteklenmiyor": kendi ekranı yok
            hasWmi = foundWmi;
            if (!foundWmi) wmiVal = -1;
        }
        if (DateTime.UtcNow >= ddcAt)
        {
            var found = new List<BrightEntry>();
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                Screen s = screens[i];
                int val = -1;
                MonitorHandles(s, delegate(IntPtr h)
                {
                    uint type, now, max;
                    if (val < 0 && Vcp(h, out type, out now, out max))
                    {
                        ddcMaxMap[s.DeviceName] = max;
                        val = (int)Math.Round(now * 100.0 / max);
                    }
                });
                if (val >= 0) found.Add(new BrightEntry { Id = s.DeviceName, Name = MonName(s), Res = Res(s), Val = val });
            }
            bool keep = found.Count == 0 && ddc && !missed; // meşgul ya da uyanan monitör: kaydırıcı ikinci hatada kalkar
            missed = found.Count == 0;
            ddc = found.Count > 0 || keep;
            if (!keep) ddcEntries = found;
            ddcAt = DateTime.UtcNow.AddSeconds(ddc ? 5 : 60);
        }
        SyncBrightControl();
    }

    static string Res(Screen s) { return s.Bounds.Width + "×" + s.Bounds.Height; }
    static string Instance(string wmi) { return wmi.Substring(0, Math.Max(0, wmi.LastIndexOf('_'))).ToUpperInvariant(); }

    // \\?\DISPLAY#HPN36B8#5&1&0&UID1#{...} → WMI'deki biçim: DISPLAY\HPN36B8\5&1&0&UID1
    static string DeviceId(Screen s)
    {
        var d = new DisplayDevice { Size = Marshal.SizeOf(typeof(DisplayDevice)) };
        if (!EnumDisplayDevices(s.DeviceName, 0, ref d, 1)) return "";
        string[] p = d.Id.Split('#');
        return p.Length < 3 ? "" : ("DISPLAY\\" + p[1] + "\\" + p[2]).ToUpperInvariant();
    }

    // Ekranın kendi bildirdiği ad ("HP X24c"); bildirmiyorsa boş
    string MonName(Screen s)
    {
        string id = DeviceId(s), name;
        if (monNames.TryGetValue(id, out name)) return name;
        try
        {
            foreach (dynamic m in Wmi("SELECT InstanceName, UserFriendlyName FROM WmiMonitorID WHERE Active=TRUE"))
            {
                var b = new StringBuilder();
                var chars = m.UserFriendlyName as Array;
                if (chars != null) foreach (object c in chars) if (Convert.ToInt32(c) > 0) b.Append((char)Convert.ToInt32(c));
                monNames[Instance((string)m.InstanceName)] = b.ToString().Trim();
            }
        }
        catch (Exception) { return ""; }                   // sonraki okumada yine denenir
        if (!monNames.TryGetValue(id, out name)) monNames[id] = name = "";
        return name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id, Key;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice d, uint flags);

    // 0x10: parlaklık. Hat meşgulken ilk soru boşa gidebilir
    static bool Vcp(IntPtr h, out uint type, out uint now, out uint max)
    {
        type = now = max = 0;
        for (int i = 0; i < 3; i++) { if (GetVCPFeatureAndVCPFeatureReply(h, 0x10, out type, out now, out max) && max > 0) return true; Thread.Sleep(50); }
        return false;
    }

    static void MonitorHandles(Screen s, Action<IntPtr> each)
    {
        IntPtr m = MonitorFromPoint(new POINT { X = s.Bounds.X + s.Bounds.Width / 2, Y = s.Bounds.Y + s.Bounds.Height / 2 }, 0);
        uint n;
        if (m == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(m, out n) || n == 0) return;
        var all = new PhysicalMonitor[n];
        if (!GetPhysicalMonitorsFromHMONITOR(m, n, all)) return;
        try { foreach (PhysicalMonitor p in all) each(p.Handle); } finally { DestroyPhysicalMonitors(n, all); }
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
    void SetBrightness(int v, string id)
    {
        if (id == "wmi" || (string.IsNullOrEmpty(id) && !ddc))
        {
            foreach (dynamic m in Wmi("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE")) m.WmiSetBrightness(0, v);
            wmiVal = v;
            hasWmi = true;
            brightHoldUntil = DateTime.UtcNow.AddSeconds(3);
            SyncBrightControl();
            return;
        }
        Screen[] screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            Screen s = screens[i];
            if (!string.IsNullOrEmpty(id) && s.DeviceName != id) continue;
            uint max;
            if (!ddcMaxMap.TryGetValue(s.DeviceName, out max) || max == 0) max = 100;
            uint target = (uint)Math.Round(v * max / 100.0);
            MonitorHandles(s, delegate(IntPtr h)
            {
                if (!SetVCPFeature(h, 0x10, target))
                {
                    Thread.Sleep(35);
                    SetVCPFeature(h, 0x10, target);
                }
            });
        }
        for (int i = 0; i < ddcEntries.Count; i++)
            if (string.IsNullOrEmpty(id) || ddcEntries[i].Id == id) ddcEntries[i].Val = v;
        ddcAt = DateTime.UtcNow.AddSeconds(4);             // monitör yeni değeri hemen bildirmeyebilir, kaydırıcı geri sıçramasın
        SyncBrightControl();
    }

    // ---- Wi-Fi ağları ve Bluetooth aygıtları ----
    static string RunNetsh(string args, int timeoutMs)
    {
        try
        {
            Encoding enc;
            try { enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch (Exception) { enc = Encoding.UTF8; }
            var psi = new ProcessStartInfo("netsh.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = enc
            };
            using (Process p = Process.Start(psi))
            {
                var read = p.StandardOutput.ReadToEndAsync();
                if (!read.Wait(timeoutMs))
                {
                    try { p.Kill(); } catch (Exception) { }
                    return "";
                }
                p.WaitForExit(1000);
                return read.Result;
            }
        }
        catch (Exception) { return ""; }
    }

    sealed class WifiNet { public string Ssid; public int Signal; public bool Connected, Secure = true; }

    static string ConnectedSsid()
    {
        foreach (string raw in RunNetsh("wlan show interfaces", 4000).Split('\n'))
        {
            Match m = Regex.Match(raw, @"^\s*SSID\s*:\s*(.+)$");
            if (m.Success) return m.Groups[1].Value.Trim();
        }
        return "";
    }

    void ScanWifi()
    {
        var list = new List<object>();
        try
        {
            string connectedSsid = ConnectedSsid();

            var nets = new Dictionary<string, WifiNet>(StringComparer.OrdinalIgnoreCase);
            string rawNets = RunNetsh("wlan show networks mode=bssid", 6000);
            WifiNet cur = null;
            foreach (string line in rawNets.Split('\n'))
            {
                string tr = line.Trim();
                Match sm = Regex.Match(tr, @"^SSID\s+\d+\s*:\s*(.*)$");
                if (sm.Success)
                {
                    string ssid = sm.Groups[1].Value.Trim();
                    if (ssid == "") { cur = null; continue; }
                    if (!nets.TryGetValue(ssid, out cur))
                    {
                        cur = new WifiNet { Ssid = ssid, Connected = string.Equals(ssid, connectedSsid, StringComparison.OrdinalIgnoreCase) };
                        nets[ssid] = cur;
                    }
                    continue;
                }
                if (cur == null) continue;
                int colon = tr.IndexOf(':');
                if (colon <= 0) continue;
                string key = tr.Substring(0, colon).Trim();
                string val = tr.Substring(colon + 1).Trim();
                if (val.EndsWith("%"))
                {
                    int pct;
                    if (int.TryParse(val.Substring(0, val.Length - 1).Trim(), out pct) && pct >= 0 && pct <= 100 && pct > cur.Signal)
                        cur.Signal = pct;
                }
                else if (key.IndexOf("Auth", StringComparison.OrdinalIgnoreCase) >= 0 || key.IndexOf("Kimlik", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (string.Equals(val, "Open", StringComparison.OrdinalIgnoreCase) || string.Equals(val, "Açık", StringComparison.OrdinalIgnoreCase))
                        cur.Secure = false;
                }
            }
            if (connectedSsid != "" && !nets.ContainsKey(connectedSsid))
                nets[connectedSsid] = new WifiNet { Ssid = connectedSsid, Signal = 100, Connected = true, Secure = true };
            var sorted = new List<WifiNet>(nets.Values);
            sorted.Sort(delegate(WifiNet a, WifiNet b)
            {
                if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
                int c = b.Signal.CompareTo(a.Signal);
                return c != 0 ? c : string.Compare(a.Ssid, b.Ssid, StringComparison.OrdinalIgnoreCase);
            });
            foreach (WifiNet w in sorted)
                list.Add(Json.Obj("ssid", w.Ssid, "signal", w.Signal, "connected", w.Connected, "secure", w.Secure));
        }
        catch (Exception) { }
        post(Json.Stringify(Json.Obj("t", "wifiList", "items", list)));
    }

    void ConnectWifi(string ssid)
    {
        string clean = ssid.Replace("\"", "").Replace("\r", "").Replace("\n", "").Trim().TrimEnd('\\');
        if (clean == "") return;
        RunNetsh("wlan connect name=\"" + clean + "\"", 5000);
        int seen = 0;                                   // parolası yanlış ağ da bir an görünür: arka arkaya iki kez aranır
        for (int i = 0; i < 6 && seen < 2; i++)
        {
            Thread.Sleep(1200);
            seen = string.Equals(ConnectedSsid(), clean, StringComparison.OrdinalIgnoreCase) ? seen + 1 : 0;
        }
        if (seen < 2) post(Json.Stringify(Json.Obj("t", "wifiFail", "v", ssid)));
        ScanWifi();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public int dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEMTIME { public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct BLUETOOTH_DEVICE_INFO
    {
        public int dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;
    }

    [DllImport("bthprops.cpl", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS searchParams, ref BLUETOOTH_DEVICE_INFO deviceInfo);
    [DllImport("bthprops.cpl", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO deviceInfo);
    [DllImport("bthprops.cpl", SetLastError = true)]
    static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    sealed class BtDev { public string Name; public bool Connected, Remembered; }

    void ScanBt()
    {
        var list = new List<object>();
        try
        {
            var found = new List<BtDev>();
            var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_SEARCH_PARAMS)),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnUnknown = false,
                fReturnConnected = true,
                fIssueInquiry = false,
                cTimeoutMultiplier = 0,
                hRadio = IntPtr.Zero
            };
            var di = new BLUETOOTH_DEVICE_INFO { dwSize = Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO)) };
            IntPtr h = BluetoothFindFirstDevice(ref sp, ref di);
            if (h != IntPtr.Zero)
            {
                try
                {
                    do
                    {
                        string name = (di.szName ?? "").Trim();
                        if (name != "") found.Add(new BtDev { Name = name, Connected = di.fConnected, Remembered = di.fRemembered });
                        di.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO));
                    }
                    while (BluetoothFindNextDevice(h, ref di));
                }
                finally { BluetoothFindDeviceClose(h); }
            }
            found.Sort(delegate(BtDev a, BtDev b)
            {
                if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            foreach (BtDev d in found)
                list.Add(Json.Obj("name", d.Name, "connected", d.Connected, "remembered", d.Remembered));
        }
        catch (Exception) { }
        post(Json.Stringify(Json.Obj("t", "btList", "items", list)));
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
    int cpuNow = -1;
    DateTime sampledAt;
    readonly List<object> sysHist = new List<object>();      // son 1 dk: [işlemci, bellek], 2 sn arayla

    // Sistem bölümü kapalıyken de çalışır ki grafik açılınca dolu gelsin; iki ucuz çağrıdır, disklere dokunmaz
    void Sample()
    {
        double gap = (DateTime.UtcNow - sampledAt).TotalSeconds;
        if (gap >= 0 && gap < 1.8) return;
        if (gap < 0 || gap > 10) { sysHist.Clear(); lastTotal = 0; }      // ada gizliydi ya da bilgisayar uyudu
        sampledAt = DateTime.UtcNow;
        long idle, kernel, user;
        GetSystemTimes(out idle, out kernel, out user);
        long total = kernel + user, span = total - lastTotal;       // kernel, boşta süresini de içerir
        cpuNow = lastTotal == 0 || span <= 0 ? -1 : (int)Math.Round(100.0 * (span - (idle - lastIdle)) / span);
        lastIdle = idle; lastTotal = total;
        if (cpuNow < 0) return;
        var mem = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
        GlobalMemoryStatusEx(ref mem);
        sysHist.Add(new List<object> { cpuNow, (int)mem.Load });
        if (sysHist.Count > 30) sysHist.RemoveAt(0);
    }

    Dictionary<string, object> Sys()
    {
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
        return Json.Obj("cpu", cpuNow, "cores", Environment.ProcessorCount,
            "ram", (int)mem.Load, "ramUsed", Math.Round((mem.Total - mem.Avail) / GB, 1), "ramTotal", Math.Round(mem.Total / GB),
            "disks", disks, "hist", sysHist,
            "battery", battery ? (object)(int)Math.Round(power.BatteryLifePercent * 100) : null, "charging", power.PowerLineStatus == PowerLineStatus.Online,
            "battMin", power.BatteryLifeRemaining > 0 ? power.BatteryLifeRemaining / 60 : -1,
            "upMin", (int)(Stopwatch.GetTimestamp() / Stopwatch.Frequency / 60));
    }

    // ---- Pano: son kopyalanan metinler ve ekran görüntüleri. Parola yöneticilerinin "geçmişe alma" diye işaretledikleri hiç okunmaz ----
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);

    public void ClipChanged() { if (keepClips && DateTime.UtcNow >= ignoreClipUntil) Do("pano", ReadClip); }

    static void TryDeleteFile(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }

    const int ClipMax = 12;                                // sabitlenmemişlerin en çoğu; sabitlenenler ayrıca durur

    // Yeni öğe eklendikten sonra (clips kilitliyken): en eski sabitlenmemiş düşer, resminin yolu döner
    string Evict()
    {
        if (clips.FindAll(delegate(ClipItem x) { return !x.Pinned; }).Count <= ClipMax) return null;
        int i = clips.FindLastIndex(delegate(ClipItem x) { return !x.Pinned; });
        string path = clips[i].Path;
        clips.RemoveAt(i);
        return path;
    }

    void ClearClips(bool pinned)
    {
        var paths = new List<string>();
        lock (clips)
        {
            foreach (ClipItem c in clips) if ((pinned || !c.Pinned) && !string.IsNullOrEmpty(c.Path)) paths.Add(c.Path);
            clips.RemoveAll(delegate(ClipItem x) { return pinned || !x.Pinned; });
        }
        foreach (string p in paths) TryDeleteFile(p);
    }

    Dictionary<string, object> ClipPayload()
    {
        var list = new List<object>();
        lock (clips)
            foreach (bool pinned in new[] { true, false })   // sabitlenenler üstte
                foreach (ClipItem c in clips)
                    if (c.Pinned == pinned) list.Add(Json.Obj("id", c.Id, "kind", c.Kind, "text", c.Text ?? "", "thumb", c.Thumb ?? "", "pin", c.Pinned));
        return Json.Obj("items", list);
    }

    void ReadClip()
    {
        if (DateTime.UtcNow < ignoreClipUntil) return;
        bool opened = false;
        for (int i = 0; i < 10 && !(opened = OpenClipboard(IntPtr.Zero)); i++) Thread.Sleep(30);   // kopyalayan program panoyu henüz bırakmamış olabilir
        if (!opened) return;
        string text = null;
        bool hasImg = false;
        try
        {
            if (IsClipboardFormatAvailable(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"))
                || IsClipboardFormatAvailable(RegisterClipboardFormat("Clipboard Viewer Ignore"))) return;
            IntPtr h = GetClipboardData(RegisterClipboardFormat("CanIncludeInClipboardHistory")), p = h == IntPtr.Zero ? h : GlobalLock(h);
            if (p != IntPtr.Zero) { int allowed = Marshal.ReadInt32(p); GlobalUnlock(h); if (allowed == 0) return; }
            if (IsClipboardFormatAvailable(13 /* CF_UNICODETEXT */))
            {
                h = GetClipboardData(13 /* CF_UNICODETEXT */);
                p = h == IntPtr.Zero ? h : GlobalLock(h);
                if (p != IntPtr.Zero) { text = Marshal.PtrToStringUni(p); GlobalUnlock(h); }
            }
            if (IsClipboardFormatAvailable(2 /* CF_BITMAP */) || IsClipboardFormatAvailable(8 /* CF_DIB */))
            {
                hasImg = true;
            }
        }
        finally { CloseClipboard(); }

        if (text != null && text.Trim() != "" && (!hasImg || text.Length <= 20000))
        {
            if (hasImg)
            {
                // Tarayıcı "Resmi kopyala" vb. hem URL/metin hem bitmap koyabilir; görsel önceliklidir
            }
            else
            {
                if (text.Length > 20000) return;
                string evicted = null;
                lock (clips)
                {
                    bool pin = clips.Exists(delegate(ClipItem x) { return x.Pinned && x.Kind == "text" && x.Text == text; });
                    clips.RemoveAll(delegate(ClipItem x) { return x.Kind == "text" && x.Text == text; });
                    string id = "c" + Interlocked.Increment(ref nextClipId);
                    clips.Insert(0, new ClipItem { Id = id, Kind = "text", Text = text, Thumb = "", Path = "", Hash = "", Pinned = pin });
                    evicted = Evict();
                }
                TryDeleteFile(evicted);
                return;
            }
        }

        if (!hasImg) return;
        Bitmap img = null;
        var sta = new Thread(delegate()
        {
            try
            {
                if (Clipboard.ContainsImage())
                {
                    using (Image raw = Clipboard.GetImage())
                        if (raw != null) img = new Bitmap(raw);
                }
            }
            catch (Exception) { }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join(3000);
        if (img == null) return;
        using (img)
        {
            byte[] png;
            using (var ms = new MemoryStream()) { img.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
            string sig;
            using (SHA256 sha = SHA256.Create())
                sig = img.Width + "x" + img.Height + ":" + Convert.ToBase64String(sha.ComputeHash(png));
            lock (clips)
                if (clips.Count > 0 && clips[0].Kind == "img" && clips[0].Hash == sig || clips.Exists(delegate(ClipItem x) { return x.Pinned && x.Kind == "img" && x.Hash == sig; })) return;
            string id = "c" + Interlocked.Increment(ref nextClipId);
            string thumb = DataUriRect(img, 240, ImageFormat.Jpeg);
            Directory.CreateDirectory(ClipDir);
            string path = Path.Combine(ClipDir, "ss_" + id + ".png");
            File.WriteAllBytes(path, png);
            string evicted = null;
            lock (clips)
            {
                clips.Insert(0, new ClipItem { Id = id, Kind = "img", Text = img.Width + "×" + img.Height, Thumb = thumb, Path = path, Hash = sig });
                evicted = Evict();
            }
            TryDeleteFile(evicted);
        }
    }

    // Uygulamanın simgesi (karıştırıcı); bulunamazsa boş
    readonly static Dictionary<string, string> icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    internal static string IconOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        string ext = "";
        try { ext = Path.GetExtension(path) ?? ""; } catch { }
        bool perFile = string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".ico", StringComparison.OrdinalIgnoreCase)
            || ext == "";
        string key = perFile ? path : "ext:" + ext;
        string uri;
        lock (icons)
        {
            if (icons.TryGetValue(key, out uri)) return uri;
            try { using (Icon i = Icon.ExtractAssociatedIcon(path)) using (Bitmap b = i.ToBitmap()) uri = DataUri(b, 96, ImageFormat.Png); }
            catch { uri = ""; }
            if (icons.Count >= 256) icons.Clear();
            return icons[key] = uri;
        }
    }
}
