using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;

namespace EspRemoteFlash;

sealed record Options(string? Port, int Baud, int HttpPort, bool LocalOnly, bool SelfTest,
    string Fqbn = "esp32:esp32:esp32s3", string? SketchDir = null, string? Cli = null, string? UploadTest = null)
{
    public static Options Parse(string[] args)
    {
        var o = new Options(null, 115200, 8765, false, false);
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

/// <summary>Ghep SerialBridge + Hub + web server lai voi nhau.</summary>
sealed class Runtime : IAsyncDisposable
{
    public required SerialBridge Bridge { get; init; }
    public required Hub Hub { get; init; }
    public required Uploader Uploader { get; init; }
    public required Settings Settings { get; init; }
    public required WebApplication Web { get; init; }
    public required Options Opt { get; init; }

    public string LocalUrl => $"http://localhost:{Opt.HttpPort}/";
    /// <summary>Moi card mang (WiFi, USB tethering, VPN...) la 1 dia chi dien thoai co the go vao.</summary>
    public IReadOnlyList<(string Name, string Url)> LanUrls =>
        Opt.LocalOnly ? [] : LanIps().Select(x => (x.Name, $"http://{x.Ip}:{Opt.HttpPort}/")).ToList();

    public static async Task<Runtime> StartAsync(Options opt)
    {
        var bridge = new SerialBridge { PreferredPort = opt.Port, Baud = opt.Baud };
        var hub = new Hub();
        var uploader = new Uploader(bridge, hub, opt);

        hub.OnSend = bridge.WriteLine;
        hub.OnUpload = uploader.Request;
        var store = new SketchStore(uploader.SketchDir);
        hub.OnRequest = (t, root) => HandleSketchRequest(t, root, store, uploader, hub);
        uploader.BusyChanged += hub.PublishStatus;
        hub.StatusProvider = () => new
        {
            t = "status", port = bridge.CurrentPort, open = bridge.IsOpen, baud = bridge.Baud,
            clients = hub.ClientCount, uploading = uploader.Task == "upload", task = uploader.Task, sketches = uploader.ListSketches(),
        };
        bridge.Line += hub.PublishLine;
        bridge.Sys += hub.PublishSys;
        bridge.StatusChanged += hub.PublishStatus;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(opt.LocalOnly ? $"http://127.0.0.1:{opt.HttpPort}" : $"http://0.0.0.0:{opt.HttpPort}");
        var app = builder.Build();

        string html;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html")!)
        using (var r = new StreamReader(s)) html = r.ReadToEnd();

        var settings = Settings.Load();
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

        await app.StartAsync();
        bridge.Start();
        return new Runtime { Bridge = bridge, Hub = hub, Uploader = uploader, Settings = settings, Web = app, Opt = opt };
    }

    /// <summary>Doc / luu sketch nhieu file tu dien thoai (sua code tren dien thoai roi nap).</summary>
    static object? HandleSketchRequest(string t, System.Text.Json.JsonElement root, SketchStore store, Uploader uploader, Hub hub)
    {
        var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
        switch (t)
        {
            case "sketch.get":
                var files = store.Get(name ?? "");
                return new
                {
                    t = "sketch", name, ok = files != null,
                    error = files == null ? $"Không có sketch '{name}'" : null,
                    files = (files ?? []).Select(f => new { path = f.Path, content = f.Content }),
                };

            case "sketch.save":
                var list = root.TryGetProperty("files", out var fs) && fs.ValueKind == System.Text.Json.JsonValueKind.Array
                    ? fs.EnumerateArray().Select(f => new SketchFile(
                        f.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "",
                        f.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "")).ToList()
                    : [];
                var err = uploader.Busy ? "Đang nạp, chờ nạp xong rồi lưu" : store.Save(name, list);
                if (err == null)
                {
                    hub.PublishSys($"Đã lưu sketch '{name}' ({list.Count} file)");
                    hub.PublishStatus(); // danh sach sketch co the vua them ten moi
                    if (root.TryGetProperty("upload", out var u) && u.ValueKind == System.Text.Json.JsonValueKind.True)
                        uploader.Request(name, upload: true);
                    else if (root.TryGetProperty("compile", out var c2) && c2.ValueKind == System.Text.Json.JsonValueKind.True)
                        uploader.Request(name, upload: false);
                }
                return new { t = "sketch.saved", name, ok = err == null, error = err };
        }
        return null;
    }

    /// <summary>IP IPv4 cua cac card mang dang chay va co gateway.</summary>
    static IEnumerable<(string Name, string Ip)> LanIps() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => (n.Name, Props: n.GetIPProperties()))
            .Where(x => x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .SelectMany(x => x.Props.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => (x.Name, a.Address.ToString())));

    public async ValueTask DisposeAsync()
    {
        Bridge.Dispose();
        await Web.StopAsync();
        await Web.DisposeAsync();
    }
}
