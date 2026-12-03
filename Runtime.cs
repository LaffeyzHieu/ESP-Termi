using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;

namespace EspRemoteFlash;

sealed record Options(string? Port, int? Baud, int HttpPort, bool LocalOnly, bool SelfTest,
    string Fqbn = "esp32:esp32:esp32s3", string? SketchDir = null, string? Cli = null, string? UploadTest = null)
{
    public static Options Parse(string[] args)
    {
        var o = new Options(null, null, 8765, false, false);
        for (int i = 0; i < args.Length; i++)
        {
            o = args[i].ToLowerInvariant() switch
            {
                "--port" => o with { Port = args[++i].ToUpperInvariant() },
                "--baud" => o with { Baud = int.Parse(args[++i]) },
                "--http" => o with { HttpPort = int.Parse(args[++i]) },
                "--local" => o with { LocalOnly = true },
                "--fqbn" => o with { Fqbn = args[++i] },
                "--sketches" => o with { SketchDir = args[++i] },
                "--cli" => o with { Cli = args[++i] },
                "--selftest" => o with { SelfTest = true },
                "--selftest-upload" => o with { SelfTest = true, UploadTest = args[++i] },
                _ => o,
            };
        }
        return o;
    }
}

/// <summary>Ghep SerialBridge + Hub + Uploader + web server lai voi nhau.</summary>
sealed class Runtime : IAsyncDisposable
{
    public required SerialBridge Bridge { get; init; }
    public required Hub Hub { get; init; }
    public required Uploader Uploader { get; init; }
    public required Settings Settings { get; init; }
    public required WebApplication Web { get; init; }
    public required Options Opt { get; init; }
    System.Threading.Timer? _portTimer;
    volatile List<(string Port, string Name)> _ports = [];

    public string LocalUrl => $"http://localhost:{Opt.HttpPort}/";
    /// <summary>Moi card mang (WiFi, USB tethering, VPN...) la 1 dia chi dien thoai co the go vao.</summary>
    public IReadOnlyList<(string Name, string Url)> LanUrls =>
        Opt.LocalOnly ? [] : LanIps().Select(x => (x.Name, $"http://{x.Ip}:{Opt.HttpPort}/")).ToList();

    public static async Task<Runtime> StartAsync(Options opt)
    {
        var settings = Settings.Load();
        // Cong / baud: dong lenh > lan chon gan nhat tu dien thoai > tu chon cong, 115200.
        var bridge = new SerialBridge(opt.Port ?? settings.Port, opt.Baud ?? settings.Baud ?? 115200);
        var hub = new Hub();
        var uploader = new Uploader(bridge, hub, opt);
        var store = new SketchStore(uploader.SketchDir);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(opt.LocalOnly ? $"http://127.0.0.1:{opt.HttpPort}" : $"http://0.0.0.0:{opt.HttpPort}");
        var app = builder.Build();
        var rt = new Runtime { Bridge = bridge, Hub = hub, Uploader = uploader, Settings = settings, Web = app, Opt = opt };

        hub.OnSend = bridge.WriteLine;
        hub.OnUpload = uploader.Request;
        hub.OnRequest = (t, root) => rt.HandleRequestAsync(t, root, store);
        uploader.BusyChanged += hub.PublishStatus;
        hub.StatusProvider = () => new
        {
            t = "status", port = bridge.CurrentPort, preferred = bridge.PreferredPort, open = bridge.IsOpen, baud = bridge.Baud,
            clients = hub.ClientCount, uploading = uploader.Task == "upload", task = uploader.Task, sketches = uploader.ListSketches(),
            ports = rt._ports.Select(p => new { port = p.Port, name = p.Name }), bauds = SerialBridge.Bauds,
            boards = Boards.Presets.Select(b => new { id = b.Id, label = b.Label, fqbn = b.Fqbn }), defaultFqbn = opt.Fqbn,
        };
        bridge.Line += hub.PublishLine;
        bridge.Sys += hub.PublishSys;
        bridge.StatusChanged += hub.PublishStatus;

        string html;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html")!)
        using (var r = new StreamReader(s)) html = r.ReadToEnd();

        var guard = new PinGuard(settings);
        static int Code(PinResult r) => r switch { PinResult.Ok => 200, PinResult.Blocked => 429, _ => 401 };

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.MapGet("/", () => Results.Content(html, "text/html; charset=utf-8"));
        // Trang web kiem tra PIN truoc khi mo WebSocket (trinh duyet khong doc duoc ma loi cua WebSocket).
        app.MapGet("/auth", (HttpContext ctx) =>
            Results.StatusCode(Code(guard.Check(ctx.Connection.RemoteIpAddress, ctx.Request.Query["pin"]))));
        app.Map("/ws", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            // Mo ngay tren PC (localhost) thi khong can PIN; may khac trong mang phai co ?pin=xxxxxx.
            var ip = ctx.Connection.RemoteIpAddress;
            if (!PinGuard.IsLoopback(ip))
            {
                var r = guard.Check(ip, ctx.Request.Query["pin"]);
                if (r != PinResult.Ok) { ctx.Response.StatusCode = Code(r); return; }
            }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await hub.HandleAsync(ws, ctx.RequestAborted);
        });

        // Do danh sach cong COM moi 3 s: cam/rut ESP -> dien thoai thay ngay trong menu cong.
        rt._ports = SerialBridge.ListPorts();
        rt._portTimer = new System.Threading.Timer(_ =>
        {
            var now = SerialBridge.ListPorts();
            if (string.Join("|", now) == string.Join("|", rt._ports)) return;
            rt._ports = now;
            hub.PublishStatus();
        }, null, 3000, 3000);

        await app.StartAsync();
        bridge.Start();
        return rt;
    }

    /// <summary>
    /// Yeu cau co tra loi rieng tu client:
    ///   sketch.get / sketch.save / sketch.board, lib.search / lib.list / lib.install, serial.config
    /// </summary>
    async Task<object?> HandleRequestAsync(string t, JsonElement root, SketchStore store)
    {
        string? Str(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        bool Flag(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        var name = Str("name");
        switch (t)
        {
            case "sketch.get":
            {
                var files = store.Get(name ?? "");
                return new
                {
                    t = "sketch", name, ok = files != null,
                    error = files == null ? $"Không có sketch '{name}'" : null,
                    board = files == null ? null : Boards.Get(Uploader.SketchDir, name!),
                    files = (files ?? []).Select(f => new { path = f.Path, content = f.Content }),
                };
            }

            case "sketch.save":
            {
                var list = root.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array
                    ? fs.EnumerateArray().Select(f => new SketchFile(
                        f.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "",
                        f.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "")).ToList()
                    : [];
                var err = Uploader.Busy ? "Đang bận (nạp/kiểm tra/cài thư viện), chờ xong rồi lưu" : store.Save(name, list);
                if (err == null)
                {
                    Hub.PublishSys($"Đã lưu sketch '{name}' ({list.Count} file)");
                    Hub.PublishStatus(); // danh sach sketch co the vua them ten moi
                    if (Flag("upload")) Uploader.Request(name, upload: true);
                    else if (Flag("compile")) Uploader.Request(name, upload: false);
                }
                return new { t = "sketch.saved", name, ok = err == null, error = err };
            }

            case "sketch.board":
            {
                // fqbn = null -> xoa, dung board mac dinh cua app.
                var fqbn = Str("fqbn");
                string? err = null;
                if (!SketchStore.ValidName(name) || store.Get(name!) == null) err = $"Không có sketch '{name}' (lưu sketch trước đã)";
                else if (fqbn != null && !Boards.ValidFqbn(fqbn)) err = "FQBN không hợp lệ (dạng vendor:arch:board[:opt=val,...])";
                else Boards.Set(Uploader.SketchDir, name!, fqbn);
                if (err == null) Hub.PublishSys($"Sketch '{name}' dùng board: {fqbn ?? Opt.Fqbn + " (mặc định)"}");
                return new { t = "sketch.board", name, ok = err == null, error = err, board = err == null ? fqbn : null };
            }

            case "lib.search":
            {
                var q = (Str("q") ?? "").Trim();
                if (q.Length < 2 || q.Length > 60) return new { t = "lib.results", q, ok = false, error = "Gõ ít nhất 2 ký tự", items = Array.Empty<object>() };
                // Moi lenh arduino-cli mat ~8 s (nap chi muc thu vien) -> chay song song.
                var searchTask = Uploader.SearchLibsAsync(q);
                var listTask = Uploader.ListInstalledLibsAsync();
                var items = await searchTask;
                var installed = (await listTask).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase);
                return new
                {
                    t = "lib.results", q, ok = true, error = (string?)null,
                    items = items.Select(l => new
                    {
                        name = l.Name, version = l.Version, author = l.Author, sentence = l.Sentence, includes = l.Includes,
                        installed = installed.GetValueOrDefault(l.Name),
                    }),
                };
            }

            case "lib.list":
            {
                var list = await Uploader.ListInstalledLibsAsync();
                return new { t = "lib.list", items = list.Select(x => new { name = x.Name, version = x.Version }) };
            }

            case "lib.install":
                Uploader.RequestLibInstall(name ?? "");
                return null; // ket qua qua sys + {t:"lib.installed"} gui cho moi client

            case "serial.config":
            {
                var port = Str("port");
                int baud = root.TryGetProperty("baud", out var b) && b.TryGetInt32(out var bv) ? bv : Bridge.Baud;
                string? err = null;
                if (port != null && !System.Text.RegularExpressions.Regex.IsMatch(port, @"^COM\d{1,3}$")) err = "Tên cổng không hợp lệ";
                else if (!SerialBridge.Bauds.Contains(baud)) err = "Baud không hỗ trợ";
                else if (Uploader.Busy) err = "Đang nạp/kiểm tra, đổi cổng sau nhé";
                if (err == null)
                {
                    Bridge.Reconfigure(port, baud);
                    Settings.Port = port;
                    Settings.Baud = baud;
                    Settings.Save();
                    Hub.PublishStatus();
                }
                return new { t = "serial.config", ok = err == null, error = err };
            }
        }
        return null;
    }

    /// <summary>
    /// IP IPv4 cua cac card mang dang chay. Khong loc theo gateway nua: card "Mobile hotspot" cua Windows
    /// (192.168.137.1, dien thoai bat WiFi phat tu PC) khong co gateway nhung dien thoai van vao duoc.
    /// </summary>
    static IEnumerable<(string Name, string Ip)> LanIps() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
                .Select(a => (n.Name, a.Address.ToString())));

    public async ValueTask DisposeAsync()
    {
        _portTimer?.Dispose();
        Bridge.Dispose();
        await Web.StopAsync();
        await Web.DisposeAsync();
    }
}
