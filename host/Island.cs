// Ada: ekranın üst ortasında duran küçük siyah hap (prototype/island.html). Basılınca bölümlü menüye açılır.
// Pencere saydamdır ve hep menünün boyundadır; tıklamalar yalnız görünen şeklin çevresinde tutulur (Region), gerisi alttaki pencereye geçer.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

sealed class IslandWindow : Form
{
    const int W = 760, H = 500;                         // sayfanın boyu (mantıksal px): 640 px menü + yanlarda ve altta gölge payı
    readonly WebView2 web;
    readonly string pageDir;
    readonly Action<Dictionary<string, object>> onMessage;
    readonly Func<string> state;
    string lastState;
    float scale = 1;
    IntPtr before;                                      // menü açılmadan önce çalışılan pencere: menü kapanınca ona dönülür
    bool open, closing;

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
        SetShape(180, 34);
        Send("{\"t\":\"area\"}");                       // sayfa şeklin boyunu yeniden bildirir
    }

    // Tıklanabilen alan: şekil ve gölgesi (mantıksal px, üst ortadan)
    void SetShape(double w, double h)
    {
        double m = open ? 56 : 15;
        int pw = Math.Min(Width, (int)Math.Ceiling((w + 2 * m) * scale)), ph = Math.Min(Height, (int)Math.Ceiling((6 + h + m) * scale));
        Region old = Region;
        Region = new Region(new Rectangle((Width - pw) / 2, 0, pw, ph));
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
                try { OnPage(Json.Parse(a.TryGetWebMessageAsString()) as Dictionary<string, object>); }
                catch (Exception ex) { Log.Write("Ada iletisi işlenemedi: " + ex.Message); }
            };
            core.ProcessFailed += delegate(object s, CoreWebView2ProcessFailedEventArgs a)
            {
                Log.Write("Ada sayfası süreci: " + a.ProcessFailedKind);
                if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) BeginInvoke((Action)Shutdown);   // HostContext yeniden açar
                else if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited
                    || a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) { open = false; SetShape(180, 34); core.Reload(); }
            };
            core.Navigate("https://app.local/island.html?lang=" + I18n.Code + "&v=" + Uri.EscapeDataString(Application.ProductVersion));
        }
        catch (Exception ex) { Log.Write("Ada açılamadı: " + ex.Message); if (!IsDisposed) Shutdown(); }
    }

    void OnPage(Dictionary<string, object> m)
    {
        object t;
        if (m == null || !m.TryGetValue("t", out t)) return;
        if ("hello".Equals(t)) { lastState = null; Refresh(false); onMessage(m); return; }
        if (!"area".Equals(t)) { onMessage(m); Refresh(false); return; }
        bool was = open;
        open = Convert.ToInt32(m["open"]) == 1;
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
            if (Native.GetForegroundWindow() == Handle && Native.IsWindow(before)) Native.SetForegroundWindow(before);
            before = IntPtr.Zero;
        }
    }

    // open hemen düşer: sayfa kapanma animasyonu bitmeden yeniden açılırsa da pencere öne alınsın
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        CloseMenu();
    }
    void CloseMenu()
    {
        if (!open) return;
        SetOpen(false);
        open = false;
    }

    // Tam ekran uygulama yüzünden gizliyken açılmaz
    public void SetOpen(bool on) { if (!on || Visible) Send(on ? "{\"t\":\"open\",\"v\":1}" : "{\"t\":\"open\",\"v\":0}"); }

    // Yarım saniyede bir (HostContext.Watch): görünürlük, z sırası ve düğmelerin durumu
    public void Tick(bool hidden)
    {
        if (closing) return;
        if (Visible == hidden) { if (hidden && open) SetOpen(false); Visible = !hidden; }
        if (hidden) return;
        if (Native.GetForegroundWindow() != Handle) CloseMenu();   // Windows odağı vermediyse Esc ve dışarı tıklama kapatamaz
        Native.RaiseTopmost(Handle);
        Refresh(true);
    }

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
