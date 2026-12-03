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
        var replies = new List<JsonElement>();   // tra loi rieng: sketch / sketch.saved
        var diags = new List<JsonElement>();     // loi compile: diag / diag.done / lib.missing
        JsonElement? lastStatus = null;
        var gate = new object();

        // Doc nen ca tin (ghep nhieu frame): huy ReceiveAsync giua chung se lam ClientWebSocket dong luon.
        _ = Task.Run(async () =>
        {
            var buf = new byte[65536];
            var ms = new MemoryStream();
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(buf, CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    ms.Write(buf, 0, r.Count);
                    if (!r.EndOfMessage) continue;
                    var json = Encoding.UTF8.GetString(ms.ToArray());
                    ms.SetLength(0);
                    var root = JsonDocument.Parse(json).RootElement.Clone();
                    var t = root.GetProperty("t").GetString();
                    var s = root.TryGetProperty("s", out var sv) ? sv.GetString() : json.Length > 200 ? json[..200] + "…" : json;
                    lock (gate)
                    {
                        all.Add($"[{t}] {s}");
                        if (t == "line") lines.Add(s ?? "");
                        if (t == "sys") sys.Add(s ?? "");
                        if (t is "sketch" or "sketch.saved" or "sketch.board" or "lib.results" or "lib.list" or "serial.config") replies.Add(root);
                        if (t is "diag" or "diag.done" or "lib.missing") diags.Add(root);
                        if (t == "status") lastStatus = root;
                    }
                }
            }
            catch { }
        });

        async Task<bool> WaitFor(Func<bool> cond, int ms)
        {
            var until = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < until)
            {
                lock (gate) if (cond()) return true;
                await Task.Delay(50);
            }
            lock (gate) return cond();
        }

        async Task SendJson(object o) =>
            await ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o)), WebSocketMessageType.Text, true, CancellationToken.None);

        // Gui yeu cau sketch.* va cho tra loi tiep theo.
        async Task<JsonElement?> Request(object o, int timeoutMs = 5000)
        {
            int mark; lock (gate) mark = replies.Count;
            await SendJson(o);
            return await WaitFor(() => replies.Count > mark, timeoutMs) ? replies[mark] : null;
        }

        // --- Sketch nhieu file: luu -> doc lai -> chan ten xau. Khong can ESP. ---
        const string tmp = "ZzSelftestMulti";
        var files = new[]
        {
            new { path = tmp + ".ino", content = "#include \"config.h\"\nvoid setup(){}\nvoid loop(){}\n" },
            new { path = "config.h", content = "#pragma once\n#define X 1 // tiếng Việt có dấu\n" },
            new { path = "src/util.cpp", content = "int util(){ return 42; }\n" },
        };
        var saved = await Request(new { t = "sketch.save", name = tmp, files });
        Check(saved?.GetProperty("ok").GetBoolean() == true, $"Lưu sketch 3 file (.ino + .h + src/.cpp) {saved?.GetProperty("error")}");
        var got = await Request(new { t = "sketch.get", name = tmp });
        var gotFiles = got?.GetProperty("files").EnumerateArray().Select(f => (f.GetProperty("path").GetString(), f.GetProperty("content").GetString())).ToList() ?? [];
        Check(gotFiles.Count == 3 && files.All(f => gotFiles.Contains((f.path, f.content))) && gotFiles[0].Item1 == tmp + ".ino",
              $"Đọc lại đúng nội dung, file .ino chính đứng đầu ({gotFiles.Count} file)");
        var saved2 = await Request(new { t = "sketch.save", name = tmp, files = files.Take(2).ToArray() });
        Check(saved2?.GetProperty("ok").GetBoolean() == true && !File.Exists(Path.Combine(rt.Uploader.SketchDir, tmp, "src", "util.cpp")),
              "Lưu lại thiếu 1 file -> file đó bị xoá trên PC");
        foreach (var (bad, why) in new[] { ("../evil.h", "thoát ra ngoài bằng .."), ("C:/x.h", "đường dẫn ổ đĩa"), ("run.bat", "đuôi file lạ") })
        {
            var r = await Request(new { t = "sketch.save", name = tmp, files = new[] { files[0], new { path = bad, content = "x" } } });
            Check(r?.GetProperty("ok").GetBoolean() == false, $"Chặn file '{bad}' ({why})");
        }
        var noMain = await Request(new { t = "sketch.save", name = tmp, files = new[] { files[1] } });
        Check(noMain?.GetProperty("ok").GetBoolean() == false, "Chặn sketch thiếu file .ino chính");
        var badName = await Request(new { t = "sketch.save", name = "..\\x", files });
        Check(badName?.GetProperty("ok").GetBoolean() == false, "Chặn tên sketch '..\\x'");
        // --- Board theo sketch (sketch.yaml) ---
        var n16 = Boards.Presets.First(b => b.Id == "s3-n16r8").Fqbn;
        var sb = await Request(new { t = "sketch.board", name = tmp, fqbn = n16 });
        var yaml = Path.Combine(rt.Uploader.SketchDir, tmp, "sketch.yaml");
        Check(sb?.GetProperty("ok").GetBoolean() == true && File.Exists(yaml) && File.ReadAllText(yaml).Contains("default_fqbn: " + n16),
              "Chọn board N16R8 -> ghi sketch.yaml");
        var g2 = await Request(new { t = "sketch.get", name = tmp });
        Check(g2?.GetProperty("board").GetString() == n16, "sketch.get trả về đúng board");
        await Request(new { t = "sketch.save", name = tmp, files = files.Take(2).ToArray() });
        Check(File.Exists(yaml), "Lưu lại code không xoá sketch.yaml");
        var badB = await Request(new { t = "sketch.board", name = tmp, fqbn = "esp32:esp32:esp32s3;calc" });
        Check(badB?.GetProperty("ok").GetBoolean() == false, "Chặn FQBN có ký tự lạ");
        await Request(new { t = "sketch.board", name = tmp, fqbn = (string?)null });
        Check(!File.Exists(yaml), "Bỏ chọn board -> xoá sketch.yaml (về mặc định)");
        try { Directory.Delete(Path.Combine(rt.Uploader.SketchDir, tmp), true); } catch { }

        // --- Thu vien: tim kiem ---
        var swLib = System.Diagnostics.Stopwatch.StartNew();
        var lr = await Request(new { t = "lib.search", q = "NeoPixel" }, 60_000);
        Console.WriteLine($"INFO  lib.search mất {swLib.Elapsed.TotalSeconds:0.0}s");
        var libItems = lr?.GetProperty("items").EnumerateArray().ToList() ?? [];
        Check(libItems.Any(i => i.GetProperty("name").GetString() == "Adafruit NeoPixel"
                && i.GetProperty("includes").EnumerateArray().Any(x => x.GetString() == "Adafruit_NeoPixel.h")),
              $"Tìm thư viện 'NeoPixel' ({libItems.Count} kết quả, có Adafruit NeoPixel + header)");
        var ll = await Request(new { t = "lib.list" }, 60_000);
        var installedLibs = ll?.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList() ?? [];
        Check(installedLibs.Count > 0, $"Liệt kê thư viện đã cài ({installedLibs.Count})");

        // --- Thieu .h -> goi y thu vien; dong thoi kiem tra compile dung board rieng cua sketch ---
        if (installedLibs.Contains("TinyGPSPlus")) Console.WriteLine("INFO  bỏ qua test thiếu thư viện: máy đã cài TinyGPSPlus");
        else
        {
            const string libSk = "ZzSelftestLib";
            await Request(new { t = "sketch.save", name = libSk, files = new[] { new { path = libSk + ".ino", content = "#include <TinyGPSPlus.h>\nvoid setup() {}\nvoid loop() {}\n" } } });
            await Request(new { t = "sketch.board", name = libSk, fqbn = n16 });
            int lm; int sm; lock (gate) { lm = diags.Count; sm = sys.Count; }
            await Request(new { t = "sketch.save", name = libSk, files = new[] { new { path = libSk + ".ino", content = "#include <TinyGPSPlus.h>\nvoid setup() {}\nvoid loop() {}\n" } }, compile = true });
            bool gotMiss = await WaitFor(() => diags.Skip(lm).Any(d => d.GetProperty("t").GetString() == "lib.missing"), 300_000);
            JsonElement? miss; lock (gate) miss = diags.Skip(lm).Cast<JsonElement?>().FirstOrDefault(d => d!.Value.GetProperty("t").GetString() == "lib.missing");
            var cands = miss?.GetProperty("candidates").EnumerateArray().Select(x => x.GetString()).ToList() ?? [];
            Console.WriteLine($"INFO  thiếu {miss?.GetProperty("header").GetString()} -> gợi ý: {string.Join(", ", cands)}");
            Check(gotMiss && miss?.GetProperty("header").GetString() == "TinyGPSPlus.h" && cands.Contains("TinyGPSPlus"), "Thiếu TinyGPSPlus.h -> gợi ý cài 'TinyGPSPlus'");
            lock (gate) Check(sys.Skip(sm).Any(x => x.Contains("PSRAM=opi")), "Compile dùng board riêng của sketch (N16R8)");
            try { Directory.Delete(Path.Combine(rt.Uploader.SketchDir, libSk), true); } catch { }
        }

        // --- Loi compile: sketch co y sai o .ino (dong 4) va bad.cpp (dong 2) -> dung file + dong. Khong can ESP. ---
        const string errSk = "ZzSelftestErr";
        var errFiles = new[]
        {
            new { path = errSk + ".ino", content = "#include \"bad.h\"\nvoid setup() {}\nvoid loop() {\n  int x = ;\n}\n" },
            new { path = "bad.h", content = "#pragma once\nint util();\n" },
            new { path = "bad.cpp", content = "#include \"bad.h\"\nint util() { return chuaKhaiBao; }\n" },
        };
        int dmark; lock (gate) dmark = diags.Count;
        var es = await Request(new { t = "sketch.save", name = errSk, files = errFiles, compile = true });
        Check(es?.GetProperty("ok").GetBoolean() == true, "Lưu + Kiểm tra sketch có lỗi");
        bool done = await WaitFor(() => diags.Skip(dmark).Any(d => d.GetProperty("t").GetString() == "diag.done"), 300_000);
        List<(string? File, int Line, string? Msg)> found;
        lock (gate) found = diags.Skip(dmark).Where(d => d.GetProperty("t").GetString() == "diag")
            .Select(d => (d.GetProperty("file").GetString(), d.GetProperty("line").GetInt32(), d.GetProperty("msg").GetString())).ToList();
        foreach (var f in found) Console.WriteLine($"INFO  lỗi: {f.File}:{f.Line} {f.Msg}");
        Check(done && found.Any(f => f.File == errSk + ".ino" && f.Line == 4), "Báo lỗi đúng file .ino, dòng 4");
        Check(found.Any(f => f.File == "bad.cpp" && f.Line == 2 && f.Msg!.Contains("chuaKhaiBao")), "Báo lỗi đúng file bad.cpp, dòng 2");
        try { Directory.Delete(Path.Combine(rt.Uploader.SketchDir, errSk), true); } catch { }

        Check(await WaitFor(() => lines.Count >= 3, 8000), $"Nhận log serial từ ESP ({lines.Count} dòng)");

        Task Send(string s) => SendJson(new { t = "send", s });

        await Send("led on");
        Check(await WaitFor(() => lines.Contains("LED = ON"), 3000), "Gửi 'led on' -> ESP trả 'LED = ON'");
        await Send("blink");
        Check(await WaitFor(() => lines.Contains("LED = BLINK"), 3000), "Gửi 'blink' -> ESP trả 'LED = BLINK'");

        // --- Doi cong / baud: 9600 (sai baud) roi ve 115200 -> log binh thuong tro lai. Tra cau hinh cu ve sau test. ---
        JsonElement? st; lock (gate) st = lastStatus;
        var curPort = st?.GetProperty("port").GetString();
        var portsN = st?.GetProperty("ports").EnumerateArray().Count() ?? 0;
        Check(portsN > 0 && st?.GetProperty("bauds").EnumerateArray().Any(b => b.GetInt32() == 115200) == true,
              $"Status có danh sách cổng ({portsN}) + baud");
        if (curPort != null)
        {
            var oldPref = st?.GetProperty("preferred").GetString();
            var oldBaud = st?.GetProperty("baud").GetInt32() ?? 115200;
            int sysMark2; lock (gate) sysMark2 = sys.Count;
            var c1 = await Request(new { t = "serial.config", port = curPort, baud = 9600 });
            Check(c1?.GetProperty("ok").GetBoolean() == true && await WaitFor(() => sys.Skip(sysMark2).Any(x => x == $"Đã mở {curPort} @ 9600"), 5000),
                  $"Đổi sang {curPort} @ 9600");
            int lineMark2; lock (gate) lineMark2 = lines.Count;
            await Request(new { t = "serial.config", port = oldPref, baud = oldBaud });
            Check(await WaitFor(() => lines.Skip(lineMark2).Any(x => x.Contains("alive")), 6000), $"Về lại @ {oldBaud}: log đọc được bình thường");
            var cBad = await Request(new { t = "serial.config", port = "COM1;x", baud = 115200 });
            Check(cBad?.GetProperty("ok").GetBoolean() == false, "Chặn tên cổng lạ");
        }

        if (o.UploadTest is { } sketch)
        {
            // Buoc 3: nap that qua WebSocket, roi kiem tra cong mo lai va ESP chay code moi.
            int lineMark = lines.Count, sysMark = sys.Count;
            await ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { t = "upload", sketch })), WebSocketMessageType.Text, true, CancellationToken.None);
            Check(await WaitFor(() => sys.Skip(sysMark).Any(x => x.StartsWith("Nạp xong") || x.StartsWith("Nạp lỗi")), 300_000)
                  && sys.Skip(sysMark).Any(x => x.StartsWith("Nạp xong")), $"Nạp '{sketch}' qua WebSocket");
            Check(await WaitFor(() => sys.Skip(sysMark).Any(x => x.StartsWith("Đã mở")), 10_000), "Cổng COM tự mở lại sau khi nạp");
            Check(await WaitFor(() => lines.Skip(lineMark).Count(x => x.Contains("alive")) >= 2, 10_000), "ESP chạy code mới, log về lại");
            var boot = lines.Skip(lineMark).FirstOrDefault(x => x.StartsWith(sketch));
            Console.WriteLine($"INFO  log khởi động: {boot ?? "(không bắt kịp)"}");
        }

        Console.WriteLine("--- tin nhận được ---");
        lock (gate) foreach (var a in all.TakeLast(o.UploadTest != null ? 25 : 12)) Console.WriteLine(a);
        Console.WriteLine(ok ? "SELFTEST OK" : "SELFTEST FAILED");
        return ok ? 0 : 1;
    }
}
