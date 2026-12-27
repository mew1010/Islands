# Islands

Ekranın üst ortasında duran küçük bir ada: tıklayınca açılır; tema, hayvan ve efekt oradan seçilir. Windows için canlı duvar kâğıdı: masaüstü simgeleri manzaranın parçası olur. Görev çubuğunda dolaşan bir kedi, köpek, panda, sincap ya da kirpi, ekranın tamamında gezen bir kuş ya da balık (Alive) ve kar, yağmur, göçmen kuşlar gibi ekran efektleri (Aura) de içindedir.

## Kurulum

Gerekenler: 64 bit Windows 10/11 ve internet bağlantısı. Yönetici yetkisi gerekmez.

1. [Islands-Setup.exe](https://github.com/mew1010/Islands/releases/latest/download/Islands-Setup.exe) dosyasını indirip açın.
2. **Kur**'a basın. Windows uyarı verirse **Ek bilgi › Yine de çalıştır**'ı seçin.

Kurucu eksikse WebView2'yi ve güncellemeler için git'i kurar, programı `%LOCALAPPDATA%\Programs\Islands` içine indirip derler, Başlat menüsüne ekler ve Windows ile başlatır. Program kendini tepsi menüsündeki **Güncelle** ile günceller. Bilgisayarda Flowers varsa ayarları ilk kurulumda aktarılır ve Windows ile başlaması kapatılır; eski program silinmez. Kaldırmak için **Ayarlar › Uygulamalar › Islands › Kaldır**.

### Diğer yollar

**Komut dosyasıyla:** [Islands-Kur.cmd](https://github.com/mew1010/Islands/releases/latest/download/Islands-Kur.cmd) dosyasını indirip çift tıklayın; kurucuyla aynı işi yapar.

**PowerShell'den:**

```powershell
irm https://raw.githubusercontent.com/mew1010/Islands/main/tools/install.ps1 -OutFile $env:TEMP\islands-install.ps1; powershell -ExecutionPolicy Bypass -File $env:TEMP\islands-install.ps1
```

**Elle (git ile):** Microsoft Edge WebView2 Runtime ve git gerekir.

```powershell
git clone https://github.com/mew1010/Islands
```

```powershell
powershell -ExecutionPolicy Bypass -File Islands\host\build.ps1
```

```powershell
Islands\host\bin\Islands.exe
```

ZIP olarak indirilen kopya da derlenip çalışır ama kendini güncelleyemez.
