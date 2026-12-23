# STATUS — devir notu

Son güncelleme: 2026-12-23. Yeni oturum önce bunu, sonra `docs/review/DECISIONS.md`, gerekirse
`ARCHITECTURE.md` / `PROTOCOL.md` okur. Ayrıntılı geçmiş git log'da.

## Ne bu proje
Windows 11 ↔ iPhone/iPad, AirDrop benzeri dosya aktarımı. BLE yalnız keşif/sinyal; veri doğrudan TCP
(aynı ağ) → PC Mobil etkin noktası (iPhone Wi-Fi'sız) → BLE (≤64 KB, kulaklık yokken) → Cloudflare
aktarma sunucusu (izolasyonlu ağ, veri kotası onayıyla). Uçtan uca Noise (IK / XX / XXpsk3).
UX (Efe): kurulumsuz, eşleştirme isteğe bağlı (XX + alıcı onayı + 4 haneli kod), izinler yalnız "Gönder"de,
gelen medya Galeri'ye en yeni tarihle, paylaşım menüsü rehberi, tema Sistem/Açık/Koyu, TR + EN.

## Kod ve doğrulama (2026-12-21)
| Parça | Yer | Durum |
|---|---|---|
| C# çekirdek | `windows/src/WinDrop.Core` | 340 test geçiyor |
| Windows servisleri | `windows/src/WinDrop.Platform` | 255 test geçiyor |
| Windows uygulaması (WPF) | `windows/src/WinDrop.App` | Derleniyor, 0 uyarı |
| Swift çekirdek | `ios/WinDropKit` | 117 test (SwiftBox WSL) |
| iOS uygulaması + uzantı | `ios/App` (XcodeGen) | CI yeşil (run 51410866224), IPA `dist/WinDrop-0.3.1-unsigned.ipa` (Release'de henüz yalnız `v0.3.0` var) |
| Aktarma/push sunucusu | `relay/` | 52 test; Cloudflare'e henüz kurulmadı |
| Çapraz uyum | `windows/tools/WinDrop.Interop` | TCP 6/6 + relay 3/3 PASS |
| CI | `.github/workflows/{ios,interop,windows,relay}.yml` + `ios-release.yml` (elle) | Yol filtreli + concurrency; hepsi yeşil. macOS arm64 kapasite kısıtında iş atanmayıp iptal olabilir → `gh workflow run ios.yml -f runner=macos-26-intel` |

Komutlar (depo kökünden; 23 Ara'dan beri yerel depo `Desktop\E\WinDrop`):
- Windows: `dotnet test windows\WinDrop.slnx` (dotnet: `C:\Program Files\dotnet\dotnet.exe`)
- Swift: `wsl -d SwiftBox -u root -- bash -lc ". ~/.local/share/swiftly/env.sh; cd ios/WinDropKit && swift test"` (önbellek bozuksa `--scratch-path /root/wdbuild`)
- Çapraz: `wsl -d SwiftBox -u root -- bash -lc "bash windows/tools/WinDrop.Interop/run-interop.sh"`
- Windows paket: `build\publish.ps1 -Version x.y.z` → `dist\WinDrop-win-x64.zip`
- iOS çeviri denetimi: `py -3 ios\App\Localization\check-xcstrings.py`
- iOS Release (yeniden derlemeden, son başarılı iOS CI IPA'sı): `gh workflow run ios-release.yml -f version=x.y.z`

## ŞU AN YARIM — ilk iş bunlar
0. **Tarama düzeltmeleri (21 Ara, main'de):** genel taramada bulunan dört ciddi hata düzeltildi: PC'de ~20 sn'den sonra
   verilen onayın boşa gitmesi, çerçeve ortasında kopan TCP'nin devamı öldürmesi, iPhone'dan yavaş bağlantıda gönderimin
   30 sn'de kesilmesi, `install.ps1 -InstallRoot`'un yabancı klasörü silmesi.
   Kurulu 0.3.0 bunları içermez: cihaz denemesi (madde 1) yeni Windows + iOS sürümüyle yapılmalı. Gerçek cihazda denenmedi.
   Listesiz (0.3.0) kurulum yeni `uninstall.ps1` ile klasörü silmez; önce yeni sürümü üstüne kurmak yeterli.
   **Taramadan kalan, kodda doğrulanan:** çökme sonrası etkin nokta özgün ayar yedeğinin üzerine yazılması
   (`HotspotManager.cs`), devamda boş alan denetiminin tüm boyutu sayması (`FileReceiver.cs`), PC eşleştirmede 60 sn sonra
   "Kabul"ün başarılı görünmesi (`PairingViewModel.cs`), iOS eşleştirme iptalinin durmaması (`PairingController.swift`),
   iOS `.part` dosyalarının temizlenmemesi (`Storage.swift`).
   **Taramada bildirilen, doğrulanmayan:** iOS'ta kopma sonrası devam ve `cancel` yok; etkin nokta durumunda BLE yedeğinin
   reddi; iptal/kopma sonrası PC onay penceresinin açık kalması; sürücüler arası taşımada 30 sn yanlış zaman aşımı; relay'de
   geri basınç yok.
1. **0.3.1 kurulumu + cihaz denemesi (Efe):** paketler hazır, kurulmadı: `dist\WinDrop-win-x64.zip` (SHA256 `b229d252…`) ve
   `dist\WinDrop-0.3.1-unsigned.ipa` (SHA256 `2cf2f1ff…`). Bu PC'de hâlâ 0.3.0 kurulu. IPA App Group yetkisini ad-hoc imzayla
   taşıyor → Sideloadly/SideStore grubu görür, uygulama ile paylaşım uzantısı tek kimlik olmalı (Ayarlar > Tanılama
   "Ortak kimlik"). Denenecek: iki yönde aktarım, paylaşım menüsünden gönderim, PC teklif penceresi (odak çalmıyor,
   60 sn'de ret; ses/yanıp sönme yok).
2. **SideStore'a geçiş (Efe kararı: önce dene):** Kurulum yolu iloader (Windows) + iPhone'da LocalDevVPN; sonra
   yenileme bilgisayarsız. SideStore paket kimliğini değiştirebilir (`.TEAMID` eki) → PC iPhone'u yeni cihaz görür,
   yeniden tanışma gerekir. Grup adı `group.<yeni kimlik>` olur; `SharedGroup` bunu dener. Doğrulanmadı: uzantı ve
   grubun SideStore'da gerçekten paylaşılması, eduroam'da yenileme, kararlı 0.6.x'te oturum açma sorunu (alpha/nightly
   gerekebilir). Ücretsiz hesap: SideStore dahil 3 uygulama, haftada 10 App ID (uzantı da sayılıyor olabilir).
3. **Kod–belge uyuşmazlıkları (belge değişmedi, karar gerek):** `protocol-consistency.md` U12 (iOS `rate` ↔
   belge `rate_limited`), U13 (`caps.relay` gönderilmiyor), U14 (`relay` yalnız PC→iPhone), U25 (`btAudio` ile
   BLE kesmesi yalnız PC'de), U22 (klasör kuralları platformlar arası farklı).
4. Ertelenen inceleme maddeleri: `windows-core-fixes.md`, `windows-app-fixes.md`, `ios-app-fixes.md` sonundaki
   "ertelendi" listeleri.
5. Karar bekleyen: iOS "eşli bilgisayarlardan otomatik kabul" varsayılanı açık (inceleme riskli buldu; Efe'ye soruldu).
6. Ortam: bu makinede git `user.name`/`user.email` ayarlı değil; commit için
   `git -c user.name="Efe" -c user.email="293901263+efeeyyy@users.noreply.github.com" commit` kullan (Efe kararı, 21 Ara: gizli adres). `fix/windows-app-review` ve `fix/windows-small-deferred` dalları `main`'e birleştirilip temizlendi.

Yapıldı (15–18 Kas): Windows inceleme düzeltmeleri main'de; PROTOCOL.md yeniden düzenlendi ve tüm kod/belge `§`
atıfları yeni numaralarda (kalan yalnız `docs/review/` tarihsel raporları: `docs/review/protocol-section-refs.txt`);
RollingFileLog kararsız testi düzeltildi; iOS IPA'ya yetki gömme; `ios-release.yml`.

## Kurulum / ortam notları (önemli)
- **Claude kabuğu MSIX sanallaştırması altında:** `%LOCALAPPDATA%` okuma/yazma sanal kopyaya gidebilir.
  Gerçek günlük/ayar okumak ve kurulum için `Invoke-CimMethod Win32_Process Create` ile süreç başlat;
  örnek: kur → `dist\setup\install.ps1 -SkipFirewall` bu yolla, sonra uygulamayı aynı yolla başlat.
  Gerçek günlük: `C:\Users\Efe\AppData\Local\WinDrop\logs\app.log`.
- Yeniden kurulumda çalışan `WinDrop.App` kapatılmalı (Stop-Process); Efe'ye haber ver.
- iPhone kurulum: Sideloadly + iTunes **web** sürümü + Apple Mobile Device Support (Store sürümü çalışmaz).
- SwiftBox WSL: `C:\Users\Efe\WSL\swiftbox` (imaj `C:\Users\Efe\WSL\images\` silinebilir).
- GitHub: `efeeyyy/windrop` (herkese açık / public, `MIT` lisansı).
- Güvenlik duvarı: ürün kuralları kurulu ("WinDrop data", "WinDrop hotspot data").

## Cihazda doğrulananlar (Efe, iPhone + bu PC, 18–19 Eki)
BLE keşif, iki yönde aktarım (~10 MB/s eduroam), etkin nokta yolu + 2 dk otomatik kapanma + ayar geri
yükleme, PC yeniden başlayınca otomatik yeniden bağlanma, QR eşleştirme, Galeri kaydı, küçük resimler,
yol değişimi (Wi-Fi açılınca doğrudan yola geçiş).
Henüz denenmedi: AirPods çalarken gönderim, paylaşım menüsünden gönderim (tek kimlik), arka planda
bildirim, 500 MB+ video, aktarım ortasında Wi-Fi kopması/devam, BLE küçük dosya, iPad, İngilizce arayüz.

## Kullanıcıya bağlı / ileride
- Aktarma sunucusunu Cloudflare'e kurmak (`relay/README.md`, Efe'nin hesabı).
- Push + otomatik Wi-Fi katılma + 7 gün sınırının kalkması: ücretli Apple hesabı.
- İmzalı Windows yükleyici (MSIX/Inno).
