// Medya oturumunun kimliği ile ses oturumunun süreç adı eşleşiyor mu (derleme komutu scripts/check.sh'de)
using System;

static class AudioTest
{
    static int fails;
    static void Check(string id, string process, bool same)
    {
        if (AudioWatch.SameApp(id, process) != same) { fails++; Console.WriteLine("BAŞARISIZ: " + id + " / " + process); }
    }

    static int Main()
    {
        Check("Spotify.exe", "Spotify", true);
        Check("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify", true);
        Check("MSEdge", "msedge", true);
        Check("MSEdge.UserData.Profile1", "msedge", true);
        Check("Chrome", "chrome", true);
        Check("Chrome._crx_cinhimbnkkaeohfgghhklpk", "chrome", true);
        Check("308046B0AF4A39CB", "firefox", true);
        Check("firefox.exe", "firefox", true);
        Check("Mozilla.Firefox_n80bbvh6b1yt2!App", "firefox", true);
        Check("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "AppleMusic", true);
        Check("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Microsoft.Media.Player", true);
        Check("com.github.th-ch.youtube-music", "YouTube Music", true);
        Check(@"{6D809377-6AF0-444B-8957-A3773F02200E}\VideoLAN\VLC\vlc.exe", "vlc", true);
        Check("My.Player.exe", "My.Player", true);

        Check("MSEdge", "msedgewebview2", false);
        Check("Chrome", "msedge", false);
        Check("Spotify.exe", "chrome", false);
        Check("Foo.Bar_abc!App", "App", false);
        Check("", "chrome", false);
        Check(null, "chrome", false);
        Check("Chrome", "", false);
        fails += LiveTest.Run();
        Console.WriteLine(fails == 0 ? "Tüm testler geçti" : fails + " test başarısız");
        return fails == 0 ? 0 : 1;
    }
}
