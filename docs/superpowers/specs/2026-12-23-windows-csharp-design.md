# Windows sürümünün C# ile yeniden yazımı

**Amaç:** Zilin zamanında, bir kez ve duyulur biçimde çalması; Android uygulamasıyla
eşleştirme ve uzaktan yönetimin kopmadan sürmesi.

**Seçilen yol:** WinForms + .NET Framework 4.8, tek exe. Değerlendirilen diğer yollar:
Python'u düzeltmek (en kısa yol, ama bakım iki dilde kalır), yeni .NET (Windows 7 yok).

**Kurallar**
- `%APPDATA%\ZilTakipProgrami` altındaki dosyalar ve ağ protokolü (UDP 47601, TCP 47602) aynı kalır.
- Zamanlayıcı "şu dakika mı?" diye değil, "son kontrolden bu yana ne geldi?" diye bakar.
  2 dakikaya kadar gecikmiş zil çalar, daha eskisi "kaçırıldı" diye kaydedilir.
- Namaz vakitleri aylık indirilir, ağ hatasında yeniden denenir. İmsak = Fajr.
- Yangın sesi durdurulana kadar tekrarlar; zamanlanmış zil onu kesmez.
- Ses dosyası bulunamazsa varsayılan ses çalar. Başarı yalnızca çalma gerçekten başlayınca yazılır.
- Ayarlar yedekli yazılır; bozuk dosyada yedekten dönülür.
- Uzaktan gelen ayar, bu bilgisayara özgü alanları (hoparlör, tepsi, açılış) değiştirmez.

**Bağlantı sürekliliği**
- Dinleyiciler hiçbir ağ hatasında ölmez; ağ değişince ve uykudan dönünce yeniden kurulur.
- Eşleşmiş cihazlar 15 sn'de bir yoklanır, IP değişirse yeni adres bulunur ve karşı tarafa tazelettirilir.
- Yayın, bilgisayardaki tüm ağ kartlarından yapılır (VPN / sanal kart sorunu).
- Eşleşme yanıtı tekrarlanır. Ayar gönderimi başarılı olana dek yeniden denenir, "zil çal" iki kez gönderilmez.

**Kapsam dışı:** Android uygulaması, `whitelabel` dalı, internet üzerinden (farklı ağlardan) erişim.
