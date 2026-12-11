using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YtmLyrics.Interop;
using YtmLyrics.Models;

namespace YtmLyrics.Services
{
    public class OverlayUpdateRequest
    {
        public bool? visible { get; set; }
        public bool? clickThrough { get; set; }
        public double? fontSize { get; set; }
        public double? opacity { get; set; }
        public bool? showNextLine { get; set; }
        public bool? resetPosition { get; set; }
    }

    public class ControlRequest
    {
        public string action { get; set; }
        public double value { get; set; }
    }

    public class SelectLyricsRequest
    {
        public int lrcLibId { get; set; }
        public string customLrc { get; set; }
        public string title { get; set; }
        public string artist { get; set; }
    }

    public class OffsetRequest
    {
        public int offsetMs { get; set; }
        public bool relative { get; set; }
    }

    public class AutoMixUpdateRequest
    {
        public bool? enabled { get; set; }
        public string style { get; set; }
        public double? fadeSeconds { get; set; }
        public bool? trimSilence { get; set; }
        public bool? tempoBend { get; set; }
    }

    public class ModuleUpdateRequest
    {
        public bool? edgeLighting { get; set; }
        public bool? kineticClock { get; set; }
        public bool? autoMix { get; set; }
        public bool? liteMode { get; set; }
    }

    public class WebServerService : IDisposable
    {
        private readonly SyncCoordinator _coordinator;
        private readonly LyricsService _lyricsService;
        private readonly string _webRoot;
        private readonly int _port;
        private class SseClient
        {
            public StreamWriter Writer;
            public readonly object WriteLock = new object();
        }

        private HttpListener _listener;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        private readonly List<SseClient> _sseClients = new List<SseClient>();
        private readonly object _sseLock = new object();
        private readonly AudioMeterService _audioMeter = new AudioMeterService();

        public WebServerService(SyncCoordinator coordinator, LyricsService lyricsService, string webRoot, int port)
        {
            _coordinator = coordinator;
            _lyricsService = lyricsService;
            _webRoot = webRoot;
            _port = port;
            _coordinator.StateChanged += OnCoordinatorStateChanged;
        }

        public void Start()
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add("http://127.0.0.1:" + _port + "/");
            _listener.Prefixes.Add("http://localhost:" + _port + "/");
            try
            {
                _listener.Start();
            }
            catch
            {
                try { _listener.Close(); } catch { }
                _listener = new HttpListener();
                _listener.Prefixes.Add("http://127.0.0.1:" + _port + "/");
                _listener.Start();
            }

            Task.Run(() => AcceptLoopAsync(_cts.Token));
            Task.Run(() => AudioMeterLoopAsync(_cts.Token));
        }

        private async Task AudioMeterLoopAsync(CancellationToken ct)
        {
            bool wasActive = false;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    int clientCount;
                    lock (_sseLock) { clientCount = _sseClients.Count; }

                    if (clientCount > 0)
                    {
                        AudioMeterSample s = _audioMeter.Sample();
                        bool isActive = s.Energy > 0.008f || s.Beat > 0.01f;
                        if (isActive || wasActive)
                        {
                            string json = string.Format(
                                CultureInfo.InvariantCulture,
                                "{{\"l\":{0:F3},\"r\":{1:F3},\"e\":{2:F3},\"b\":{3:F3}}}",
                                s.Left, s.Right, s.Energy, s.Beat);
                            BroadcastSse("meter", json);
                            wasActive = isActive;
                        }
                    }
                }
                catch { }

                try { await Task.Delay(33, ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void OnCoordinatorStateChanged(SnapshotPayload snapshot)
        {
            BroadcastSse("state", _json.Serialize(snapshot));
        }

        private void BroadcastSse(string eventName, string jsonData)
        {
            string frame = "event: " + eventName + "\ndata: " + jsonData + "\n\n";
            List<SseClient> snapshot;
            lock (_sseLock)
            {
                if (_sseClients.Count == 0) return;
                snapshot = new List<SseClient>(_sseClients);
            }

            List<SseClient> dead = null;
            foreach (SseClient client in snapshot)
            {
                try
                {
                    lock (client.WriteLock)
                    {
                        client.Writer.Write(frame);
                        client.Writer.Flush();
                    }
                }
                catch
                {
                    if (dead == null) dead = new List<SseClient>();
                    dead.Add(client);
                }
            }
            if (dead != null)
            {
                lock (_sseLock)
                {
                    foreach (SseClient c in dead)
                    {
                        _sseClients.Remove(c);
                        try { c.Writer.Dispose(); } catch { }
                    }
                }
            }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener.IsListening)
            {
                try
                {
                    HttpListenerContext ctx = await _listener.GetContextAsync();
                    Task unused = Task.Run(() => HandleRequestAsync(ctx));
                }
                catch
                {
                    if (ct.IsCancellationRequested) break;
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext ctx)
        {
            HttpListenerRequest req = ctx.Request;
            HttpListenerResponse res = ctx.Response;

            if (!IsAllowedHost(req))
            {
                res.StatusCode = 403;
                res.Close();
                return;
            }

            string origin = req.Headers["Origin"];
            if (!string.IsNullOrEmpty(origin) && !IsAllowedOrigin(origin))
            {
                res.StatusCode = 403;
                res.Close();
                return;
            }

            AddCorsHeaders(res, origin);

            if (string.Equals(req.HttpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                res.StatusCode = 204;
                res.Close();
                return;
            }

            string path = (req.Url.AbsolutePath ?? "/").ToLowerInvariant();
            try
            {
                if (path == "/api/events")
                {
                    await HandleSseAsync(res);
                    return;
                }
                if (path == "/api/state" && req.HttpMethod == "GET")
                {
                    WriteJson(res, _coordinator.GetSnapshot());
                    return;
                }
                if (path == "/api/ext/state" && req.HttpMethod == "POST")
                {
                    string body = await ReadBodyAsync(req);
                    ExtensionStatePayload payload = _json.Deserialize<ExtensionStatePayload>(body);
                    List<PlaybackCommand> cmds = _coordinator.IngestExtensionState(payload);
                    WriteJson(res, new { ok = true, commands = cmds });
                    return;
                }
                if (path == "/api/ext/commands" && req.HttpMethod == "GET")
                {
                    WriteJson(res, new { commands = _coordinator.PopExtensionCommands() });
                    return;
                }
                if (path == "/api/control" && req.HttpMethod == "POST")
                {
                    string body = await ReadBodyAsync(req);
                    ControlRequest ctrl = _json.Deserialize<ControlRequest>(body);
                    bool ok = ctrl != null && await _coordinator.SendControlAsync(ctrl.action, ctrl.value);
                    WriteJson(res, new { ok = ok });
                    return;
                }
                if (path == "/api/lyrics/search" && req.HttpMethod == "GET")
                {
                    string q = req.QueryString["q"] ?? string.Empty;
                    List<LyricsSearchCandidate> results = await _lyricsService.SearchAsync(q, CancellationToken.None);
                    WriteJson(res, new { results = results });
                    return;
                }
                if (path == "/api/lyrics/select" && req.HttpMethod == "POST")
                {
                    string body = await ReadBodyAsync(req);
                    SelectLyricsRequest sel = _json.Deserialize<SelectLyricsRequest>(body);
                    LyricsDocument doc = sel != null
                        ? await _coordinator.SelectLyricsAsync(sel.lrcLibId, sel.customLrc, sel.title, sel.artist)
                        : null;
                    WriteJson(res, new { ok = doc != null, lyrics = doc });
                    return;
                }
                if (path == "/api/lyrics/offset" && req.HttpMethod == "POST")
                {
                    string body = await ReadBodyAsync(req);
                    OffsetRequest off = _json.Deserialize<OffsetRequest>(body);
                    LyricsDocument doc = off != null ? _coordinator.UpdateOffset(off.offsetMs, off.relative) : null;
                    WriteJson(res, new { ok = doc != null, offsetMs = doc != null ? doc.OffsetMs : 0 });
                    return;
                }
                if (path == "/api/lyrics/snap" && req.HttpMethod == "POST")
                {
                    LyricsDocument doc = _coordinator.SnapFirstLineToNow();
                    WriteJson(res, new { ok = doc != null, offsetMs = doc != null ? doc.OffsetMs : 0 });
                    return;
                }
                if (path == "/api/lyrics/refresh" && req.HttpMethod == "POST")
                {
                    await _coordinator.RefreshLyricsAsync();
                    WriteJson(res, new { ok = true });
                    return;
                }
                if (path == "/api/overlay" && req.HttpMethod == "GET")
                {
                    WriteJson(res, _coordinator.Settings.Settings.Overlay);
                    return;
                }
                if (path == "/api/overlay" && req.HttpMethod == "POST")
                {
                    string body = await ReadBodyAsync(req);
                    OverlayUpdateRequest upd = _json.Deserialize<OverlayUpdateRequest>(body);
                    _coordinator.UpdateOverlaySettings(o =>
                    {
                        if (upd.visible.HasValue) o.Visible = upd.visible.Value;
                        if (upd.clickThrough.HasValue) o.ClickThrough = upd.clickThrough.Value;
                        if (upd.fontSize.HasValue) o.FontSize = Math.Max(14, Math.Min(36, upd.fontSize.Value));
                        if (upd.opacity.HasValue) o.Opacity = Math.Max(0.25, Math.Min(1.0, upd.opacity.Value));
                        if (upd.showNextLine.HasValue) o.ShowNextLine = upd.showNextLine.Value;
                        if (upd.resetPosition.HasValue && upd.resetPosition.Value)
                        {
                            o.Left = -1;
                            o.Top = -1;
                        }
                    });
                    WriteJson(res, new { ok = true, overlay = _coordinator.Settings.Settings.Overlay });
                    return;
                }
                if (path == "/api/app/open" && req.HttpMethod == "POST")
                {
                    _coordinator.RequestOpenFullApp();
                    WriteJson(res, new { ok = true });
                    return;
                }
                if (path == "/api/modules")
                {
                    if (req.HttpMethod == "POST")
                    {
                        string body = await ReadBodyAsync(req);
                        ModuleUpdateRequest upd = _json.Deserialize<ModuleUpdateRequest>(body);
                        if (upd != null)
                        {
                            _coordinator.UpdateModuleSettings(m =>
                            {
                                if (upd.edgeLighting.HasValue) m.EdgeLighting = upd.edgeLighting.Value;
                                if (upd.kineticClock.HasValue) m.KineticClock = upd.kineticClock.Value;
                                if (upd.autoMix.HasValue) m.AutoMix = upd.autoMix.Value;
                                if (upd.liteMode.HasValue) m.LiteMode = upd.liteMode.Value;
                            });
                        }
                    }
                    WriteJson(res, new { ok = true, modules = _coordinator.Settings.Settings.Modules });
                    return;
                }
                if (path == "/api/automix")
                {
                    if (req.HttpMethod == "POST")
                    {
                        string body = await ReadBodyAsync(req);
                        AutoMixUpdateRequest upd = _json.Deserialize<AutoMixUpdateRequest>(body);
                        if (upd != null)
                        {
                            _coordinator.UpdateAutoMixSettings(a =>
                            {
                                if (upd.enabled.HasValue) a.Enabled = upd.enabled.Value;
                                if (!string.IsNullOrWhiteSpace(upd.style)) a.Style = upd.style;
                                if (upd.fadeSeconds.HasValue) a.FadeSeconds = Math.Max(1.5, Math.Min(12.0, upd.fadeSeconds.Value));
                                if (upd.trimSilence.HasValue) a.TrimSilence = upd.trimSilence.Value;
                                if (upd.tempoBend.HasValue) a.TempoBend = upd.tempoBend.Value;
                            });
                        }
                    }
                    WriteJson(res, new { ok = true, autoMix = _coordinator.Settings.Settings.AutoMix });
                    return;
                }
                if (path == "/api/automix/mixnow" && req.HttpMethod == "POST")
                {
                    _coordinator.RequestMixNow();
                    WriteJson(res, new { ok = true });
                    return;
                }
                if (path == "/api/app/fullscreen")
                {
                    if (req.HttpMethod == "POST")
                    {
                        string body = await ReadBodyAsync(req);
                        bool? target = null;
                        if (!string.IsNullOrWhiteSpace(body))
                        {
                            Dictionary<string, object> dict = _json.Deserialize<Dictionary<string, object>>(body);
                            if (dict != null && dict.ContainsKey("fullscreen") && dict["fullscreen"] is bool)
                            {
                                target = (bool)dict["fullscreen"];
                            }
                        }
                        _coordinator.RequestFullscreen(target);
                    }
                    WriteJson(res, new { ok = true, fullscreen = _coordinator.IsFullscreen });
                    return;
                }

                // Serve static web files
                ServeStatic(req.Url.AbsolutePath, res);
            }
            catch (Exception ex)
            {
                try
                {
                    res.StatusCode = 500;
                    WriteJson(res, new { error = ex.Message });
                }
                catch { }
            }
        }

        private async Task HandleSseAsync(HttpListenerResponse res)
        {
            res.StatusCode = 200;
            res.ContentType = "text/event-stream; charset=utf-8";
            res.Headers["Cache-Control"] = "no-cache";
            res.Headers["Connection"] = "keep-alive";

            SseClient client = new SseClient
            {
                Writer = new StreamWriter(res.OutputStream, new UTF8Encoding(false))
            };
            try
            {
                string initial = _json.Serialize(_coordinator.GetSnapshot());
                lock (client.WriteLock)
                {
                    client.Writer.Write("event: state\ndata: " + initial + "\n\n");
                    client.Writer.Flush();
                }

                lock (_sseLock)
                {
                    _sseClients.Add(client);
                }

                // Keep connection alive with lightweight comments
                while (!_cts.IsCancellationRequested)
                {
                    await Task.Delay(15000, _cts.Token);
                    lock (_sseLock)
                    {
                        if (!_sseClients.Contains(client)) break;
                    }
                    lock (client.WriteLock)
                    {
                        client.Writer.Write(": ping\n\n");
                        client.Writer.Flush();
                    }
                }
            }
            catch { }
            finally
            {
                lock (_sseLock) { _sseClients.Remove(client); }
                try { client.Writer.Dispose(); } catch { }
            }
        }

        private void ServeStatic(string rawPath, HttpListenerResponse res)
        {
            string rel = (rawPath ?? "/").TrimStart('/');
            if (string.IsNullOrEmpty(rel)) rel = "index.html";
            rel = rel.Replace('/', Path.DirectorySeparatorChar);

            string rootFull = Path.GetFullPath(_webRoot);
            string rootPrefix = rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(rootFull, rel));
            if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            {
                res.StatusCode = 404;
                res.Close();
                return;
            }

            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            if (ext == ".html") res.ContentType = "text/html; charset=utf-8";
            else if (ext == ".css") res.ContentType = "text/css; charset=utf-8";
            else if (ext == ".js") res.ContentType = "application/javascript; charset=utf-8";
            else if (ext == ".svg") res.ContentType = "image/svg+xml";
            else if (ext == ".png") res.ContentType = "image/png";
            else if (ext == ".json") res.ContentType = "application/json; charset=utf-8";
            else res.ContentType = "application/octet-stream";

            res.Headers["Cache-Control"] = "no-store";
            byte[] bytes = File.ReadAllBytes(fullPath);
            res.ContentLength64 = bytes.Length;
            res.OutputStream.Write(bytes, 0, bytes.Length);
            res.Close();
        }

        private void WriteJson(HttpListenerResponse res, object obj)
        {
            string json = _json.Serialize(obj);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            res.ContentType = "application/json; charset=utf-8";
            res.Headers["Cache-Control"] = "no-store";
            res.ContentLength64 = bytes.Length;
            res.OutputStream.Write(bytes, 0, bytes.Length);
            res.Close();
        }

        private const int MaxBodyBytes = 1024 * 1024;

        private static async Task<string> ReadBodyAsync(HttpListenerRequest req)
        {
            if (req.ContentLength64 > MaxBodyBytes)
                throw new InvalidOperationException("Request body too large.");

            using (StreamReader reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
            {
                char[] buf = new char[4096];
                StringBuilder sb = new StringBuilder();
                int total = 0;
                int read;
                while ((read = await reader.ReadAsync(buf, 0, buf.Length)) > 0)
                {
                    total += read;
                    if (total > MaxBodyBytes)
                        throw new InvalidOperationException("Request body too large.");
                    sb.Append(buf, 0, read);
                }
                return sb.ToString();
            }
        }

        private bool IsAllowedHost(HttpListenerRequest req)
        {
            string host = (req.UserHostName ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(host)) return true;
            return host == "127.0.0.1:" + _port ||
                   host == "localhost:" + _port ||
                   host == "127.0.0.1" ||
                   host == "localhost";
        }

        private bool IsAllowedOrigin(string origin)
        {
            if (string.IsNullOrWhiteSpace(origin)) return false;
            string o = origin.Trim().ToLowerInvariant();
            return o == "http://127.0.0.1:" + _port ||
                   o == "http://localhost:" + _port ||
                   o == "https://music.youtube.com" ||
                   o.StartsWith("chrome-extension://", StringComparison.Ordinal) ||
                   o.StartsWith("edge-extension://", StringComparison.Ordinal) ||
                   o.StartsWith("extension://", StringComparison.Ordinal);
        }

        private static void AddCorsHeaders(HttpListenerResponse res, string origin)
        {
            if (!string.IsNullOrWhiteSpace(origin))
            {
                res.Headers["Access-Control-Allow-Origin"] = origin;
                res.Headers["Vary"] = "Origin";
            }
            res.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
            res.Headers["Access-Control-Allow-Headers"] = "Content-Type";
        }

        public void Dispose()
        {
            _cts.Cancel();
            _coordinator.StateChanged -= OnCoordinatorStateChanged;
            lock (_sseLock)
            {
                foreach (SseClient c in _sseClients)
                {
                    try { c.Writer.Dispose(); } catch { }
                }
                _sseClients.Clear();
            }
            try { _audioMeter.Dispose(); } catch { }
            try { _listener.Stop(); _listener.Close(); } catch { }
        }
    }
}
