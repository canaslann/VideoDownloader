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

    internal sealed class MainWindow : Form
    {
        private readonly Color background = Color.FromArgb(22, 25, 33);
        private readonly Color surface = Color.FromArgb(34, 39, 49);
        private readonly Color foreground = Color.FromArgb(239, 242, 249);
        private readonly Color muted = Color.FromArgb(179, 189, 208);
        private readonly Color accent = Color.FromArgb(117, 220, 188);
        private readonly TextBox url = new TextBox(), output = new TextBox(), title = new TextBox();
        private readonly ComboBox choices = new ComboBox();
        private readonly Label status = new Label(), counts = new Label(), toolsStatus = new Label();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly Button start, scan, download, cancel, outputBrowse, toolsBrowse;
        private Capture capture;
        private MediaLink directLink;
        private string ffmpegFolder;
        private MediaLink[] lastSnapshot = new MediaLink[0];
        private CancellationTokenSource operation;
        private bool closing;
        private bool busy;

        internal MainWindow()
        {
            Text = "VideoDownloader";
            Font = new Font("Segoe UI", 10);
            BackColor = background;
            ForeColor = foreground;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(820, 555);
            MinimumSize = new Size(680, 594);
            AutoScaleMode = AutoScaleMode.Dpi;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(26, 19, 26, 12), ColumnCount = 1, RowCount = 15 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int row in new[] { 40, 25, 24, 40, 24, 40, 24, 40, 24, 40, 46, 24, 39, 32 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, row));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);

            var heading = Caption("VideoDownloader", foreground);
            heading.Font = new Font("Segoe UI", 21, FontStyle.Bold);
            layout.Controls.Add(heading, 0, 0);
            layout.Controls.Add(Caption("Videoyu tarayıcıda oynat, kaynağı tara ve altyazısıyla kaydet.", muted), 0, 1);
            layout.Controls.Add(Caption("Video adresi", foreground), 0, 2);
            SetField(url, "Video adresi");
            start = ButtonFor("Tarayıcıda Aç", true, async () => await Start());
            layout.Controls.Add(Row(url, start), 0, 3);
            layout.Controls.Add(Caption("Kayıt klasörü", foreground), 0, 4);
            SetField(output, "Kayıt klasörü");
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            output.Text = Directory.Exists(downloads) ? downloads : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            outputBrowse = ButtonFor("Klasör Seç", false, ChooseOutput);
            layout.Controls.Add(Row(output, outputBrowse), 0, 5);
            layout.Controls.Add(Caption("Dosya adı", foreground), 0, 6);
            SetField(title, "Dosya adı");
            title.Text = "Video";
            layout.Controls.Add(title, 0, 7);

            layout.Controls.Add(Caption("Video kaynağı", foreground), 0, 8);
            choices.AccessibleName = "Video kaynağı";
            choices.DropDownStyle = ComboBoxStyle.DropDownList;
            choices.BackColor = surface;
            choices.ForeColor = foreground;
            choices.Dock = DockStyle.Top;
            choices.SelectedIndexChanged += (sender, args) => UpdateButtons();
            scan = ButtonFor("Kaynakları Tara", false, async () => await Scan());
            layout.Controls.Add(Row(choices, scan), 0, 9);

            download = ButtonFor("Videoyu İndir", true, async () => await Download());
            cancel = ButtonFor("İptal", false, () => { if (operation != null) operation.Cancel(); else StopCapture(); });
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            actions.Controls.Add(download);
            actions.Controls.Add(cancel);
            layout.Controls.Add(actions, 0, 10);
            progress.Dock = DockStyle.Top;
            progress.Height = 6;
            progress.Margin = new Padding(3, 8, 3, 6);
            layout.Controls.Add(progress, 0, 11);

            SetupLabel(status, "Video adresini yapıştırıp Tarayıcıda Aç'a tıkla.", foreground);
            status.AutoEllipsis = false;
            layout.Controls.Add(status, 0, 12);
            SetupLabel(counts, "", muted);
            layout.Controls.Add(counts, 0, 13);

            SetupLabel(toolsStatus, "", muted);
            toolsBrowse = ButtonFor("FFmpeg Klasörü", false, ChooseTools);
            layout.Controls.Add(Row(toolsStatus, toolsBrowse), 0, 14);
            ffmpegFolder = MediaTools.Find();
            UpdateTools();
            UpdateButtons();
            AcceptButton = start;
        }

        private Label Caption(string text, Color color)
        {
            var label = new Label();
            SetupLabel(label, text, color);
            return label;
        }

        private void SetupLabel(Label label, string text, Color color)
        {
            label.Text = text;
            label.ForeColor = color;
            label.Dock = DockStyle.Fill;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.UseMnemonic = false;
        }

        private void SetField(TextBox field, string name)
        {
            field.AccessibleName = name;
            field.Dock = DockStyle.Top;
            field.BackColor = surface;
            field.ForeColor = foreground;
            field.BorderStyle = BorderStyle.FixedSingle;
            field.Margin = new Padding(3, 5, 3, 0);
        }

        private Button ButtonFor(string caption, bool primary, Action action)
        {
            var button = new Button { Text = caption, Width = 149, Height = 33, BackColor = primary ? accent : surface,
                ForeColor = primary ? Color.FromArgb(18, 41, 34) : foreground, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
            button.FlatAppearance.BorderSize = 0;
            button.Click += (sender, arguments) => action();
            return button;
        }

        private static Control Row(Control first, Control second)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 157));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.Controls.Add(first, 0, 0);
            row.Controls.Add(second, 1, 0);
            return row;
        }

        private void UpdateTools()
        {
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
            scan.Enabled = (capture != null || directLink != null) && ffmpegFolder != null && !busy;
            download.Enabled = choices.SelectedItem is Video && !busy;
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
            string slug = new Uri(address).Segments.LastOrDefault() ?? "";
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
            if ((capture == null && directLink == null) || ffmpegFolder == null) return;
            using (var token = Begin("Kaynakların süreleri kontrol ediliyor…"))
            {
                choices.Items.Clear();
                try
                {
                    lastSnapshot = capture == null ? new[] { directLink } : await capture.SnapshotAsync();
                    token.Token.ThrowIfCancellationRequested();
                    var videos = await new MediaTools(ffmpegFolder).FindVideos(lastSnapshot, token.Token);
                    if (videos.Length == 0)
                        SetStatus("En az 60 saniyelik kaynak bulunamadı. Videonun oynadığını kontrol edip tekrar tara.", true);
                    else
                    {
                        choices.Items.AddRange(videos.Cast<object>().ToArray());
                        choices.SelectedIndex = 0;
                        SetStatus("Video kaynağı hazır. İndir düğmesiyle kaydet.");
                    }
                }
                catch (OperationCanceledException) { if (!closing) SetStatus("Tarama iptal edildi."); }
                catch (Exception ex) { if (!closing) Error(ex, "Kaynaklar taranamadı."); }
                finally { End(); }
            }
        }

        private async Task Download()
        {
            var video = choices.SelectedItem as Video;
            string folder = output.Text.Trim();
            if (video == null || folder == "" || !Path.IsPathRooted(folder))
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
                    var result = await new MediaTools(ffmpegFolder).Download(video, lastSnapshot, folder, title.Text,
                        new Progress<int>(percent => { if (!closing && busy) progress.Value = percent; }), token.Token);
                    progress.Value = 100;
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
            if (active != null)
            {
                active.Dispose();
                counts.Text = "";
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
