using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

// Karar: son 4 örneğin 3'ü sesliyse sus (kısa bildirim sesi susturmaz), 5 sn kesintisiz sessizlikten sonra geri aç
class AudioGate
{
    int history;                                        // son 4 örnek, her biri bir bit
    DateTime lastHeard;
    bool ducked;

    public bool Step(bool heard, DateTime now)
    {
        history = ((history << 1) | (heard ? 1 : 0)) & 15;
        if (heard) lastHeard = now;
        int loud = (history & 1) + (history >> 1 & 1) + (history >> 2 & 1) + (history >> 3 & 1);
        if (loud >= 3) ducked = true;
        else if ((now - lastHeard).TotalSeconds >= 5) ducked = false;
        return ducked;
    }

    public void Reset() { history = 0; ducked = false; }
}

// Başka bir uygulama ses çalıyor mu? Windows Core Audio: varsayılan çıkış aygıtındaki oturumların anlık tepe düzeyi.
// Hangi uygulama olduğu saklanmaz ve günlüğe yazılmaz; HostContext tarafından arka plan iş parçacığında örneklenir.
// shortcut: yalnız varsayılan çıkış aygıtı; ses başka aygıta yönlendirildiyse algılanmaz, gerekirse bütün etkin aygıtlar gezilir
class AudioWatch
{
    readonly Dictionary<int, bool> mine = new Dictionary<int, bool>();   // süreç bizim mi (10 sn'lik önbellek)
    DateTime forgetAt = DateTime.MinValue;
    bool failed;

    public bool OtherPlaying()
    {
        var used = new List<object>();
        try
        {
            bool playing = false;
            foreach (object session in Sessions(used))
            {
                var control = (IAudioSessionControl2)session;
                int state;
                control.GetState(out state);
                if (state != 1 /* etkin */ || control.IsSystemSoundsSession() == 0 /* S_OK: sistem sesleri */) continue;
                float peak;
                ((IAudioMeterInformation)session).GetPeakValue(out peak);
                uint pid;
                playing = peak > 0.001f && control.GetProcessId(out pid) >= 0 && !Mine((int)pid);
                if (playing) break;
            }
            failed = false;
            return playing;
        }
        catch (Exception ex)                            // ses aygıtı yok ya da ses hizmeti yeniden başlıyor: "ses yok"
        {
            if (!failed) Log.Write("Sesler dinlenemedi: " + ex.Message);
            failed = true;
            return false;
        }
        finally { Release(used); }
    }

    static void Release(List<object> used) { for (int i = used.Count - 1; i >= 0; i--) Marshal.ReleaseComObject(used[i]); }

    // Varsayılan çıkış aygıtının istenen arayüzü; alınan COM nesneleri used'a eklenir, işi bitince Release edilir
    static T Endpoint<T>(List<object> used)
    {
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        used.Add(devices);
        IMMDevice device;
        devices.GetDefaultAudioEndpoint(0 /* çıkış */, 1 /* çoklu ortam */, out device);
        used.Add(device);
        Guid iid = typeof(T).GUID;
        object instance;
        device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out instance);
        used.Add(instance);
        return (T)instance;
    }

    // Etkin aygıtlar: flow 0 çıkış, 1 mikrofon
    static List<IMMDevice> Devices(List<object> used, int flow)
    {
        var list = new List<IMMDevice>();
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        used.Add(devices);
        IMMDeviceCollection all;
        devices.EnumAudioEndpoints(flow, 1 /* etkin */, out all);
        used.Add(all);
        uint count;
        all.GetCount(out count);
        for (uint i = 0; i < count; i++) { IMMDevice d; all.Item(i, out d); used.Add(d); list.Add(d); }
        return list;
    }

    // Ses çıkışları [{id, name}]; now: kullanılan
    public static List<object> Outputs(out string now)
    {
        var list = new List<object>();
        var used = new List<object>();
        now = "";
        try
        {
            foreach (IMMDevice d in Devices(used, 0))
            {
                string id;
                d.GetId(out id);
                list.Add(Json.Obj("id", id, "name", NameOf(d, used)));
            }
            if (list.Count == 0) return list;
            IMMDevice cur;
            ((IMMDeviceEnumerator)used[0]).GetDefaultAudioEndpoint(0, 1, out cur);
            used.Add(cur);
            cur.GetId(out now);
            return list;
        }
        finally { Release(used); }
    }

    static string NameOf(IMMDevice device, List<object> used)
    {
        IPropertyStore props;
        device.OpenPropertyStore(0 /* okuma */, out props);
        used.Add(props);
        var key = new PropertyKey { Id = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };   // PKEY_Device_FriendlyName
        PropVariant v;
        props.GetValue(ref key, out v);
        try { return v.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.Value) : ""; }
        finally { PropVariantClear(ref v); }
    }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

    // Windows'un ses ayarındaki "çıkış" seçimiyle aynı: üç rol birden değişir. Yalnız listedeki aygıt seçilir
    public static void SetOutput(string id)
    {
        string now;
        if (!Outputs(out now).Exists(delegate(object o) { return id.Equals(((Dictionary<string, object>)o)["id"]); })) return;
        var policy = (IPolicyConfig)new PolicyConfigCom();
        try { for (int role = 0; role < 3; role++) policy.SetDefaultEndpoint(id, role); }
        finally { Marshal.ReleaseComObject(policy); }
    }

    // Uygulama varsayılan dışında bir mikrofon kullanıyor olabilir: hepsi birden kapanır, "kapalı" da hepsi kapalıyken denir
    public static bool MicsMuted()
    {
        int open = 0, all = 0;
        bool sure = EachMic(delegate(IAudioEndpointVolume v) { bool mute; v.GetMute(out mute); all++; if (!mute) open++; });
        return sure && all > 0 && open == 0;
    }
    public static void MuteMics(bool on)
    {
        EachMic(delegate(IAudioEndpointVolume v) { Guid none = Guid.Empty; v.SetMute(on, ref none); });
    }
    // Bir aygıt hata verirse ötekiler atlanmaz; hepsi olduysa true
    static bool EachMic(Action<IAudioEndpointVolume> act)
    {
        var used = new List<object>();
        bool ok = true;
        try
        {
            foreach (IMMDevice d in Devices(used, 1))
                try
                {
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    object v;
                    d.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out v);
                    used.Add(v);
                    act((IAudioEndpointVolume)v);
                }
                catch (Exception ex) { ok = false; Log.Write("Bir mikrofona ulaşılamadı: " + ex.GetType().Name); }
            return ok;
        }
        finally { Release(used); }
    }

    static IEnumerable<object> Sessions(List<object> used)
    {
        IAudioSessionEnumerator sessions;
        Endpoint<IAudioSessionManager2>(used).GetSessionEnumerator(out sessions);
        used.Add(sessions);
        int count;
        sessions.GetCount(out count);
        for (int i = 0; i < count; i++)
        {
            object session;
            sessions.GetSession(i, out session);
            used.Add(session);
            yield return session;
        }
    }

    // ---- Adanın Ses bölümü. Düzeyler 0..100; sesi kapalı olan 0 görünür ----
    public int Master()
    {
        var used = new List<object>();
        try
        {
            var v = Endpoint<IAudioEndpointVolume>(used);
            float level; bool mute;
            v.GetMasterVolumeLevelScalar(out level);
            v.GetMute(out mute);
            return mute ? 0 : (int)Math.Round(level * 100);
        }
        finally { Release(used); }
    }

    public void SetMaster(float level)
    {
        var used = new List<object>();
        try
        {
            var v = Endpoint<IAudioEndpointVolume>(used);
            Guid none = Guid.Empty;
            v.SetMasterVolumeLevelScalar(level, ref none);
            v.SetMute(level == 0, ref none);
        }
        finally { Release(used); }
    }

    // Ses açmış uygulamalar; aynı programın süreçleri tek satırdır. Islands'ın kendi sesi "tema sesi" kaydırıcısındadır, burada çıkmaz
    public List<object> Apps()
    {
        var list = new List<object>();
        EachApp(delegate(Process p, ISimpleAudioVolume v)
        {
            foreach (Dictionary<string, object> o in list) if (p.ProcessName.Equals(o["id"])) return;
            string name = p.ProcessName, path = "";
            try { path = p.MainModule.FileName; string d = p.MainModule.FileVersionInfo.FileDescription; if (!string.IsNullOrEmpty(d) && d.Trim() != "") name = d.Trim(); }
            catch (Exception) { }                       // yönetici olarak çalışan ya da o an güncellenen program: süreç adı yeter
            float level; bool mute;
            v.GetMasterVolume(out level);
            v.GetMute(out mute);
            list.Add(Json.Obj("id", p.ProcessName, "name", name, "vol", mute ? 0 : (int)Math.Round(level * 100), "icon", path == "" ? "" : IslandFeeds.IconOf(path)));
        });
        return list;
    }

    public void SetApp(string id, float level)
    {
        EachApp(delegate(Process p, ISimpleAudioVolume v)
        {
            if (p.ProcessName != id) return;
            Guid none = Guid.Empty;
            v.SetMasterVolume(level, ref none);
            v.SetMute(level == 0, ref none);
        });
    }

    // Medya oturumunun ses açmış uygulaması {id, vol}; bulunamazsa null
    public Dictionary<string, object> MediaApp(string mediaId)
    {
        Dictionary<string, object> found = null;
        EachApp(delegate(Process p, ISimpleAudioVolume v)
        {
            if (found != null || !SameApp(mediaId, p.ProcessName)) return;
            float level; bool mute;
            v.GetMasterVolume(out level);
            v.GetMute(out mute);
            found = Json.Obj("id", p.ProcessName, "vol", mute ? 0 : (int)Math.Round(level * 100));
        });
        return found;
    }

    // Medya oturumunun kimliği (SourceAppUserModelId) bu süreç mi? Kimlik dosya adı, "MSEdge.UserData.Profile1" ya da "SpotifyAB.SpotifyMusic_zpdn!Spotify"
    // gibi bir paket adıdır; bir parçası süreç adıyla aynıysa ya da onunla başlıyorsa ("AppleMusicWin" → AppleMusic) eşleşir
    internal static bool SameApp(string mediaId, string process)
    {
        string id = mediaId ?? "", name = Plain(process);
        if (id.EndsWith("!App", StringComparison.OrdinalIgnoreCase)) id = id.Substring(0, id.Length - 4);
        if (name == "") return false;
        if (name == "firefox" && Regex.IsMatch(id, "^[0-9A-F]{12,16}(;|$)")) return true;   // Firefox'un kimliği kurulduğu yolun özetidir: 308046B0AF4A39CB
        if (name == "microsoftmediaplayer" && id.StartsWith("Microsoft.Zune", StringComparison.OrdinalIgnoreCase)) return true;   // Medya Oynatıcı eski adını taşır
        foreach (string part in (id + "!" + Plain(id)).Split('.', '!', '_', '\\', '/', ';'))
        {
            string s = Plain(part);
            if (s == name || name.Length > 3 && s.StartsWith(name, StringComparison.Ordinal)) return true;
        }
        return false;
    }
    static string Plain(string s) { return Regex.Replace(s ?? "", @"[\W_]", "").ToLowerInvariant(); }

    void EachApp(Action<Process, ISimpleAudioVolume> act)
    {
        var used = new List<object>();
        try
        {
            foreach (object session in Sessions(used))
            {
                var control = (IAudioSessionControl2)session;
                int state; uint pid;
                control.GetState(out state);
                if (state == 2 /* bitmiş */ || control.IsSystemSoundsSession() == 0 || control.GetProcessId(out pid) < 0 || pid == 0 || Mine((int)pid)) continue;
                try { using (Process p = Process.GetProcessById((int)pid)) act(p, (ISimpleAudioVolume)session); }
                catch (ArgumentException) { }           // süreç az önce kapandı
                catch (InvalidOperationException) { }
            }
        }
        finally { Release(used); }
    }

    // Kendi sesimiz WebView2 alt sürecinden çıkar; programın açtırdığı bir tarayıcı ise "başka" sayılır
    bool Mine(int pid)
    {
        if (DateTime.UtcNow >= forgetAt) { mine.Clear(); forgetAt = DateTime.UtcNow.AddSeconds(10); }
        bool own;
        if (mine.TryGetValue(pid, out own)) return own;
        own = false;
        if (ResourceMonitor.FamilyPids().Contains(pid))
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                    own = pid == Process.GetCurrentProcess().Id || p.ProcessName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { }               // süreç az önce kapandı
        }
        mine[pid] = own;
        return own;
    }
}

// ---- Core Audio arayüzleri: yöntem sırası Windows'taki sırayla aynı olmalı; çağrılmayanlar yalnız yer tutar ----
[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
class MMDeviceEnumeratorCom { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int dataFlow, int states, out IMMDeviceCollection devices);
    void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    void Activate(ref Guid iid, int clsCtx, IntPtr args, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    void OpenPropertyStore(int access, out IPropertyStore store);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection
{
    void GetCount(out uint count);
    void Item(uint index, out IMMDevice device);
}

[StructLayout(LayoutKind.Sequential)]
struct PropertyKey { public Guid Id; public int Pid; }
[StructLayout(LayoutKind.Sequential)]
struct PropVariant { public ushort Type, R1, R2, R3; public IntPtr Value, More; }

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore
{
    void GetCount();
    void GetAt();
    void GetValue(ref PropertyKey key, out PropVariant value);
}

// Belgesiz ama Windows 7'den beri değişmedi; varsayılan aygıtı değiştirmenin başka yolu yok
[ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
class PolicyConfigCom { }

[ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPolicyConfig
{
    void GetMixFormat();
    void GetDeviceFormat();
    void ResetDeviceFormat();
    void SetDeviceFormat();
    void GetProcessingPeriod();
    void SetProcessingPeriod();
    void GetShareMode();
    void SetShareMode();
    void GetPropertyValue();
    void SetPropertyValue();
    void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2
{
    void GetAudioSessionControl();
    void GetSimpleAudioVolume();
    void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator
{
    void GetCount(out int count);
    void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    void GetState(out int state);
    void GetDisplayName();
    void SetDisplayName();
    void GetIconPath();
    void SetIconPath();
    void GetGroupingParam();
    void SetGroupingParam();
    void RegisterAudioSessionNotification();
    void UnregisterAudioSessionNotification();
    void GetSessionIdentifier();
    void GetSessionInstanceIdentifier();
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioMeterInformation
{
    void GetPeakValue(out float peak);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISimpleAudioVolume
{
    void SetMasterVolume(float level, ref Guid context);
    void GetMasterVolume(out float level);
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioEndpointVolume
{
    void RegisterControlChangeNotify();
    void UnregisterControlChangeNotify();
    void GetChannelCount();
    void SetMasterVolumeLevel();
    void SetMasterVolumeLevelScalar(float level, ref Guid context);
    void GetMasterVolumeLevel();
    void GetMasterVolumeLevelScalar(out float level);
    void SetChannelVolumeLevel();
    void SetChannelVolumeLevelScalar();
    void GetChannelVolumeLevel();
    void GetChannelVolumeLevelScalar();
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}
