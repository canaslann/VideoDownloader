VideoDownloader
Windows 10/11 · 64 bit

1. VideoDownloader.exe ve Kurulum.bat dosyalarını aynı klasöre koy.
2. VideoDownloader.exe ile aynı klasördeki Kurulum.bat dosyasını çalıştır.
   Kurulum, FFmpeg ve FFprobe'u indirir ve ffmpeg\bin klasörüne yerleştirir.
   Kurulum tamamlanınca VideoDownloader.exe dosyasını aç.
3. Video sayfasının adresini yapıştır ve Tarayıcıda Aç'a tıkla.
   Açılan Edge veya Chrome penceresinde videoyu başlat.
   Video oynarken uygulamada Kaynakları Tara'ya tıkla.
4. Listede video süresine uygun kaynağı seç ve Videoyu İndir'e bas.
   Oynatıcıda istediğin altyazı seçeneği varsa indirmeden önce etkinleştir.

YouTube için Kurulum.bat, yt-dlp'yi indirir. Node.js 22 veya üzeri kuruluysa
onu kullanır, gerekirse Deno'yu indirir. Video veya Shorts bağlantısını
yapıştır, YouTube Hazırla'ya tıkla, kaynak listesinden kaliteyi seç ve
Videoyu İndir'e tıkla.

Uygulama 60 saniyenin altındaki kaynakları listeden çıkarır. Doğrudan
MP4, MKV, WebM, M3U8 ve MPD bağlantılarını da yapıştırabilirsin.
DASH/HLS akışlarında sonlu bir süre ve erişilebilir medya parçaları gerekir.
Video MKV olarak kaydedilir. Uyumlu metin altyazıları MKV içine eklenir.
Oynatıcının ayrı dosya olarak sunduğu altyazılar ayrıca videonun yanına
kaydedilir. Site ayrı altyazı sunmuyorsa ayrı dosya oluşmaz. Videonun
görüntüsüne gömülü yazılar görüntünün bir parçası olarak kalır.

Geçici bağlantı zaman aşımına uğrarsa, tarayıcıyı uygulamadan yeniden açıp
videoyu bir kez daha oynat. Uygulamayı kapattığında uygulamanın açtığı
geçici tarayıcı kapanır ve devam eden işlem iptal edilir.
İndirme iznin olan içeriklerde kullan.

Kaynak kodu src klasöründedir. Windows'ta bulunan C# derleyicisiyle yeniden
derlemek için Derle.cmd dosyası kullanılabilir.
