using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("VideoDownloader")]
[assembly: AssemblyProduct("VideoDownloader")]

namespace VideoDownloader
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainWindow());
        }
    }

    internal sealed partial class MainWindow : Form
    {
        private readonly TextBox url = new TextBox(), output = new TextBox(), title = new TextBox();
        private readonly SourcePicker choices = new SourcePicker();
        private readonly Label status = new Label(), counts = new Label(), toolsStatus = new Label();
        private readonly DownloadProgress progress = new DownloadProgress();
        private readonly Button start, scan, download, cancel, outputBrowse, toolsBrowse;
        private Capture capture;
        private MediaLink directLink;
        private string youtubeAddress;
        private string ffmpegFolder;
        private MediaLink[] lastSnapshot = new MediaLink[0];
        private CancellationTokenSource operation;
        private bool closing;
        private bool busy;
        private bool preferJapaneseAudio;

        private void UpdateTools()
        {
            toolsStatus.ForeColor = ffmpegFolder == null ? muted : accent;
            toolsStatus.Text = ffmpegFolder == null ? "İndirmek için ffmpeg.exe ve ffprobe.exe klasörünü seç." : "FFmpeg hazır";
        }

        private void ChooseOutput()
        {
            using (var chooser = new FolderBrowserDialog { Description = "Videonun kaydedileceği klasör", SelectedPath = output.Text })
                if (chooser.ShowDialog(this) == DialogResult.OK) output.Text = chooser.SelectedPath;
        }

        private void ChooseTools()
        {
            using (var chooser = new FolderBrowserDialog { Description = "ffmpeg.exe ve ffprobe.exe içeren bin klasörü", SelectedPath = ffmpegFolder ?? "" })
            {
                if (chooser.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var check = new MediaTools(chooser.SelectedPath);
                    ffmpegFolder = chooser.SelectedPath;
                    UpdateTools();
                    UpdateButtons();
                    GC.KeepAlive(check);
                }
                catch (InvalidOperationException ex) { SetStatus(ex.Message, true); }
            }
        }

        private void SetStatus(string text, bool error = false)
        {
            status.ForeColor = error ? Color.FromArgb(255, 164, 161) : foreground;
            status.Text = text;
        }

        private void UpdateButtons()
        {
            start.Enabled = !busy;
            bool youtubeReady = youtubeAddress != null && YouTube.IsInstalled;
            scan.Enabled = (capture != null || directLink != null || youtubeReady) && ffmpegFolder != null && !busy;
            download.Enabled = (choices.SelectedItem is Video ||
                (youtubeReady && choices.SelectedItem is YouTubeFormat && ffmpegFolder != null)) && !busy;
            cancel.Enabled = operation != null || (capture != null && !busy);
            cancel.Text = operation == null && capture != null && !busy ? "Tarayıcıyı Kapat" : "İptal";
            outputBrowse.Enabled = !busy;
            toolsBrowse.Enabled = !busy;
        }

        private async Task Start()
        {
            string address = url.Text.Trim();
            if (!MediaLink.IsWeb(address))
            {
                SetStatus("Video bağlantısını (https://…) yapıştır.", true);
                return;
            }

            StopCapture();
            if (YouTube.IsSite(address))
            {
                youtubeAddress = YouTube.VideoAddress(address);
                if (youtubeAddress == null)
                {
                    SetStatus("Bir YouTube video veya Shorts bağlantısı gir.", true);
                    return;
                }
                title.Text = "";
                if (ffmpegFolder == null || !YouTube.IsInstalled)
                    SetStatus("YouTube için Kurulum.bat dosyasını çalıştırıp uygulamayı yeniden aç.", true);
                else
                    await Scan();
                UpdateButtons();
                return;
            }

            var page = new Uri(address);
            preferJapaneseAudio = page.Host.Split('.').Contains("anizume", StringComparer.OrdinalIgnoreCase);
            string slug = page.Segments.LastOrDefault() ?? "";
            slug = Uri.UnescapeDataString(slug.Trim('/')).Replace('-', ' ').Trim();
            title.Text = slug == "" ? "Video" : slug;
            string kind = MediaLink.Identify(address, "");
            if (kind == "HLS" || kind == "DASH" || kind == "Video")
            {
                directLink = new MediaLink { Url = address, Kind = kind };
                UpdateButtons();
                if (ffmpegFolder == null) SetStatus("Doğrudan video adresi hazır. Tarama için FFmpeg klasörünü seç.");
                else await Scan();
                return;
            }

            var active = new Capture();
            capture = active;
            active.Changed += (videos, subtitles) =>
            {
                if (IsDisposed || !IsHandleCreated || closing) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (capture == active) counts.Text = string.Format("{0} video adayı · {1} ayrı altyazı bağlantısı", videos, subtitles);
                    }));
                }
                catch (InvalidOperationException) { }
            };

            busy = true;
            UpdateButtons();
            SetStatus("Geçici tarayıcı açılıyor…");
            try
            {
                await active.StartAsync(address);
                if (!closing) SetStatus(ffmpegFolder == null
                    ? "Videoyu oynat. Tarama için önce FFmpeg klasörünü seç."
                    : "Video oynarken Kaynakları Tara’ya tıkla.");
            }
            catch (Exception ex)
            {
                if (!closing)
                {
                    StopCapture();
                    SetStatus(ex is InvalidOperationException ? ex.Message : "Tarayıcı açılamadı. Edge ve Chrome kurulumunu kontrol et.", true);
                }
            }
            finally { busy = false; if (!closing) UpdateButtons(); }
        }

        private async Task Scan()
        {
            if (youtubeAddress != null)
            {
                if (ffmpegFolder != null) await ScanYouTube(youtubeAddress);
                return;
            }
            if ((capture == null && directLink == null) || ffmpegFolder == null) return;
            using (var token = Begin("Kaynakların süreleri kontrol ediliyor…"))
            {
                choices.Items.Clear();
                try
                {
                    lastSnapshot = capture == null ? new[] { directLink } : await capture.SnapshotAsync();
                    token.Token.ThrowIfCancellationRequested();
                    var videos = await new MediaTools(ffmpegFolder).FindVideos(lastSnapshot, token.Token, preferJapaneseAudio);
                    if (videos.Length == 0)
                        SetStatus("En az 60 saniyelik kaynak bulunamadı. Videonun oynadığını kontrol edip tekrar tara.", true);
                    else
                    {
                        choices.Items.AddRange(videos.Cast<object>().ToArray());
                        choices.SelectedIndex = 0;
                        if (preferJapaneseAudio)
                        {
                            SetStatus(videos.Any(item => item.Sound != null && item.Sound.IsJapanese)
                                ? "Listeden Japonca sesli kaynağı seçip Videoyu İndir’e tıkla."
                                : "Japonca olarak etiketlenen ses bulunamadı. Oynatıcıda Japonca kaynağı açıp tekrar tara.");
                            return;
                        }
                        SetStatus("Video kaynağı hazır. İndir düğmesiyle kaydet.");
                    }
                }
                catch (OperationCanceledException) { if (!closing) SetStatus("Tarama iptal edildi."); }
                catch (Exception ex) { if (!closing) Error(ex, "Kaynaklar taranamadı."); }
                finally { End(); }
            }
        }

        private async Task ScanYouTube(string address)
        {
            using (var token = Begin("YouTube kaynakları alınıyor."))
            {
                choices.Items.Clear();
                choices.Invalidate();
                counts.Text = "";
                try
                {
                    var formats = await new MediaTools(ffmpegFolder).FindYouTubeFormats(address, token.Token);
                    token.Token.ThrowIfCancellationRequested();
                    if (address != youtubeAddress) return;
                    if (formats.Length == 0)
                    {
                        SetStatus("İndirilebilir YouTube kaynağı bulunamadı.", true);
                        return;
                    }

                    choices.Items.AddRange(formats);
                    choices.SelectedIndex = 0;
                    counts.Text = string.Format("{0} YouTube kalite seçeneği", formats.Length);
                    SetStatus("İstediğin kaliteyi seçip Videoyu İndir’e tıkla.");
                }
                catch (OperationCanceledException) { if (!closing && address == youtubeAddress) SetStatus("Tarama iptal edildi."); }
                catch (Exception ex) { if (!closing && address == youtubeAddress) Error(ex, "YouTube kaynakları alınamadı."); }
                finally { End(); }
            }
        }

        private async Task Download()
        {
            var video = choices.SelectedItem as Video;
            var youtubeFormat = choices.SelectedItem as YouTubeFormat;
            var youtube = youtubeAddress;
            string folder = output.Text.Trim();
            if ((youtube == null ? video == null : youtubeFormat == null) || folder == "" || !Path.IsPathRooted(folder))
            {
                SetStatus("Video kaynağını ve geçerli bir kayıt klasörünü seç.", true);
                return;
            }

            using (var token = Begin("Video ve mevcut altyazılar indiriliyor…"))
            {
                try
                {
                    var active = capture;
                    if (active != null) lastSnapshot = await active.SnapshotAsync();
                    var tools = new MediaTools(ffmpegFolder);
                    var feedback = new Progress<int>(percent => { if (!closing && busy) progress.Value = percent; });
                    if (youtube != null) SetStatus("YouTube videosu indiriliyor.");
                    var result = youtube == null
                        ? await tools.Download(video, lastSnapshot, folder, title.Text, feedback, token.Token)
                        : await tools.DownloadYouTube(youtube, youtubeFormat, folder, title.Text, feedback, token.Token);
                    progress.Value = 100;
                    if (youtube != null)
                    {
                        SetStatus("Kaydedildi · " + Path.GetFileName(result.Path));
                        return;
                    }
                    SetStatus(string.Format("Kaydedildi · {0} · {1} gömülü, {2} ayrı altyazı", Path.GetFileName(result.Path), result.Embedded, result.Separate));
                }
                catch (OperationCanceledException) { if (!closing) SetStatus("İndirme iptal edildi."); }
                catch (Exception ex) { if (!closing) Error(ex, "İndirme tamamlanamadı."); }
                finally { End(); }
            }
        }

        private void Error(Exception ex, string message)
        {
            if (ex is InvalidOperationException) message = ex.Message;
            else if (ex is IOException || ex is UnauthorizedAccessException) message += " Kayıt klasörünü ve boş disk alanını kontrol et.";
            else if (ex is System.ComponentModel.Win32Exception) message += " FFmpeg klasörünü kontrol et.";
            SetStatus(message, true);
        }

        private CancellationTokenSource Begin(string message)
        {
            operation = new CancellationTokenSource();
            busy = true;
            progress.Value = 0;
            SetStatus(message);
            UpdateButtons();
            return operation;
        }

        private void End()
        {
            operation = null;
            busy = false;
            if (!closing) UpdateButtons();
            else Close();
        }

        private void StopCapture()
        {
            var active = capture;
            capture = null;
            directLink = null;
            youtubeAddress = null;
            preferJapaneseAudio = false;
            counts.Text = "";
            if (active != null)
            {
                active.Dispose();
                SetStatus("Geçici tarayıcı kapatıldı.");
            }
            lastSnapshot = new MediaLink[0];
            choices.Items.Clear();
            UpdateButtons();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (operation != null && e.CloseReason == CloseReason.UserClosing)
            {
                closing = true;
                e.Cancel = true;
                operation.Cancel();
                if (capture != null) capture.Dispose();
                return;
            }

            closing = true;
            if (operation != null) operation.Cancel();
            if (capture != null) capture.Dispose();
            base.OnFormClosing(e);
        }
    }
}
