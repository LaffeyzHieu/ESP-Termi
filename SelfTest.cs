using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace EspRemoteFlash;

/// <summary>
/// Test that tu dau den cuoi: mo cong COM -> WebSocket -> doc log ESP -> gui lenh "led on" -> cho ESP tra loi.
/// Can ESP dang chay sketch HelloEsp. Chi nghe 127.0.0.1 (cong http+1) de khong dung ban tray dang chay.
/// </summary>
static class SelfTest
{
    public static async Task<int> RunAsync(Options opt)
    {
        var o = opt with { LocalOnly = true, HttpPort = opt.HttpPort + 1 };
        await using var rt = await Runtime.StartAsync(o);
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}  {what}"); ok &= cond; }

        using var http = new HttpClient();
        var page = await http.GetStringAsync(rt.LocalUrl);
        Check(page.Contains("EspRemoteFlash"), "GET / trả về trang test");

        var wrong = rt.Settings.Pin == "000000" ? "111111" : "000000";
        Check((int)(await http.GetAsync($"{rt.LocalUrl}auth?pin={wrong}")).StatusCode == 401, "Sai PIN -> 401");
        Check((int)(await http.GetAsync($"{rt.LocalUrl}auth")).StatusCode == 401, "Không có PIN -> 401");
        Check((int)(await http.GetAsync($"{rt.LocalUrl}auth?pin={rt.Settings.Pin}")).StatusCode == 200, "Đúng PIN -> 200");

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{o.HttpPort}/ws"), CancellationToken.None);
        Check(ws.State == WebSocketState.Open, "Kết nối WebSocket /ws");

        var lines = new List<string>();
        var sys = new List<string>();
        var all = new List<string>();
        async Task<bool> WaitFor(Func<bool> cond, int ms)
        {
            var until = DateTime.Now.AddMilliseconds(ms);
            var buf = new byte[16384];
            while (DateTime.Now < until && !cond())
            {
                using var cts = new CancellationTokenSource(until - DateTime.Now);
                try
                {
                    var r = await ws.ReceiveAsync(buf, cts.Token);
                    var json = Encoding.UTF8.GetString(buf, 0, r.Count);
                    using var doc = JsonDocument.Parse(json);
                    var t = doc.RootElement.GetProperty("t").GetString();
                    var s = doc.RootElement.TryGetProperty("s", out var sv) ? sv.GetString() : json;
                    all.Add($"[{t}] {s}");
                    if (t == "line") lines.Add(s ?? "");
                    if (t == "sys") sys.Add(s ?? "");
                }
                catch (OperationCanceledException) { break; }
            }
            return cond();
        }

        Check(await WaitFor(() => lines.Count >= 3, 8000), $"Nhận log serial từ ESP ({lines.Count} dòng)");

        async Task Send(string s) =>
            await ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { t = "send", s })), WebSocketMessageType.Text, true, CancellationToken.None);

        await Send("led on");
        Check(await WaitFor(() => lines.Contains("LED = ON"), 3000), "Gửi 'led on' -> ESP trả 'LED = ON'");
        await Send("blink");
        Check(await WaitFor(() => lines.Contains("LED = BLINK"), 3000), "Gửi 'blink' -> ESP trả 'LED = BLINK'");

        if (o.UploadTest is { } sketch)
        {
            // Buoc 3: nap that qua WebSocket, roi kiem tra cong mo lai va ESP chay code moi.
            int lineMark = lines.Count, sysMark = sys.Count;
            await ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { t = "upload", sketch })), WebSocketMessageType.Text, true, CancellationToken.None);
            Check(await WaitFor(() => sys.Skip(sysMark).Any(x => x.StartsWith("Nạp xong") || x.StartsWith("Nạp lỗi")), 180_000)
                  && sys.Skip(sysMark).Any(x => x.StartsWith("Nạp xong")), $"Nạp '{sketch}' qua WebSocket");
            Check(await WaitFor(() => sys.Skip(sysMark).Any(x => x.StartsWith("Đã mở")), 10_000), "Cổng COM tự mở lại sau khi nạp");
            Check(await WaitFor(() => lines.Skip(lineMark).Count(x => x.Contains("alive")) >= 2, 10_000), "ESP chạy code mới, log về lại");
            var boot = lines.Skip(lineMark).FirstOrDefault(x => x.StartsWith(sketch));
            Console.WriteLine($"INFO  log khởi động: {boot ?? "(không bắt kịp)"}");
        }

        Console.WriteLine("--- tin nhận được ---");
        foreach (var a in all.TakeLast(o.UploadTest != null ? 40 : 12)) Console.WriteLine(a);
        Console.WriteLine(ok ? "SELFTEST OK" : "SELFTEST FAILED");
        return ok ? 0 : 1;
    }
}
