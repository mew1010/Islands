// Ada: ekranın üst ortasında duran küçük siyah hap (prototype/island.html). Basılınca bölümlü menüye açılır.
// Pencere saydamdır ve hep menünün boyundadır; tıklamalar yalnız görünen şeklin çevresinde tutulur (Region), gerisi alttaki pencereye geçer.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// Adanın arkasını bulanıklaştırır: Windows'un arka plan fırçası, sayfanın bildirdiği yuvarlak köşeli şekillere kırpılır.
// Windows 11 gerekir; olmayan yerde ada yalnız saydam kalır
sealed class Backdrop
{
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopInterop { void CreateDesktopWindowTarget(IntPtr h, [MarshalAs(UnmanagedType.Bool)] bool topmost, out IntPtr target); }
    [StructLayout(LayoutKind.Sequential)] struct QueueOptions { public int Size, Thread, Apartment; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(QueueOptions o, out IntPtr controller);
    static IntPtr queue;                                // iş parçacığında bir tane olur, program kapanana dek kalır

    static readonly string[] Sides = { "Left", "Top", "Right", "Bottom" }, Corners = { "TopLeftRadius", "TopRightRadius", "BottomLeftRadius", "BottomRightRadius" };
    readonly object compositor, target, brush, children;
    readonly List<object[]> shapes = new List<object[]>();   // { SpriteVisual, RectangleClip }

    static Type T(string name) { return Rt.Type("Windows.UI.Composition", name); }
    static void Set(string type, object o, string property, object value) { T(type).GetProperty(property).SetValue(o, value, null); }
    static object Vec(string type, string property, params object[] xyz) { return Activator.CreateInstance(T(type).GetProperty(property).PropertyType, xyz); }
    object Create(string what) { return T("Compositor").GetMethod("Create" + what, System.Type.EmptyTypes).Invoke(compositor, null); }

    public Backdrop(IntPtr h)
    {
        int on = 1;
        if (Native.DwmSetWindowAttribute(h, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, ref on, 4) != 0) throw new NotSupportedException("Windows 11 gerekir");
        if (queue == IntPtr.Zero) CreateDispatcherQueueController(new QueueOptions { Size = 12, Thread = 2 /* bu iş parçacığı */ }, out queue);
        compositor = Activator.CreateInstance(T("Compositor"));
        IntPtr p;
        ((IDesktopInterop)compositor).CreateDesktopWindowTarget(h, false, out p);   // sayfanın altında
        target = Marshal.GetObjectForIUnknown(p);
        Marshal.Release(p);
        object root = Create("ContainerVisual");
        Set("CompositionTarget", target, "Root", root);
        children = T("ContainerVisual").GetProperty("Children").GetValue(root, null);
        brush = Create("HostBackdropBrush");
    }

    // list: [[sol, üst, sağ, alt, yarıçap]], pencerenin fiziksel pikselleri
    public void Show(IList list, Size window)
    {
        while (shapes.Count < list.Count)
        {
            object visual = Create("SpriteVisual"), clip = Create("RectangleClip");
            Set("SpriteVisual", visual, "Brush", brush);
            Set("Visual", visual, "Clip", clip);
            T("VisualCollection").GetMethod("InsertAtTop").Invoke(children, new[] { visual });
            shapes.Add(new[] { visual, clip });
        }
        for (int i = 0; i < shapes.Count; i++)
        {
            object visual = shapes[i][0], clip = shapes[i][1];
            Set("Visual", visual, "IsVisible", i < list.Count);
            if (i >= list.Count) continue;
            var v = (IList)list[i];
            Set("Visual", visual, "Size", Vec("Visual", "Size", (float)window.Width, (float)window.Height));
            for (int k = 0; k < 4; k++) Set("RectangleClip", clip, Sides[k], Convert.ToSingle(v[k]));
            float r = Convert.ToSingle(v[4]);
            foreach (string corner in Corners) Set("RectangleClip", clip, corner, Vec("RectangleClip", corner, r, r));
        }
    }
}

sealed class IslandWindow : Form
{
    const int W = 1200, H = 860;                        // sayfanın boyu (mantıksal px): menü, gölge payı ve sol/sağ yan adalar
    readonly WebView2 web;
    readonly string pageDir;
    readonly Action<Dictionary<string, object>> onMessage;
    readonly Func<string> state;
    string lastState;
    float scale = 1;
    IntPtr before;                                      // menü açılmadan önce çalışılan pencere: menü kapanınca ona dönülür
    double pill = 180, sideL, sideR;                    // kapalı adanın ve sol/sağındaki yan adaların genişliği (mantıksal px)
    bool open, closing, tucked, covering, pinned;       // tucked: üst kenarda yalnız şerit görünüyor; covering: ada bir pencerenin başlık çubuğunu örtüyor; pinned: menü dışarı tıklamayla kapanmaz

    Backdrop backdrop;
    bool noBackdrop;

    public Screen Area;
    public Action ClipChanged;                          // panoya yeni bir şey kopyalandı

    public IslandWindow(string pageDir, Screen area, Func<string> state, Action<Dictionary<string, object>> onMessage)
    {
        this.pageDir = pageDir;
        this.state = state;
        this.onMessage = onMessage;
        Area = area;
        Text = "Islands";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;                        // cam zeminde siyah, saydam demektir
        web = new WebView2();
        web.Dock = DockStyle.Fill;
        web.DefaultBackgroundColor = Color.Transparent;
        web.CreationProperties = WebEnv.Props();
        Controls.Add(web);
        Place();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            return cp;
        }
    }
    protected override bool ShowWithoutActivation { get { return true; } }

    // Ekranın üst ortası, o ekranın ölçeğiyle
    public void Place()
    {
        Rectangle b = Area.Bounds;
        scale = Native.DpiAt(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2)) / 96f;
        int w = Math.Min((int)(W * scale), b.Width), h = Math.Min((int)(H * scale), b.Height);
        Bounds = new Rectangle(b.Left + (b.Width - w) / 2, b.Top, w, h);
        tucked = false;
        SetShape(180, 34);
        Send("{\"t\":\"area\"}");                       // sayfa şeklin boyunu yeniden bildirir
    }

    // Tıklanabilen alan: şekil ve gölgesi (mantıksal px, üst ortadan); saklanmışken yalnız şeridin kendisi
    void SetShape(double w, double h)
    {
        double m = tucked ? 0 : open ? 56 : 15, top = tucked ? 0 : 4;
        int pw = Math.Min(Width, (int)Math.Ceiling((w + 2 * m) * scale)), ph = Math.Min(Height, (int)Math.Ceiling((top + h + m) * scale));
        int l = !tucked && !open && sideL > 0 ? (int)Math.Ceiling((sideL + 16) * scale) : 0;
        int r = !tucked && !open && sideR > 0 ? (int)Math.Ceiling((sideR + 16) * scale) : 0;
        int x = Math.Max(0, (Width - pw) / 2 - l);
        int rw = Math.Min(Width - x, pw + l + r);
        Region old = Region;
        Region = new Region(new Rectangle(x, 0, rw, ph));
        if (old != null) old.Dispose();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.MakeTransparent(Handle);
        Native.AddClipboardFormatListener(Handle);      // pencere yok olunca kendiliğinden kalkar
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x031D /* WM_CLIPBOARDUPDATE */ && ClipChanged != null) ClipChanged();
        if (m.Msg == 0x02E0 /* WM_DPICHANGED */) BeginInvoke((Action)Place);
        base.WndProc(ref m);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            await web.EnsureCoreWebView2Async(null);
            if (IsDisposed) return;
            var core = web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("app.local", pageDir, CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = Program.DevMode || InstallProfile.Isolated;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.WebMessageReceived += delegate(object s, CoreWebView2WebMessageReceivedEventArgs a)
            {
                try
                {
                    var m = Json.Parse(a.TryGetWebMessageAsString()) as Dictionary<string, object>;
                    if (m != null && "drop".Equals(m["t"])) m["paths"] = Dropped(a);
                    OnPage(m);
                }
                catch (Exception ex) { Log.Write("Ada iletisi işlenemedi: " + ex.Message); }
            };
            core.ProcessFailed += delegate(object s, CoreWebView2ProcessFailedEventArgs a)
            {
                Log.Write("Ada sayfası süreci: " + a.ProcessFailedKind);
                if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) BeginInvoke((Action)Shutdown);   // HostContext yeniden açar
                else if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited
                    || a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) { open = tucked = pinned = false; SetShape(180, 34); core.Reload(); }
            };
            core.Navigate("https://app.local/island.html?lang=" + I18n.Code + "&v=" + Uri.EscapeDataString(Application.ProductVersion));
        }
        catch (Exception ex) { Log.Write("Ada açılamadı: " + ex.Message); if (!IsDisposed) Shutdown(); }
    }

    void OnPage(Dictionary<string, object> m)
    {
        object t;
        if (m == null || !m.TryGetValue("t", out t)) return;
        if ("hello".Equals(t)) { lastState = null; Blur(new object[0]); Refresh(false); SendTuck(); onMessage(m); return; }
        if ("blur".Equals(t)) { Blur(m["v"] as IList); return; }
        if ("pin".Equals(t)) { object pv; bool wasPin = pinned; pinned = m.TryGetValue("v", out pv) && pv is int && (int)pv == 1; if (wasPin && !pinned && open) { Activate(); web.Focus(); } return; }
        if ("mediaFocus".Equals(t) || "claudeOpen".Equals(t) || "agyOpen".Equals(t)) before = IntPtr.Zero;
        if (!"area".Equals(t)) { onMessage(m); Refresh(false); return; }
        bool was = open;
        open = Convert.ToInt32(m["open"]) == 1;
        tucked = Convert.ToInt32(m["tuck"]) == 1;
        pill = Convert.ToDouble(m["pill"]);
        object sv;
        sideR = m.TryGetValue("sideR", out sv) ? Convert.ToDouble(sv) : (m.TryGetValue("side", out sv) ? Convert.ToDouble(sv) : 0);
        sideL = m.TryGetValue("sideL", out sv) ? Convert.ToDouble(sv) : 0;
        SetShape(Convert.ToDouble(m["w"]), Convert.ToDouble(m["h"]));
        if (open && !was)                               // klavye ve dışarı tıklama için menü açıkken pencere öne alınır
        {
            IntPtr f = Native.GetForegroundWindow();
            if (f != Handle) before = f;
            Activate();
            web.Focus();
        }
        else if (was && !open)
        {
            pinned = false;
            if (Native.GetForegroundWindow() == Handle && Native.IsWindow(before)) Native.SetForegroundWindow(before);
            before = IntPtr.Zero;
        }
    }

    void Blur(IList shapes)
    {
        if (noBackdrop || shapes == null || (backdrop == null && shapes.Count == 0)) return;
        try
        {
            if (backdrop == null) backdrop = new Backdrop(Handle);
            backdrop.Show(shapes, ClientSize);
        }
        catch (Exception ex) { noBackdrop = true; Log.Write("Adanın arkası bulanıklaştırılamadı: " + (ex.InnerException ?? ex).Message); }
    }

    // Adaya bırakılan dosyalar. Yolu yalnız WebView2 verir, sayfa göremez
    static string[] Dropped(CoreWebView2WebMessageReceivedEventArgs a)
    {
        var paths = new List<string>();
        foreach (object o in a.AdditionalObjects) { var f = o as CoreWebView2File; if (f != null && !string.IsNullOrEmpty(f.Path)) paths.Add(f.Path); }
        return paths.ToArray();
    }

    // Raftan dışarı sürükleme. İleti işleyicisinin içinde başlatılırsa sayfa sürükleme bitene dek donar; taşıma önerilmez, dosya yerinde kalır.
    // Tuş bu arada bırakıldıysa hiç başlamaz: Windows bir sonraki fare olayına dek beklerdi
    public void DragOut(string path)
    {
        BeginInvoke((Action)delegate
        {
            try { if (path != null && (Native.GetAsyncKeyState(1) & 0x8000) != 0) DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Link); }
            catch (Exception ex) { Log.Write("Sürükleme başlatılamadı: " + ex.GetType().Name); }
            Send("{\"t\":\"dragEnd\"}");
        });
    }

    // open hemen düşer: sayfa kapanma animasyonu bitmeden yeniden açılırsa da pencere öne alınsın
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!pinned) CloseMenu();
    }
    void CloseMenu()
    {
        if (!open) return;
        pinned = false;
        SetOpen(false);
        open = false;
    }

    // Tam ekran uygulama yüzünden gizliyken açılmaz
    public void SetOpen(bool on) { if (!on) pinned = false; if (!on || Visible) Send(on ? "{\"t\":\"open\",\"v\":1}" : "{\"t\":\"open\",\"v\":0}"); }

    // Yarım saniyede bir (HostContext.Watch): görünürlük, z sırası ve düğmelerin durumu
    bool away;                                          // tam ekran bir program yüzünden gizli
    public void Tick(bool hidden, bool full)
    {
        if (closing) return;
        if (Visible == hidden) { if (hidden && open) SetOpen(false); Visible = !hidden; }
        if (hidden ? full && !away : away) { away = hidden; Send(away ? "{\"t\":\"away\",\"v\":1}" : "{\"t\":\"away\",\"v\":0}"); }
        if (hidden) return;
        if (!pinned && Native.GetForegroundWindow() != Handle) CloseMenu();   // Windows odağı vermediyse Esc ve dışarı tıklama kapatamaz
        Native.RaiseTopmost(Handle);
        Refresh(true);
        Rectangle b = Area.Bounds;                      // adanın çekilmemiş, kapalı hâlinin yeri
        int w = (int)(pill * scale), sl = (int)(sideL * scale), sr = (int)(sideR * scale);
        bool cover = Occlusion.OverTitle(new Rectangle(b.Left + (b.Width - w) / 2 - sl, b.Top + (int)(4 * scale), w + sl + sr, (int)(34 * scale)), (int)(48 * scale));
        if (cover != covering) { covering = cover; SendTuck(); }
    }

    // Saklanma kararı buradan, fareyle inip çekilme sayfadan
    void SendTuck() { Send(covering ? "{\"t\":\"tuck\",\"v\":1}" : "{\"t\":\"tuck\",\"v\":0}"); }

    void Refresh(bool onlyChanges)
    {
        string s = state();
        if (onlyChanges && s == lastState) return;
        lastState = s;
        Send(s);
    }

    // Herhangi bir iş parçacığından
    public void Post(string json)
    {
        try { if (IsHandleCreated) BeginInvoke((Action)delegate { Send(json); }); }
        catch (InvalidOperationException) { }           // pencere az önce kapandı
    }

    void Send(string json)
    {
        try { if (!IsDisposed && web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsString(json); }
        catch { }
    }

    public void Shutdown() { closing = true; Close(); }

    // Alt+F4 adayı yok etmesin, yalnız menüyü kapatsın
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !closing) { e.Cancel = true; SetOpen(false); }
        base.OnFormClosing(e);
    }
}
