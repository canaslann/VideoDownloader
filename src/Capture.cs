using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace VideoDownloader
{
    internal static class Json
    {
        internal static object Parse(string value) { return new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.DeserializeObject(value); }
        internal static string Encode(object value) { return new JavaScriptSerializer().Serialize(value); }
        internal static IDictionary<string, object> Map(object value) { return value as IDictionary<string, object>; }
        internal static object Get(object value, string key)
        {
            object result;
            var map = Map(value);
            return map != null && map.TryGetValue(key, out result) ? result : null;
        }
        internal static string Str(object value, string key) { return Convert.ToString(Get(value, key), CultureInfo.InvariantCulture) ?? ""; }
        internal static object[] Array(object value, string key) { return Get(value, key) as object[] ?? new object[0]; }
    }

    internal sealed class MediaLink
    {
        internal string Url, Kind, Language, Label;
        internal Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal bool Subtitle { get { return Kind == "VTT" || Kind == "SRT" || Kind == "ASS" || Kind == "TTML"; } }

        internal static bool IsWeb(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http") && string.IsNullOrEmpty(uri.UserInfo);
        }

        internal static string Identify(string url, string mime)
        {
            if (!IsWeb(url)) return null;
            string path = new Uri(url).AbsolutePath.ToLowerInvariant();
            mime = (mime ?? "").Split(';')[0].Trim().ToLowerInvariant();
            if (path.EndsWith(".vtt") || mime == "text/vtt") return "VTT";
            if (path.EndsWith(".srt") || mime == "application/x-subrip") return "SRT";
            if (path.EndsWith(".ass") || path.EndsWith(".ssa") || mime == "text/x-ass" || mime == "text/x-ssa") return "ASS";
            if (path.EndsWith(".ttml") || mime == "application/ttml+xml") return "TTML";
            if (path.EndsWith(".m3u8") || mime.Contains("mpegurl")) return "HLS";
            if (path.EndsWith(".mpd") || mime == "application/dash+xml") return "DASH";
            if (path.EndsWith(".ts") || path.EndsWith(".m4s") || path.EndsWith(".cmfv")) return null;
            if (path.EndsWith(".mp4") || path.EndsWith(".webm") || path.EndsWith(".mkv") || mime == "video/mp4" || mime == "application/mp4" || mime == "video/webm" || mime == "video/x-matroska") return "Video";
            return null;
        }

        internal static Dictionary<string, string> PublicHeaders(object headerObject)
        {
            var selected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var source = Json.Map(headerObject);
            if (source == null) return selected;
            foreach (string name in new[] { "Referer", "Origin", "User-Agent" })
            {
                foreach (var entry in source)
                {
                    var value = entry.Value as string;
                    if (entry.Key.Equals(name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value) && value.Length <= 4000 && value.All(ch => ch >= ' ' && ch != 127))
                    {
                        selected[name] = value;
                        break;
                    }
                }
            }
            return selected;
        }
    }

    internal sealed class Capture : IDisposable
    {
        private const string InspectTracks = @"(() => {
          const found = [];
          for (const video of document.querySelectorAll('video')) {
            if (video.currentSrc) found.push({url: video.currentSrc});
            for (const item of video.querySelectorAll('source[src],track[src]')) {
              if (item.tagName === 'SOURCE') found.push({url: item.src, mime: item.type});
              else if (item.kind === 'subtitles' || item.kind === 'captions')
                found.push({url: item.src, lang: item.srclang, label: item.label, track: true});
            }
          }
          return {items: found, origin: location.origin};
        })()";

        private readonly string profile = Path.Combine(Path.GetTempPath(), "VideoDownloader-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private readonly SemaphoreSlim sending = new SemaphoreSlim(1);
        private readonly object gate = new object();
        private readonly Dictionary<int, TaskCompletionSource<object>> pending = new Dictionary<int, TaskCompletionSource<object>>();
        private readonly Dictionary<string, Dictionary<string, string>> requestHeaders = new Dictionary<string, Dictionary<string, string>>();
        private readonly Dictionary<string, MediaLink> links = new Dictionary<string, MediaLink>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<int>> contexts = new Dictionary<string, HashSet<int>>();
        private Windows.BrowserJob browser;
        private int nextId;
        private int disposed;

        internal event Action<int, int> Changed;

        internal async Task StartAsync(string url, bool headless = false)
        {
            Directory.CreateDirectory(profile);
            string flags = "--remote-debugging-port=0 --user-data-dir=" + Windows.Quote(profile) +
                " --no-first-run --no-default-browser-check --disable-background-mode --disable-extensions --disable-sync" +
                (headless ? " --headless=new" : "") + " --new-window about:blank";
            browser = new Windows.BrowserJob(Windows.BrowserPath(), flags);
            var endpoint = await WaitForBrowser().ConfigureAwait(false);
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(10));
                await socket.ConnectAsync(endpoint, connect.Token).ConfigureAwait(false);
            }
            Task loop = ReceiveLoop();
            await EnableAsync("").ConfigureAwait(false);
            await Call("Page.navigate", new { url = url }, "").ConfigureAwait(false);
            GC.KeepAlive(loop);
        }

        private async Task<Uri> WaitForBrowser()
        {
            string portFile = Path.Combine(profile, "DevToolsActivePort");
            using (var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) })
            {
                for (int attempt = 0; attempt < 50; attempt++)
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    try
                    {
                        int port;
                        if (File.Exists(portFile) && int.TryParse(File.ReadAllLines(portFile).FirstOrDefault(), out port))
                        {
                            var tabs = Json.Parse(await client.GetStringAsync("http://127.0.0.1:" + port + "/json/list").ConfigureAwait(false)) as object[];
                            var tab = tabs == null ? null : tabs.Where(item => Json.Str(item, "type") == "page")
                                .OrderByDescending(item => Json.Str(item, "url") == "about:blank").FirstOrDefault();
                            if (tab != null)
                            {
                                var uri = new Uri(Json.Str(tab, "webSocketDebuggerUrl"));
                                if (uri.IsLoopback && uri.Port == port && uri.Scheme == "ws") return uri;
                            }
                        }
                    }
                    catch (IOException) { }
                    catch (HttpRequestException) { }
                    catch (TaskCanceledException) { }
                    await Task.Delay(240, lifetime.Token).ConfigureAwait(false);
                }
            }
            throw new InvalidOperationException("Tarayıcı bağlantısı kurulamadı.");
        }

        private async Task EnableAsync(string session)
        {
            await Call("Network.enable", null, session).ConfigureAwait(false);
            await Call("Runtime.enable", null, session).ConfigureAwait(false);
            await Call("Target.setAutoAttach", new
            {
                autoAttach = true, waitForDebuggerOnStart = true, flatten = true,
                filter = new[] { new { type = "iframe" } }
            }, session).ConfigureAwait(false);
        }

        private async void EnableChild(string session)
        {
            try { await EnableAsync(session).ConfigureAwait(false); }
            catch { }
            try { await Call("Runtime.runIfWaitingForDebugger", null, session).ConfigureAwait(false); }
            catch { }
        }

        private async Task<object> Call(string method, object parameters, string session)
        {
            int id = Interlocked.Increment(ref nextId);
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var message = new Dictionary<string, object> { { "id", id }, { "method", method } };
            if (parameters != null) message["params"] = parameters;
            if (session != "") message["sessionId"] = session;
            byte[] bytes = Encoding.UTF8.GetBytes(Json.Encode(message));
            lock (gate) pending[id] = completion;
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(6));
                    await sending.WaitAsync(timeout.Token).ConfigureAwait(false);
                    try { await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false); }
                    finally { sending.Release(); }
                    using (timeout.Token.Register(() => completion.TrySetCanceled()))
                        return await completion.Task.ConfigureAwait(false);
                }
            }
            finally { lock (gate) pending.Remove(id); }
        }

        private async Task ReceiveLoop()
        {
            var buffer = new byte[16 * 1024];
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    using (var message = new MemoryStream())
                    {
                        WebSocketReceiveResult received;
                        do
                        {
                            received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), lifetime.Token).ConfigureAwait(false);
                            if (received.MessageType == WebSocketMessageType.Close) return;
                            message.Write(buffer, 0, received.Count);
                            if (message.Length > 8 * 1024 * 1024) throw new InvalidOperationException();
                        } while (!received.EndOfMessage);
                        try { Handle(Json.Parse(Encoding.UTF8.GetString(message.ToArray()))); }
                        catch (ArgumentException) { }
                        catch (InvalidOperationException) { }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void Handle(object message)
        {
            object id = Json.Get(message, "id");
            if (id is int)
            {
                TaskCompletionSource<object> completion;
                lock (gate) pending.TryGetValue((int)id, out completion);
                if (completion == null) return;
                if (Json.Get(message, "error") != null)
                    completion.TrySetException(new InvalidOperationException("Tarayıcı ilgili işlemi kabul etmedi."));
                else
                    completion.TrySetResult(Json.Get(message, "result"));
                return;
            }

            string session = Json.Str(message, "sessionId");
            object data = Json.Get(message, "params");
            string method = Json.Str(message, "method");
            string request = session + "/" + Json.Str(data, "requestId");
            switch (method)
            {
                case "Target.attachedToTarget": EnableChild(Json.Str(data, "sessionId")); break;
                case "Target.detachedFromTarget": lock (gate) contexts.Remove(Json.Str(data, "sessionId")); break;
                case "Runtime.executionContextsCleared": lock (gate) contexts.Remove(session); break;
                case "Runtime.executionContextDestroyed":
                    int destroyed;
                    if (int.TryParse(Json.Str(data, "executionContextId"), out destroyed))
                        lock (gate) { if (contexts.ContainsKey(session)) contexts[session].Remove(destroyed); }
                    break;
                case "Runtime.executionContextCreated":
                    object context = Json.Get(data, "context");
                    int contextId;
                    if (Json.Get(Json.Get(context, "auxData"), "isDefault") is bool &&
                        (bool)Json.Get(Json.Get(context, "auxData"), "isDefault") &&
                        int.TryParse(Json.Str(context, "id"), out contextId))
                    {
                        lock (gate)
                        {
                            if (!contexts.ContainsKey(session)) contexts[session] = new HashSet<int>();
                            contexts[session].Add(contextId);
                        }
                    }
                    break;
                case "Network.requestWillBeSent":
                    var headers = MediaLink.PublicHeaders(Json.Get(Json.Get(data, "request"), "headers"));
                    lock (gate) requestHeaders[request] = headers;
                    break;
                case "Network.responseReceived":
                    object response = Json.Get(data, "response");
                    int status;
                    if (!int.TryParse(Json.Str(response, "status"), out status) || status < 200 || status >= 300) break;
                    Dictionary<string, string> received;
                    lock (gate) requestHeaders.TryGetValue(request, out received);
                    var effective = MediaLink.PublicHeaders(Json.Get(response, "requestHeaders"));
                    if (received != null)
                        foreach (var header in received)
                            if (!effective.ContainsKey(header.Key)) effective[header.Key] = header.Value;
                    Add(Json.Str(response, "url"), Json.Str(response, "mimeType"), effective, "", "", false);
                    break;
                case "Network.loadingFinished":
                case "Network.loadingFailed": lock (gate) requestHeaders.Remove(request); break;
            }
        }

        private void Add(string url, string mime, Dictionary<string, string> headers, string language, string label, bool track)
        {
            string kind = MediaLink.Identify(url, mime);
            if (kind == null && track && MediaLink.IsWeb(url)) kind = "VTT";
            if (kind == null) return;
            int videoCount, subtitleCount;
            lock (gate)
            {
                MediaLink existing;
                if (!links.TryGetValue(url, out existing))
                {
                    if (links.Count >= 1000) return;
                    existing = new MediaLink { Url = url, Kind = kind };
                    links.Add(url, existing);
                }
                if (headers != null)
                    foreach (var header in headers)
                        if (!existing.Headers.ContainsKey(header.Key)) existing.Headers[header.Key] = header.Value;
                if (!string.IsNullOrWhiteSpace(language)) existing.Language = language;
                if (!string.IsNullOrWhiteSpace(label)) existing.Label = label;
                subtitleCount = links.Values.Count(item => item.Subtitle);
                videoCount = links.Count - subtitleCount;
            }
            var handler = Changed;
            if (handler != null) handler(videoCount, subtitleCount);
        }

        internal async Task<MediaLink[]> SnapshotAsync()
        {
            var tasks = new List<Task>();
            lock (gate)
                foreach (var session in contexts)
                    foreach (int contextId in session.Value)
                        tasks.Add(Inspect(session.Key, contextId));
            await Task.WhenAll(tasks).ConfigureAwait(false);
            lock (gate)
                return links.Values.Select(item => new MediaLink
                {
                    Url = item.Url, Kind = item.Kind, Language = item.Language, Label = item.Label,
                    Headers = new Dictionary<string, string>(item.Headers, StringComparer.OrdinalIgnoreCase)
                }).ToArray();
        }

        private async Task Inspect(string session, int contextId)
        {
            try
            {
                object result = await Call("Runtime.evaluate", new { expression = InspectTracks, contextId = contextId, returnByValue = true, throwOnSideEffect = false }, session).ConfigureAwait(false);
                var value = Json.Get(Json.Get(result, "result"), "value");
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string origin = Json.Str(value, "origin");
                if (MediaLink.IsWeb(origin)) headers["Referer"] = origin + "/";
                foreach (var item in Json.Array(value, "items"))
                    Add(Json.Str(item, "url"), Json.Str(item, "mime"), headers, Json.Str(item, "lang"), Json.Str(item, "label"), Json.Get(item, "track") != null);
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lifetime.Cancel();
            socket.Dispose();
            if (browser != null) browser.Dispose();
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try { if (Directory.Exists(profile)) Directory.Delete(profile, true); return; }
                catch (IOException) { Thread.Sleep(90); }
                catch (UnauthorizedAccessException) { Thread.Sleep(90); }
            }
        }
    }
}
