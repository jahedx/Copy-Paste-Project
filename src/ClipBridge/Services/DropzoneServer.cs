using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipBridge.Services;

public sealed record DropzoneFileItem(string Name, long SizeBytes, DateTimeOffset AddedAt);

/// <summary>
/// Lightweight PIN-protected HTTP/1.1 server over TcpListener (no admin/URLACL needed)
/// for transferring text and files of any size when the remote browser can reach this PC or a tunnel.
/// </summary>
public sealed class DropzoneServer : IDisposable
{
    private const int MaxUploadBytes = 50 * 1024 * 1024; // 50 MB
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _storageFolder;
    private readonly ConcurrentDictionary<string, DropzoneFileItem> _files = new(StringComparer.OrdinalIgnoreCase);

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private string _pin = string.Empty;
    private string _sharedText = string.Empty;
    private readonly object _textLock = new();

    public DropzoneServer(string? storageFolder = null)
    {
        _storageFolder = storageFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "ClipBridge-Dropzone");
    }

    public bool IsRunning => _listener is not null;
    public int Port { get; private set; }
    public string Pin => _pin;
    public string StorageFolder => _storageFolder;

    public event EventHandler<string>? TextReceivedFromRemote;
    public event EventHandler<DropzoneFileItem>? FileReceivedFromRemote;

    public void Start(int port)
    {
        if (IsRunning) return;

        Directory.CreateDirectory(_storageFolder);
        _pin = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        Port = port;

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        if (!IsRunning) return;

        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }

        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void SetSharedText(string text)
    {
        lock (_textLock)
        {
            _sharedText = text ?? string.Empty;
        }
    }

    public string GetSharedText()
    {
        lock (_textLock)
        {
            return _sharedText;
        }
    }

    public IReadOnlyList<DropzoneFileItem> GetFiles() =>
        _files.Values.OrderByDescending(f => f.AddedAt).ToList();

    public DropzoneFileItem AddLocalFile(string sourcePath)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("File not found.", sourcePath);
        }

        Directory.CreateDirectory(_storageFolder);
        var safeName = FileTransferEncoder.SanitizeFileName(Path.GetFileName(sourcePath));
        var destPath = Path.Combine(_storageFolder, safeName);

        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sourcePath, destPath, overwrite: true);
        }

        var info = new FileInfo(destPath);
        var item = new DropzoneFileItem(safeName, info.Length, DateTimeOffset.Now);
        _files[safeName] = item;
        return item;
    }

    public IReadOnlyList<string> GetAccessUrls()
    {
        if (!IsRunning) return Array.Empty<string>();

        var urls = new List<string> { $"http://127.0.0.1:{Port}/?pin={_pin}" };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(addr.Address))
                {
                    urls.Add($"http://{addr.Address}:{Port}/?pin={_pin}");
                }
            }
        }
        return urls.Distinct().ToList();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Ignore transient socket errors while shutting down
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 30_000;
            client.SendTimeout = 30_000;

            await using var stream = client.GetStream();
            var request = await ReadHttpRequestAsync(stream, ct);
            if (request is null)
            {
                return;
            }

            var (method, path, query, headers, body) = request.Value;

            if (method == "GET" && path == "/")
            {
                var prefillPin = query.TryGetValue("pin", out var qPin) && IsValidPin(qPin) ? qPin : string.Empty;
                await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(BuildWebPageHtml(prefillPin)), ct);
                return;
            }

            var providedPin = headers.TryGetValue("x-pin", out var hPin)
                ? hPin
                : (query.TryGetValue("pin", out var pVal) ? pVal : string.Empty);

            if (!IsValidPin(providedPin))
            {
                await WriteJsonAsync(stream, 401, new { error = "Invalid or missing PIN" }, ct);
                return;
            }

            if (method == "GET" && path == "/api/state")
            {
                await WriteJsonAsync(stream, 200, new
                {
                    text = GetSharedText(),
                    files = GetFiles()
                }, ct);
                return;
            }

            if (method == "POST" && path == "/api/text")
            {
                var text = Encoding.UTF8.GetString(body);
                SetSharedText(text);
                TextReceivedFromRemote?.Invoke(this, text);
                await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                return;
            }

            if (method == "POST" && path == "/api/upload")
            {
                var rawName = headers.TryGetValue("x-filename", out var fn)
                    ? Uri.UnescapeDataString(fn)
                    : "uploaded_file.bin";
                var safeName = FileTransferEncoder.SanitizeFileName(rawName);
                var destPath = Path.Combine(_storageFolder, safeName);
                await File.WriteAllBytesAsync(destPath, body, ct);

                var item = new DropzoneFileItem(safeName, body.LongLength, DateTimeOffset.Now);
                _files[safeName] = item;
                FileReceivedFromRemote?.Invoke(this, item);
                await WriteJsonAsync(stream, 200, item, ct);
                return;
            }

            if (method == "GET" && path == "/api/download")
            {
                if (!query.TryGetValue("name", out var requestedName))
                {
                    await WriteJsonAsync(stream, 400, new { error = "Missing name" }, ct);
                    return;
                }

                var safeName = FileTransferEncoder.SanitizeFileName(requestedName);
                var fullPath = Path.GetFullPath(Path.Combine(_storageFolder, safeName));
                var rootPath = Path.GetFullPath(_storageFolder);

                if (!fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                {
                    await WriteJsonAsync(stream, 404, new { error = "File not found" }, ct);
                    return;
                }

                var fileBytes = await File.ReadAllBytesAsync(fullPath, ct);
                var extraHeaders = new Dictionary<string, string>
                {
                    ["Content-Disposition"] = $"attachment; filename=\"{safeName}\""
                };
                await WriteResponseAsync(stream, 200, "application/octet-stream", fileBytes, ct, extraHeaders);
                return;
            }

            await WriteJsonAsync(stream, 404, new { error = "Not found" }, ct);
        }
    }

    private bool IsValidPin(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate) || candidate.Length != _pin.Length)
        {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(candidate),
            Encoding.UTF8.GetBytes(_pin));
    }

    private static async Task<(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers, byte[] Body)?> ReadHttpRequestAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        var headerBuffer = new List<byte>(2048);
        var singleByte = new byte[1];
        var terminatorCount = 0;

        while (headerBuffer.Count < 32 * 1024)
        {
            var read = await stream.ReadAsync(singleByte.AsMemory(0, 1), ct);
            if (read == 0) return null;

            var b = singleByte[0];
            headerBuffer.Add(b);

            if ((terminatorCount is 0 or 2 && b == '\r') ||
                (terminatorCount is 1 or 3 && b == '\n'))
            {
                terminatorCount++;
                if (terminatorCount == 4) break;
            }
            else
            {
                terminatorCount = b == '\r' ? 1 : 0;
            }
        }

        if (terminatorCount != 4) return null;

        var headerText = Encoding.ASCII.GetString(headerBuffer.ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var requestParts = lines[0].Split(' ');
        if (requestParts.Length < 2) return null;

        var method = requestParts[0].ToUpperInvariant();
        var rawTarget = requestParts[1];
        var qIndex = rawTarget.IndexOf('?');
        var path = qIndex >= 0 ? rawTarget[..qIndex] : rawTarget;
        var query = ParseQueryString(qIndex >= 0 ? rawTarget[(qIndex + 1)..] : string.Empty);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var name = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            headers[name] = value;
        }

        var contentLength = 0;
        if (headers.TryGetValue("content-length", out var lenStr) && int.TryParse(lenStr, out var parsedLen))
        {
            if (parsedLen < 0 || parsedLen > MaxUploadBytes)
            {
                return null;
            }
            contentLength = parsedLen;
        }

        var body = new byte[contentLength];
        var offset = 0;
        while (offset < contentLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct);
            if (read == 0) return null;
            offset += read;
        }

        return (method, path, query, headers, body);
    }

    private static Dictionary<string, string> ParseQueryString(string rawQuery)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(rawQuery)) return dict;

        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0)
            {
                dict[Uri.UnescapeDataString(pair)] = string.Empty;
            }
            else
            {
                var key = Uri.UnescapeDataString(pair[..eq]);
                var val = Uri.UnescapeDataString(pair[(eq + 1)..]);
                dict[key] = val;
            }
        }
        return dict;
    }

    private static Task WriteJsonAsync(NetworkStream stream, int statusCode, object payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        return WriteResponseAsync(stream, statusCode, "application/json; charset=utf-8", bytes, ct);
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        int statusCode,
        string contentType,
        byte[] body,
        CancellationToken ct,
        Dictionary<string, string>? extraHeaders = null)
    {
        var reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            _ => "Error"
        };

        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {reason}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Connection: close\r\n");
        if (extraHeaders is not null)
        {
            foreach (var kv in extraHeaders)
            {
                sb.Append($"{kv.Key}: {kv.Value}\r\n");
            }
        }
        sb.Append("\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, ct);
        }
        await stream.FlushAsync(ct);
    }

    private static string BuildWebPageHtml(string prefillPin)
    {
        var safePin = WebUtility.HtmlEncode(prefillPin);
        return $$"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width,initial-scale=1" />
          <title>ClipBridge Dropzone</title>
          <style>
            body { font-family: system-ui, -apple-system, Segoe UI, sans-serif; background:#0f172a; color:#e2e8f0; margin:0; padding:24px; }
            .wrap { max-width:760px; margin:0 auto; display:grid; gap:16px; }
            .card { background:#1e293b; border:1px solid #334155; border-radius:12px; padding:16px; }
            h1 { margin:0 0 8px; font-size:20px; }
            h2 { margin:0 0 10px; font-size:15px; color:#93c5fd; }
            textarea, input { width:100%; box-sizing:border-box; background:#0f172a; color:#f8fafc; border:1px solid #475569; border-radius:8px; padding:10px; font-family:Consolas, monospace; }
            textarea { min-height:160px; resize:vertical; }
            .row { display:flex; gap:10px; flex-wrap:wrap; margin-top:10px; align-items:center; }
            button { background:#2563eb; color:#fff; border:0; border-radius:8px; padding:9px 14px; font-weight:600; cursor:pointer; }
            button.secondary { background:#334155; }
            button:hover { opacity:0.92; }
            .files { list-style:none; padding:0; margin:10px 0 0; display:grid; gap:8px; }
            .files li { display:flex; justify-content:space-between; align-items:center; background:#0f172a; padding:8px 12px; border-radius:8px; border:1px solid #334155; }
            a { color:#60a5fa; text-decoration:none; font-weight:600; }
            .status { font-size:13px; color:#94a3b8; }
          </style>
        </head>
        <body>
          <div class="wrap">
            <div class="card">
              <h1>ClipBridge Dropzone</h1>
              <div class="row">
                <input id="pin" placeholder="6-digit PIN" value="{{safePin}}" style="max-width:160px" />
                <button onclick="refreshState()">Connect / Refresh</button>
                <span id="status" class="status">Ready</span>
              </div>
            </div>
            <div class="card">
              <h2>Shared Text (Remote ↔ Local PC)</h2>
              <textarea id="text" placeholder="Paste text here to send to your Local PC, or click Refresh to pull text from your Local PC..."></textarea>
              <div class="row">
                <button onclick="sendText()">Send Text to Local PC</button>
                <button class="secondary" onclick="copyText()">Copy Box</button>
                <button class="secondary" onclick="refreshState()">Pull from Local PC</button>
              </div>
            </div>
            <div class="card">
              <h2>Shared Files</h2>
              <div class="row">
                <input id="fileInput" type="file" multiple />
                <button onclick="uploadFiles()">Upload to Local PC</button>
              </div>
              <ul id="files" class="files"></ul>
            </div>
          </div>
          <script>
            const pinEl = document.getElementById('pin');
            const textEl = document.getElementById('text');
            const filesEl = document.getElementById('files');
            const statusEl = document.getElementById('status');
            function pin() { return pinEl.value.trim(); }
            async function refreshState() {
              try {
                const res = await fetch('/api/state', { headers: { 'X-Pin': pin() } });
                if (!res.ok) { statusEl.textContent = 'Auth failed (' + res.status + ')'; return; }
                const data = await res.json();
                textEl.value = data.text || '';
                filesEl.innerHTML = '';
                for (const f of (data.files || [])) {
                  const li = document.createElement('li');
                  const kb = (f.sizeBytes / 1024).toFixed(1) + ' KB';
                  li.innerHTML = '<span>' + escapeHtml(f.name) + ' (' + kb + ')</span>' +
                    '<a href="/api/download?pin=' + encodeURIComponent(pin()) + '&name=' + encodeURIComponent(f.name) + '">Download</a>';
                  filesEl.appendChild(li);
                }
                statusEl.textContent = 'Synced at ' + new Date().toLocaleTimeString();
              } catch (e) { statusEl.textContent = 'Error: ' + e; }
            }
            async function sendText() {
              const res = await fetch('/api/text', { method:'POST', headers: { 'X-Pin': pin() }, body: textEl.value });
              statusEl.textContent = res.ok ? 'Sent text to Local PC!' : 'Send failed (' + res.status + ')';
            }
            async function uploadFiles() {
              const input = document.getElementById('fileInput');
              for (const file of input.files) {
                const res = await fetch('/api/upload', {
                  method:'POST',
                  headers: { 'X-Pin': pin(), 'X-Filename': encodeURIComponent(file.name) },
                  body: file
                });
                if (!res.ok) { statusEl.textContent = 'Upload failed for ' + file.name; return; }
              }
              input.value = '';
              statusEl.textContent = 'Uploaded!';
              await refreshState();
            }
            async function copyText() {
              textEl.select();
              try { await navigator.clipboard.writeText(textEl.value); statusEl.textContent = 'Copied!'; }
              catch { document.execCommand('copy'); statusEl.textContent = 'Copied!'; }
            }
            function escapeHtml(s) {
              return s.replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
            }
            if (pin()) refreshState();
          </script>
        </body>
        </html>
        """;
    }

    public void Dispose()
    {
        Stop();
    }
}
