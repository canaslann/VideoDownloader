using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VideoDownloader
{
    internal sealed class StreamInfo
    {
        internal int Index, Width, Height, FramesPerSecond;
        internal string Type, Codec, Language;
        internal bool IsDefault, AttachedPicture;

        internal bool IsJapanese { get { return Language == "jpn"; } }

        internal string AudioLabel
        {
            get
            {
                switch (Language)
                {
                    case "jpn": return "Japonca";
                    case "eng": return "İngilizce";
                    case "tur": return "Türkçe";
                    case null:
                    case "":
                    case "und": return "Dil belirsiz";
                    default: return Language.ToUpperInvariant();
                }
            }
        }
    }

    internal sealed class Video
    {
        internal MediaLink Link;
        internal double Seconds;
        internal StreamInfo Picture;
        internal StreamInfo Sound;
        internal StreamInfo[] AudioTracks = new StreamInfo[0];
        internal StreamInfo[] Text = new StreamInfo[0];

        internal Video WithSound(StreamInfo sound)
        {
            var option = (Video)MemberwiseClone();
            option.Sound = sound;
            return option;
        }

        public override string ToString()
        {
            var time = TimeSpan.FromSeconds(Seconds);
            string location = new Uri(Link.Url).Host;
            string audio = Sound == null ? "Ses yok" : Sound.AudioLabel;
            if (Sound != null && AudioTracks.Length > 1)
                audio += string.Format(" (ses {0})", System.Array.IndexOf(AudioTracks, Sound) + 1);
            return string.Format("{0:00}:{1:00}:{2:00}   |   {3}p   |   {4}   |   {5}   |   {6}",
                (int)time.TotalHours, time.Minutes, time.Seconds, Picture.Height, audio, Link.Kind, location);
        }
    }

    internal sealed class DownloadResult
    {
        internal string Path;
        internal int Embedded, Separate;
    }

    internal sealed class YouTubeFormat
    {
        internal string Id;
        internal int Resolution, FramesPerSecond;
        internal bool HasAudio;

        internal string Selector { get { return HasAudio ? Id : Id + "+ba"; } }

        public override string ToString()
        {
            return FramesPerSecond > 0
                ? string.Format("{0}p   |   {1} FPS   |   YouTube", Resolution, FramesPerSecond)
                : string.Format("{0}p   |   YouTube", Resolution);
        }
    }

    internal static class YouTube
    {
        internal static readonly string ToolsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "youtube-tools");
        internal static readonly string Downloader = Path.Combine(ToolsFolder, "yt-dlp.exe");
        private static readonly string Deno = Path.Combine(ToolsFolder, "deno.exe");
        internal static bool IsInstalled { get { return File.Exists(Downloader) && RuntimeArgument() != null; } }

        internal static string RuntimeArgument()
        {
            if (File.Exists(Deno)) return "deno:" + Deno;
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string folder = entry.Trim().Trim('"');
                if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(folder)) continue;
                string node = Path.Combine(folder, "node.exe");
                if (File.Exists(node) && FileVersionInfo.GetVersionInfo(node).FileMajorPart >= 22)
                    return "node:" + node;
            }
            return null;
        }

        internal static bool IsSite(string address)
        {
            if (!MediaLink.IsWeb(address)) return false;
            string host = new Uri(address).Host.TrimEnd('.').ToLowerInvariant();
            return host == "youtu.be" || host == "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal);
        }

        internal static string VideoAddress(string address)
        {
            if (!IsSite(address)) return null;
            var uri = new Uri(address);
            string path = uri.AbsolutePath.TrimEnd('/');
            Match id;
            if (uri.Host.TrimEnd('.').Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
                id = Regex.Match(path, @"^/([A-Za-z0-9_-]{11})$");
            else if (path == "/watch")
                id = Regex.Match(uri.Query, @"[?&]v=([A-Za-z0-9_-]{11})(?:&|$)");
            else
                id = Regex.Match(path, @"^/(?:shorts|embed|live)/([A-Za-z0-9_-]{11})$");
            return id.Success ? "https://www.youtube.com/watch?v=" + id.Groups[1].Value : null;
        }
    }

    internal sealed class MediaTools
    {
        internal const double MinimumSeconds = 60;
        private static readonly HashSet<string> TextCodecs = new HashSet<string> {
            "subrip", "webvtt", "ass", "ssa", "mov_text", "text", "sami", "microdvd", "jacosub", "mpl2", "realtext", "subviewer"
        };
        private readonly string ffmpeg, ffprobe;
        private static readonly HttpClient SubtitleClient = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        internal MediaTools(string folder)
        {
            ffmpeg = Path.Combine(folder, "ffmpeg.exe");
            ffprobe = Path.Combine(folder, "ffprobe.exe");
            if (!File.Exists(ffmpeg) || !File.Exists(ffprobe))
                throw new InvalidOperationException("ffmpeg.exe ile ffprobe.exe aynı klasörde olmalı.");
        }

        internal static string Find()
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            var options = new List<string> { root, Path.Combine(root, "ffmpeg", "bin"), Path.Combine(root, "bin") };
            options.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
            foreach (string item in options)
            {
                string dir = item.Trim().Trim('"');
                if (dir == "") continue;
                if (File.Exists(Path.Combine(dir, "ffmpeg.exe")) && File.Exists(Path.Combine(dir, "ffprobe.exe"))) return dir;
            }
            return null;
        }

        internal async Task<Video[]> FindVideos(MediaLink[] links, CancellationToken token, bool preferJapanese = false)
        {
            var queue = links.Where(item => !item.Subtitle)
                .OrderBy(item => item.Kind == "HLS" || item.Kind == "DASH" ? 0 : 1)
                .ThenBy(item => Regex.IsMatch(new Uri(item.Url).AbsolutePath, "intro|trailer|sample|preview", RegexOptions.IgnoreCase) ? 1 : 0)
                .Take(18).ToArray();
            using (var slots = new SemaphoreSlim(4))
            {
                var tasks = queue.Select(async item =>
                {
                    await slots.WaitAsync(token).ConfigureAwait(false);
                    try { return await ProbeRemote(item, token).ConfigureAwait(false); }
                    finally { slots.Release(); }
                }).ToArray();
                var videos = await Task.WhenAll(tasks).ConfigureAwait(false);
                return videos.Where(item => item != null && item.Seconds >= MinimumSeconds)
                    .SelectMany(item => item.AudioTracks.Length == 0
                        ? new[] { item } : item.AudioTracks.Select(item.WithSound))
                    .OrderByDescending(item => Math.Round(item.Seconds / 15))
                    .ThenByDescending(item => preferJapanese && item.Sound != null && item.Sound.IsJapanese)
                    .ThenByDescending(item => item.Picture.Height)
                    .ThenByDescending(item => item.Text.Length)
                    .ThenByDescending(item => item.Sound != null)
                    .ThenByDescending(item => item.Seconds).ToArray();
            }
        }

        private async Task<Video> ProbeRemote(MediaLink item, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    var result = await Run(ffprobe, new[] { "-v", "error", "-show_streams", "-show_format", "-show_programs", "-of", "json" }
                        .Concat(Input(item)).Concat(new[] { "-i", item.Url }), null, timeout.Token).ConfigureAwait(false);
                    return result.Code == 0 ? ReadProbe(result.Output, item) : null;
                }
                catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); return null; }
                catch (ArgumentException) { return null; }
                catch (InvalidOperationException) { return null; }
            }
        }

        internal static Video ReadProbe(string output, MediaLink link)
        {
            object parsed = Json.Parse(output);
            var streams = Json.Array(parsed, "streams").Select(ReadStream).ToArray();
            var picture = streams.Where(item => item.Type == "video" && !item.AttachedPicture)
                .OrderByDescending(item => (long)item.Height * item.Width).ThenByDescending(item => item.FramesPerSecond).FirstOrDefault();
            if (picture == null) return null;
            double seconds = Number(Json.Get(parsed, "format"), "duration");
            if (seconds <= 0)
                seconds = Json.Array(parsed, "streams").Where(item => Integer(item, "index") == picture.Index)
                    .Select(item => Number(item, "duration")).FirstOrDefault();
            if (seconds <= 0 || seconds > 24 * 60 * 60) return null;

            var programs = Json.Array(parsed, "programs")
                .Select(item => Json.Array(item, "streams").Select(ReadStream).ToArray())
                .Where(items => items.Any(item => item.Index == picture.Index)).ToArray();
            var audio = programs.SelectMany(items => items).Where(item => item.Type == "audio").ToArray();
            if (audio.Length == 0) audio = streams.Where(item => item.Type == "audio").ToArray();
            var audioTracks = audio.GroupBy(item => item.Index).Select(group => group.First())
                .OrderByDescending(item => item.IsDefault).ToArray();
            return new Video
            {
                Link = link, Seconds = seconds, Picture = picture, Sound = audioTracks.FirstOrDefault(), AudioTracks = audioTracks,
                Text = (programs.FirstOrDefault() ?? streams).Where(item => item.Type == "subtitle" && TextCodecs.Contains(item.Codec)).ToArray()
            };
        }

        private static StreamInfo ReadStream(object item)
        {
            var disposition = Json.Get(item, "disposition");
            var tags = Json.Get(item, "tags");
            string type = Json.Str(item, "codec_type");
            var fps = Json.Str(item, "r_frame_rate").Split('/');
            int numerator, denominator;
            return new StreamInfo {
                Index = Integer(item, "index"), Width = Integer(item, "width"), Height = Integer(item, "height"),
                FramesPerSecond = fps.Length == 2 && int.TryParse(fps[0], out numerator) && int.TryParse(fps[1], out denominator) && denominator > 0 ? numerator / denominator : 0,
                Type = type, Codec = Json.Str(item, "codec_name"),
                Language = type == "audio" ? AudioLanguage(tags) : Json.Str(tags, "language"),
                AttachedPicture = Integer(disposition, "attached_pic") == 1, IsDefault = Integer(disposition, "default") == 1
            };
        }

        private static string AudioLanguage(object tags)
        {
            string language = Json.Str(tags, "language").Trim().ToLowerInvariant();
            switch (language.Split('-', '_')[0])
            {
                case "ja": case "jp": case "jpn": return "jpn";
                case "en": case "eng": return "eng";
                case "tr": case "tur": return "tur";
            }
            if (language != "" && language != "und" && language != "mul") return language;

            string name = string.Join(" ", new[] { Json.Str(tags, "title"), Json.Str(tags, "handler_name"), Json.Str(tags, "comment") });
            if (Regex.IsMatch(name, @"\b(jpn|ja|japanese|japonca)\b|日本語", RegexOptions.IgnoreCase)) return "jpn";
            if (Regex.IsMatch(name, @"\b(eng|en|english|ingilizce|İngilizce)\b", RegexOptions.IgnoreCase)) return "eng";
            if (Regex.IsMatch(name, @"\b(tur|tr|turkish|türkçe)\b", RegexOptions.IgnoreCase)) return "tur";
            return language == "mul" ? "und" : language;
        }

        private static double Number(object item, string key)
        {
            double value;
            return double.TryParse(Json.Str(item, key), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                !double.IsInfinity(value) && !double.IsNaN(value) ? value : 0;
        }

        private static int Integer(object item, string key)
        {
            int value;
            return int.TryParse(Json.Str(item, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private IEnumerable<string> YouTubeArguments()
        {
            string runtime = YouTube.RuntimeArgument();
            if (!File.Exists(YouTube.Downloader) || runtime == null)
                throw new InvalidOperationException("YouTube için önce Kurulum.bat dosyasını çalıştır.");

            return new[]
            {
                "--ignore-config", "--no-plugin-dirs", "--no-playlist", "--match-filters", "!is_live",
                "--no-js-runtimes", "--js-runtimes", runtime, "--ffmpeg-location", Path.GetDirectoryName(ffmpeg),
                "--socket-timeout", "20"
            };
        }

        internal async Task<YouTubeFormat[]> FindYouTubeFormats(string address, CancellationToken token)
        {
            var result = await Run(YouTube.Downloader, YouTubeArguments().Concat(new[]
            {
                "--dump-single-json", "--format", "bv+ba/b", "--", address
            }), null, token).ConfigureAwait(false);
            if (result.Code != 0 || string.IsNullOrWhiteSpace(result.Output))
                throw YouTubeError(result, "YouTube kaynakları alınamadı. Video bağlantısını kontrol edip tekrar tara.");

            return ReadYouTubeFormats(Json.Parse(result.Output));
        }

        internal static YouTubeFormat[] ReadYouTubeFormats(object metadata)
        {
            var formats = Json.Array(metadata, "formats")
                .Where(format => !object.Equals(Json.Get(format, "has_drm"), true)
                    && Regex.IsMatch(Json.Str(format, "format_id"), @"\A[A-Za-z0-9_-]+\z"))
                .ToArray();
            bool hasSeparateAudio = formats.Any(format => !HasYouTubeCodec(format, "vcodec") && HasYouTubeCodec(format, "acodec"));

            // yt-dlp sorts formats from worst to best. Take its preferred format for each quality.
            return formats.Reverse()
                .Where(format => HasYouTubeCodec(format, "vcodec"))
                .Select(format => new YouTubeFormat
                {
                    Id = Json.Str(format, "format_id"),
                    Resolution = Math.Min(Integer(format, "width"), Integer(format, "height")),
                    FramesPerSecond = (int)Math.Round(Number(format, "fps")),
                    HasAudio = HasYouTubeCodec(format, "acodec")
                })
                .Where(format => format.Resolution > 0 && (format.HasAudio || hasSeparateAudio))
                .GroupBy(format => new { format.Resolution, format.FramesPerSecond })
                .Select(group => group.First())
                .OrderByDescending(format => format.Resolution).ThenByDescending(format => format.FramesPerSecond)
                .ToArray();
        }

        private static bool HasYouTubeCodec(object format, string stream)
        {
            string codec = Json.Str(format, stream);
            return codec.Length > 0 && codec != "none";
        }

        internal async Task<DownloadResult> DownloadYouTube(string address, YouTubeFormat format, string folder, string title, IProgress<int> progress, CancellationToken token)
        {
            var arguments = YouTubeArguments();

            Directory.CreateDirectory(folder);
            string scratch = Path.Combine(folder, ".videodownloader-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                string videoTitle = "Video";
                int reported = 0;
                var result = await Run(YouTube.Downloader, arguments.Concat(new[]
                {
                    "--format", format.Selector, "--merge-output-format", "mkv", "--remux-video", "mkv",
                    "--abort-on-unavailable-fragments",
                    "--newline", "--progress", "--progress-template", "download:PROGRESS:%(progress._percent_str)s",
                    "--print", "after_move:TITLE:%(title)s", "--paths", "home:" + scratch, "--output", "video.%(ext)s",
                    "--", address
                }), line =>
                {
                    if (line.StartsWith("TITLE:", StringComparison.Ordinal))
                        videoTitle = line.Substring(6);
                    if (!line.StartsWith("PROGRESS:", StringComparison.Ordinal)) return;
                    double percent;
                    if (double.TryParse(line.Substring(9).Trim().TrimEnd('%'), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out percent) && percent >= 0 && percent <= 100)
                    {
                        reported = Math.Max(reported, Math.Min(99, (int)percent));
                        progress.Report(reported);
                    }
                }, token).ConfigureAwait(false);

                string temporaryVideo = Path.Combine(scratch, "video.mkv");
                if (result.Code != 0 || !File.Exists(temporaryVideo))
                    throw YouTubeError(result, "YouTube videosu indirilemedi. Kaynakları yeniden tara.");

                var check = await Run(ffprobe, new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", "-i", temporaryVideo },
                    null, token).ConfigureAwait(false);
                var actual = check.Code == 0 ? ReadProbe(check.Output, null) : null;
                if (actual == null || actual.Sound == null)
                    throw new InvalidOperationException("YouTube videosunun görüntü ve ses akışları doğrulanamadı.");

                token.ThrowIfCancellationRequested();
                string finalVideo = Path.Combine(folder, AvailableName(folder, string.IsNullOrWhiteSpace(title) ? videoTitle : title) + ".mkv");
                File.Move(temporaryVideo, finalVideo);
                return new DownloadResult { Path = finalVideo };
            }
            finally
            {
                try { Directory.Delete(scratch, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static InvalidOperationException YouTubeError(ProcessResult result, string fallback)
        {
            string detail = result.Error.Split('\n').Select(line => line.Trim())
                .LastOrDefault(line => line.StartsWith("ERROR:", StringComparison.Ordinal));
            return new InvalidOperationException(detail == null
                ? fallback
                : "YouTube: " + new string(detail.Substring(6).Trim().Take(250).ToArray()));
        }

        internal async Task<DownloadResult> Download(Video video, MediaLink[] links, string folder, string title, IProgress<int> progress, CancellationToken token)
        {
            Directory.CreateDirectory(folder);
            string scratch = Path.Combine(folder, ".videodownloader-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                var subtitles = new List<Tuple<string, string>>();
                var tracks = links.Where(item => item.Subtitle).OrderByDescending(item => Language(item) == "tur")
                    .ThenByDescending(item => !string.IsNullOrWhiteSpace(item.Language)).Take(12);
                foreach (var track in tracks)
                {
                    token.ThrowIfCancellationRequested();
                    string sub = await SaveSubtitle(track, scratch, subtitles.Count, token).ConfigureAwait(false);
                    if (sub != null) subtitles.Add(Tuple.Create(sub, Language(track)));
                }

                string temporaryVideo = Path.Combine(scratch, "video.mkv");
                var downloaded = await Mux(video, subtitles, temporaryVideo, progress, true, token).ConfigureAwait(false);
                if (downloaded == null && (video.Text.Length > 0 || subtitles.Count > 0))
                {
                    if (File.Exists(temporaryVideo)) File.Delete(temporaryVideo);
                    downloaded = await Mux(video, subtitles, temporaryVideo, progress, false, token).ConfigureAwait(false);
                }
                if (downloaded == null)
                    throw new InvalidOperationException("Video tamamlanamadı. Oynatıcıyı yeniden açıp kaynağı tekrar tarayın veya listeden başka bir kaynak seçin.");

                token.ThrowIfCancellationRequested();
                string basename = AvailableName(folder, title);
                string finalVideo = Path.Combine(folder, basename + ".mkv");
                var saved = new List<string>();
                try
                {
                    foreach (var subtitle in subtitles)
                    {
                        string extension = Path.GetExtension(subtitle.Item1);
                        string path = Path.Combine(folder, basename + "." + subtitle.Item2 + extension);
                        int index = 2;
                        while (File.Exists(path))
                            path = Path.Combine(folder, basename + "." + subtitle.Item2 + "." + index++ + extension);
                        File.Move(subtitle.Item1, path);
                        saved.Add(path);
                    }
                    File.Move(temporaryVideo, finalVideo);
                }
                catch
                {
                    foreach (string path in saved) File.Delete(path);
                    throw;
                }

                return new DownloadResult { Path = finalVideo, Embedded = downloaded.Text.Length, Separate = subtitles.Count };
            }
            finally
            {
                try { Directory.Delete(scratch, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private async Task<Video> Mux(Video video, List<Tuple<string, string>> subtitles, string destination, IProgress<int> progress, bool includeText, CancellationToken token)
        {
            var arguments = new List<string> { "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-progress", "pipe:1", "-nostats" };
            arguments.AddRange(Input(video.Link));
            arguments.AddRange(new[] { "-i", video.Link.Url });
            var embedded = includeText ? video.Text : new StreamInfo[0];
            var external = includeText ? subtitles.Where(item => !item.Item1.EndsWith(".ttml", StringComparison.OrdinalIgnoreCase)).ToArray() : new Tuple<string, string>[0];
            foreach (var item in external) arguments.AddRange(new[] { "-i", item.Item1 });
            arguments.AddRange(new[] { "-map", "0:" + video.Picture.Index });
            if (video.Sound != null) arguments.AddRange(new[] { "-map", "0:" + video.Sound.Index });
            foreach (var stream in embedded) arguments.AddRange(new[] { "-map", "0:" + stream.Index });
            for (int i = 0; i < external.Length; i++) arguments.AddRange(new[] { "-map", (i + 1) + ":s:0" });
            arguments.AddRange(new[] { "-c:v", "copy", "-c:a", "copy" });
            if (video.Sound != null && video.Sound.IsJapanese)
                arguments.AddRange(new[] { "-metadata:s:a:0", "language=jpn", "-disposition:a:0", "+default" });
            if (embedded.Length + external.Length > 0)
            {
                arguments.AddRange(new[] { "-c:s", "srt" });
                int index = embedded.Length;
                foreach (var item in external)
                    arguments.AddRange(new[] { "-metadata:s:s:" + index++, "language=" + item.Item2 });
            }
            arguments.Add(destination);

            var result = await Run(ffmpeg, arguments, line =>
            {
                long microseconds;
                if (line.StartsWith("out_time_us=") && long.TryParse(line.Substring(12), out microseconds))
                    progress.Report((int)Math.Max(0, Math.Min(99, microseconds / (video.Seconds * 10000))));
            }, token).ConfigureAwait(false);
            if (result.Code != 0 || !File.Exists(destination)) return null;

            var check = await Run(ffprobe, new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", "-i", destination }, null, token).ConfigureAwait(false);
            if (check.Code != 0) return null;
            var actual = ReadProbe(check.Output, null);
            return actual != null && actual.Seconds >= Math.Max(MinimumSeconds, video.Seconds * 0.90) &&
                (video.Sound == null || (actual.Sound != null && (!video.Sound.IsJapanese || actual.Sound.IsJapanese))) ? actual : null;
        }

        private static async Task<string> SaveSubtitle(MediaLink item, string scratch, int index, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, item.Url))
                    {
                        foreach (var header in item.Headers)
                            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        using (var response = await SubtitleClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 4 * 1024 * 1024) return null;
                            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var memory = new MemoryStream())
                            {
                                var buffer = new byte[8192];
                                int read;
                                while ((read = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
                                {
                                    if (memory.Length + read > 4 * 1024 * 1024) return null;
                                    memory.Write(buffer, 0, read);
                                }
                                byte[] bytes = memory.ToArray();
                                string content;
                                using (var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true))
                                    content = reader.ReadToEnd().TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
                                string format = SubtitleFormat(content);
                                if (format == null) return null;
                                string path = Path.Combine(scratch, "track-" + index + "." + format);
                                File.WriteAllText(path, content, new UTF8Encoding(false));
                                return path;
                            }
                        }
                    }
                }
                catch (HttpRequestException) { return null; }
                catch (IOException) { return null; }
                catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); return null; }
            }
        }

        internal static string SubtitleFormat(string value)
        {
            if (value.StartsWith("WEBVTT", StringComparison.Ordinal) && value.Contains("-->")) return "vtt";
            if (Regex.IsMatch(value, @"(?m)^\s*\d{2}:\d{2}:\d{2}[,.]\d{3}\s+-->\s+\d{2}:\d{2}:\d{2}[,.]\d{3}")) return "srt";
            if (value.IndexOf("[Script Info]", StringComparison.OrdinalIgnoreCase) >= 0 && value.IndexOf("Dialogue:", StringComparison.OrdinalIgnoreCase) >= 0) return "ass";
            if (Regex.IsMatch(value, @"<(?:\w+:)?tt(?:\s|>)") && Regex.IsMatch(value, @"<(?:\w+:)?p(?:\s|>)")) return "ttml";
            return null;
        }

        private static string Language(MediaLink item)
        {
            string clue = (item.Language ?? "") + " " + (item.Label ?? "") + " " + Uri.UnescapeDataString(new Uri(item.Url).AbsolutePath);
            if (Regex.IsMatch(clue, @"\b(türkçe|turkish|tur|tr|tr[-_]tr)\b", RegexOptions.IgnoreCase)) return "tur";
            if (Regex.IsMatch(clue, @"\b(english|eng|en)\b", RegexOptions.IgnoreCase)) return "eng";
            string language = (item.Language ?? "").Split('-')[0].ToLowerInvariant();
            return Regex.IsMatch(language, @"^[a-z]{2,3}$") ? language : "und";
        }

        private static string AvailableName(string folder, string name)
        {
            foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
            name = new string(name.Where(ch => !char.IsControl(ch)).Take(105).ToArray()).Trim(' ', '.');
            if (name == "") name = "Video";
            if (Regex.IsMatch(name.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", RegexOptions.IgnoreCase)) name = "_" + name;
            string candidate = name;
            int index = 2;
            while (File.Exists(Path.Combine(folder, candidate + ".mkv")) ||
                Directory.EnumerateFiles(folder).Any(file => Path.GetFileName(file).StartsWith(candidate + ".", StringComparison.OrdinalIgnoreCase)))
                candidate = name + " (" + index++ + ")";
            return candidate;
        }

        private static IEnumerable<string> Input(MediaLink item)
        {
            yield return "-rw_timeout"; yield return "15000000";
            yield return "-protocol_whitelist"; yield return "http,https,tcp,tls,crypto,data";
            if (item.Headers.Count > 0)
            {
                yield return "-headers";
                yield return string.Concat(item.Headers.Select(pair => pair.Key + ": " + pair.Value + "\r\n"));
            }
        }

        private sealed class ProcessResult
        {
            internal int Code;
            internal string Output;
            internal string Error;
        }

        private static async Task<ProcessResult> Run(string executable, IEnumerable<string> arguments, Action<string> output, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo(executable, string.Join(" ", arguments.Select(Windows.Quote)))
                {
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    CreateNoWindow = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8
                };
                process.Start();
                using (token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }))
                {
                    var stdout = new StringBuilder();
                    var drain = process.StandardError.ReadToEndAsync();
                    string line;
                    while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        if (output == null) stdout.AppendLine(line);
                        else output(line);
                    }
                    string error = await drain.ConfigureAwait(false);
                    await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return new ProcessResult { Code = process.ExitCode, Output = stdout.ToString(), Error = error };
                }
            }
        }
    }
}
