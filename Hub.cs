using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace EspRemoteFlash;

/// <summary>
/// Quan ly cac client WebSocket (dien thoai / trang web).
/// Giu 500 tin gan nhat de client vao sau (hoac mat mang roi vao lai) van thay log cu.
///
/// Giao thuc JSON:
///   PC -> client: {t:"line"|"sys"|"tx"|"build", s, ts}
///                 {t:"status", port, open, baud, clients, uploading, task:"upload"|"compile"|null, sketches:[...]}
///                 {t:"diag.clear", sketch} {t:"diag", sketch, file, line, col, sev, msg} {t:"diag.done", sketch, ok, errors, task}
///   client -> PC: {t:"send", s} | {t:"upload", sketch} | {t:"compile", sketch}
///                 {t:"sketch.get", name}                                -> {t:"sketch", name, files:[{path, content}]}
///                 {t:"sketch.save", name, files:[...], upload, compile}  -> {t:"sketch.saved", name, ok, error}
///                 {t:"sketch.board", name, fqbn|null}   -> {t:"sketch.board", name, ok, error, board}
///                 {t:"lib.search", q} -> {t:"lib.results", items}   {t:"lib.list"} -> {t:"lib.list", items}
///                 {t:"lib.install", name} -> (sys + {t:"lib.installed", name, ok} cho moi client)
///                 {t:"serial.config", port|null, baud} -> {t:"serial.config", ok, error}
///   PC -> client sau compile thieu .h: {t:"lib.missing", sketch, header, candidates:[ten thu vien]}
/// </summary>
sealed class Hub
{
    const int HistoryMax = 500;

    readonly ConcurrentDictionary<Guid, Channel<string>> _clients = new();
    readonly LinkedList<string> _history = new();
    readonly object _historyLock = new();

    public int ClientCount => _clients.Count;
    public event Action? ClientsChanged;

    /// <summary>Gui 1 dong xuong ESP; tra false neu khong gui duoc.</summary>
    public Func<string, bool>? OnSend { get; set; }
    public Func<object>? StatusProvider { get; set; }
    /// <summary>Client bam Nap (upload=true) hoac Kiem tra (upload=false): ten sketch trong thu muc sketches\.</summary>
    public Action<string?, bool>? OnUpload { get; set; }
    /// <summary>Yeu cau co dau cham ("sketch.save", "lib.search"...): tra ve object gui lai rieng cho client do (null = khong tra loi).</summary>
    public Func<string, JsonElement, Task<object?>>? OnRequest { get; set; }

    const int MaxMessageBytes = 4 * 1024 * 1024;

    static long _lastTs;
    /// <summary>
    /// Moc thoi gian (ms) TANG DAN NGHIEM NGAT: client loc tin da thay bang ts, nen 2 tin cung 1 ms
    /// (vd loat loi compile) khong duoc trung ts, neu khong se bi bo mat.
    /// </summary>
    public static long Now
    {
        get
        {
            long now = DateTimeOffset.Now.ToUnixTimeMilliseconds(), last, next;
            do { last = Interlocked.Read(ref _lastTs); next = Math.Max(now, last + 1); }
            while (Interlocked.CompareExchange(ref _lastTs, next, last) != last);
            return next;
        }
    }

    public void PublishLine(string s) => Publish(new { t = "line", s, ts = Now });
    public void PublishSys(string s) => Publish(new { t = "sys", s, ts = Now });
    public void PublishBuild(string s) => Publish(new { t = "build", s, ts = Now });
    public void PublishStatus() { if (StatusProvider != null) Publish(StatusProvider(), keep: false); }

    public void Publish(object msg, bool keep = true)
    {
        var json = JsonSerializer.Serialize(msg);
        if (keep)
            lock (_historyLock)
            {
                _history.AddLast(json);
                if (_history.Count > HistoryMax) _history.RemoveFirst();
            }
        foreach (var ch in _clients.Values) ch.Writer.TryWrite(json);
    }

    public async Task HandleAsync(WebSocket ws, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        // Hang doi rieng moi client: dien thoai mang cham thi bo tin cu, khong lam nghen ca app.
        var queue = Channel.CreateBounded<string>(new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropOldest });

        string[] backlog;
        lock (_historyLock) backlog = _history.ToArray();
        foreach (var json in backlog) queue.Writer.TryWrite(json);

        _clients[id] = queue;
        ClientsChanged?.Invoke();
        PublishStatus();

        var sender = Task.Run(async () =>
        {
            try
            {
                await foreach (var json in queue.Reader.ReadAllAsync(ct))
                    await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
            }
            catch { }
        });

        try
        {
            var buf = new byte[8192];
            var msg = new MemoryStream();
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
                msg.Write(buf, 0, r.Count);
                if (msg.Length > MaxMessageBytes) break; // tin qua lon (> 4 MB): ngat ket noi
                if (!r.EndOfMessage) continue;
                HandleClientMessage(Encoding.UTF8.GetString(msg.ToArray()), queue);
                msg.SetLength(0);
            }
        }
        catch { }
        finally
        {
            _clients.TryRemove(id, out _);
            queue.Writer.TryComplete();
            ClientsChanged?.Invoke();
            PublishStatus();
            try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch { }
            await sender;
        }
    }

    void HandleClientMessage(string text, Channel<string> self)
    {
        string? t = null, s = null, sketch = null;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
            t = doc.RootElement.GetProperty("t").GetString();
            s = doc.RootElement.TryGetProperty("s", out var sv) ? sv.GetString() : null;
            sketch = doc.RootElement.TryGetProperty("sketch", out var kv) ? kv.GetString() : null;
        }
        catch { return; }
        using var docScope = doc;

        // Yeu cau co tra loi rieng (sketch.*, lib.*, serial.*): chi gui lai cho client da hoi.
        // Chay nen (vd lib.search mat vai giay) de khong chan vong nhan tin cua client nay.
        if (t != null && t.Contains('.') && OnRequest != null)
        {
            var root = doc.RootElement.Clone();
            var req = t;
            _ = Task.Run(async () =>
            {
                object? reply;
                try { reply = await OnRequest(req, root); }
                catch (Exception ex) { reply = new { t = req + ".error", error = ex.Message }; }
                if (reply != null) self.Writer.TryWrite(JsonSerializer.Serialize(reply));
            });
            return;
        }

        if (t is "upload" or "compile")
        {
            OnUpload?.Invoke(sketch, t == "upload");
            return;
        }

        if (t == "send" && s != null)
        {
            if (OnSend?.Invoke(s) == true)
                Publish(new { t = "tx", s, ts = Now });   // moi client deu thay lenh vua gui
            else
                self.Writer.TryWrite(JsonSerializer.Serialize(new { t = "sys", s = "Cổng COM chưa mở, chưa gửi được", ts = Now }));
        }
    }
}
