# Ceselsan Zil Takip, Windows sürümü (C#)

Tek exe, kurulum gerektirmez. .NET Framework 4.8 ister (Windows 10 1903 ve sonrasında hazır gelir, Windows 7 SP1'e ayrıca kurulur).
Eski Python sürümünün `%APPDATA%\ZilTakipProgrami\config.json` ayarlarını okur; Android uygulamasıyla aynı protokolü konuşur (UDP 47601, TCP 47602).

Derleme: `dotnet build -c Release` → `bin/Release/net48/CeselsanZilTakip.exe`
(Klasör yolu çok uzunsa Windows'un 260 karakter sınırına takılır; projeyi kısa bir yola kopyalayın.)

Testler (`tests/` içinde `dotnet build -c Release` sonrası):

- `Tests.exe`: zil zamanlaması, ayar göçleri, namaz vakitleri, ses
- `python interop_test.py <Tests.exe> <../../zil_takip>`: eski sürümün ağ koduna karşı uyum ve kopma denemeleri (`requests`, `numpy`, `sounddevice` kurulu olmalı)
- `Tests.exe shots <klasör>`: bütün ekranların görüntüsünü alır

Canlı konuşma: telefon `auth` sonrası `{"type":"cmd","cmd":"talk"}` yollar, `{"ok":true}` yanıtından sonra aynı TCP bağlantısından ham ses akıtır (16 kHz, 16 bit, tek kanal, 20 ms'lik parçalar). Telefon tarafı: `zil_takip_android/.../TalkSession.kt`.
