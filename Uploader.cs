using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace EspRemoteFlash;

/// <summary>
/// Nap code: nha cong COM -> arduino-cli compile --upload -> mo lai cong.
/// Hoac chi kiem tra (compile, khong nap, khong can ESP).
/// Log arduino-cli day ve client dang {t:"build"}; loi compile tach rieng thanh {t:"diag"} de dien thoai bao do + nhay toi dong.
/// </summary>
sealed partial class Uploader
{
    readonly SerialBridge _bridge;
    readonly Hub _hub;
    readonly Options _opt;
    int _busy;
    volatile string? _task;

    public bool Busy => Volatile.Read(ref _busy) == 1;
    /// <summary>"upload" | "compile" | null</summary>
    public string? Task => _task;
    public event Action? BusyChanged;
    public string SketchDir { get; }

    public Uploader(SerialBridge bridge, Hub hub, Options opt)
    {
        _bridge = bridge; _hub = hub; _opt = opt;
        SketchDir = opt.SketchDir ?? FindSketchDir();
    }

    /// <summary>Cac thu muc trong sketches\ co file &lt;ten&gt;.ino (dung quy tac cua Arduino).</summary>
    public List<string> ListSketches() =>
        Directory.Exists(SketchDir)
            ? Directory.GetDirectories(SketchDir).Select(Path.GetFileName).OfType<string>()
                .Where(n => File.Exists(Path.Combine(SketchDir, n, n + ".ino"))).Order().ToList()
            : [];

    public void Request(string? sketch, bool upload = true)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            _hub.PublishSys(_task == "compile" ? "Đang kiểm tra code, chờ xong đã" : "Đang nạp rồi, chờ xong đã");
            return;
        }
        _task = upload ? "upload" : "compile";
        BusyChanged?.Invoke();
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try { await RunAsync(sketch, upload); }
            catch (Exception ex) { _hub.PublishSys("Lỗi: " + ex.Message); }
            finally
            {
                _bridge.Resume();
                _task = null;
                Volatile.Write(ref _busy, 0);
                BusyChanged?.Invoke();
            }
        });
    }

    async Task RunAsync(string? sketch, bool upload)
    {
        // Chi nhan ten co trong danh sach -> khong the chen duong dan / lenh la.
        var list = ListSketches();
        var name = list.FirstOrDefault(n => string.Equals(n, sketch?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (name == null)
        {
            _hub.PublishSys($"Không có sketch '{sketch}'. Đang có: {(list.Count > 0 ? string.Join(", ", list) : "(trống)")} trong {SketchDir}");
            return;
        }
        if (FindCli() is not { } cli) { _hub.PublishSys("Không tìm thấy arduino-cli (cài Arduino IDE 2 hoặc thêm arduino-cli vào PATH)"); return; }

        var args = new List<string>();
        var cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".arduinoIDE", "arduino-cli.yaml");
        if (File.Exists(cfg)) args.AddRange(["--config-file", cfg]); // dung chung core/thu vien voi Arduino IDE

        // Board rieng cua sketch (sketch.yaml) neu co, khong thi board mac dinh cua app.
        var fqbn = Boards.Get(SketchDir, name) ?? _opt.Fqbn;
        string? port = null;
        if (upload)
        {
            port = _bridge.CurrentPort ?? _bridge.PreferredPort;
            if (port == null) { _hub.PublishSys("Chưa có cổng COM nào, cắm ESP trước đã"); return; }
            _hub.PublishSys($"Nạp '{name}' lên {port} ({fqbn}) — nhả cổng COM...");
            await _bridge.PauseAsync();
            args.AddRange(["compile", "--upload", "-p", port]);
        }
        else
        {
            _hub.PublishSys($"Kiểm tra '{name}' ({fqbn}), không nạp...");
            args.Add("compile");
        }
        args.AddRange(["--fqbn", fqbn, Path.Combine(SketchDir, name)]);

        // arduino-cli khong in gi trong luc compile -> bao truoc de khoi tuong bi treo.
        _hub.PublishSys("Đang compile... (sketch mới / vừa sửa nhiều có thể mất 1–3 phút)");
        _hub.Publish(new { t = "diag.clear", sketch = name, ts = Hub.Now });
        var sw = Stopwatch.StartNew();
        var diags = new DiagCollector(this, name);
        int code = await RunCliAsync(cli, args, diags.OnLine);

        int errors = diags.Errors;
        _hub.Publish(new { t = "diag.done", sketch = name, ok = code == 0, errors, warnings = diags.Warnings, task = upload ? "upload" : "compile", ts = Hub.Now });
        await SuggestLibrariesAsync(name, diags.MissingHeaders);
        double secs = sw.Elapsed.TotalSeconds;
        if (upload)
        {
            if (code == 0) _hub.PublishSys($"Nạp xong sau {secs:0.0}s, mở lại {port}...");
            else if (errors > 0) _hub.PublishSys($"Nạp lỗi: code có {errors} lỗi compile, chưa nạp gì lên ESP (xem tab Code)");
            else _hub.PublishSys($"Nạp lỗi (mã {code}). Nếu code cũ làm treo/nóng ESP: giữ nút BOOT rồi cắm lại USB, sau đó bấm Nạp lại.");
        }
        else
        {
            if (code == 0) _hub.PublishSys($"Kiểm tra xong sau {secs:0.0}s: không có lỗi" + (diags.Warnings > 0 ? $" ({diags.Warnings} cảnh báo)" : ""));
            else _hub.PublishSys($"Kiểm tra: {(errors > 0 ? $"{errors} lỗi compile" : $"lỗi (mã {code})")} sau {secs:0.0}s");
        }
    }

    /// <summary>
    /// Bat dong loi kieu gcc: "C:\...\leds.cpp:12:5: error: expected ';' ..." -> file trong sketch + dong + cot.
    /// File .ino: arduino-cli bao theo duong dan goc; .h/.cpp: theo ban copy trong thu muc build ("...\sketch\leds.cpp").
    /// </summary>
    sealed class DiagCollector(Uploader up, string name)
    {
        readonly HashSet<string> _seen = [];
        public int Errors, Warnings;
        /// <summary>"xyz.h: No such file or directory" -> "xyz.h" (de goi y cai thu vien).</summary>
        public readonly List<string> MissingHeaders = [];

        public void OnLine(string line)
        {
            var m = DiagRx().Match(line);
            if (!m.Success) return;
            var sev = m.Groups["sev"].Value.ToLowerInvariant();
            if (sev == "note") return;
            var file = up.MapToSketch(m.Groups["path"].Value, name);
            if (file == null) return; // loi trong thu vien / core: van hien trong log, khong gan vao file
            int ln = int.Parse(m.Groups["line"].Value);
            int col = m.Groups["col"].Success ? int.Parse(m.Groups["col"].Value) : 1;
            var msg = m.Groups["msg"].Value.Trim();
            if (!_seen.Add($"{file}:{ln}:{col}:{msg}") || _seen.Count > 100) return;
            bool err = sev != "warning";
            if (err) Errors++; else Warnings++;
            if (MissingRx().Match(msg) is { Success: true } mh && !MissingHeaders.Contains(mh.Groups[1].Value) && MissingHeaders.Count < 5)
                MissingHeaders.Add(mh.Groups[1].Value);
            up._hub.Publish(new { t = "diag", sketch = name, file, line = ln, col, sev = err ? "error" : "warning", msg, s = $"{file}:{ln}:{col}: {msg}", ts = Hub.Now });
        }
    }

    [GeneratedRegex(@"^(?<path>.+?\.(?:ino|h|hpp|c|cpp|S)):(?<line>\d+):(?:(?<col>\d+):)?\s*(?<sev>fatal error|error|warning|note):\s*(?<msg>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex DiagRx();
    [GeneratedRegex(@"^([A-Za-z0-9_\-./]+\.(?:h|hpp)): No such file or directory", RegexOptions.IgnoreCase)]
    private static partial Regex MissingRx();

    /// <summary>Duong dan tuyet doi trong output gcc -> duong dan tuong doi trong sketch ("leds.cpp", "src/x.h"), hoac null.</summary>
    internal string? MapToSketch(string path, string name)
    {
        string full;
        try { full = Path.GetFullPath(path.Trim()); } catch { return null; }
        string? rel = null;
        var sk = Path.GetFullPath(Path.Combine(SketchDir, name)) + Path.DirectorySeparatorChar;
        if (full.StartsWith(sk, StringComparison.OrdinalIgnoreCase)) rel = full[sk.Length..];
        else
        {
            int i = full.LastIndexOf(@"\sketch\", StringComparison.OrdinalIgnoreCase);
            if (i >= 0) rel = full[(i + 8)..];
        }
        if (rel == null) return null;
        rel = rel.Replace('\\', '/');
        if (rel.EndsWith(".ino.cpp", StringComparison.OrdinalIgnoreCase)) rel = rel[..^4]; // ban .ino da tien xu ly
        return SketchStore.ValidPath(rel) ? rel : null;
    }

    async Task<int> RunCliAsync(string cli, List<string> args, Action<string>? onLine = null)
    {
        var psi = new ProcessStartInfo(cli)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi };
        int lastDecile = -1;
        var gate = new object();
        void OnLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (gate)
            {
                onLine?.Invoke(line);
                // esptool in ~60 dong "Writing at ... 37.5%": chi gui moi 10% cho do spam.
                if (line.StartsWith("Writing at") && PercentRx().Match(line) is { Success: true } m)
                {
                    int dec = (int)double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) / 10;
                    if (dec == lastDecile) return;
                    lastDecile = dec;
                }
                _hub.PublishBuild(line.TrimEnd());
            }
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            _hub.PublishSys("arduino-cli chạy quá 5 phút, đã dừng");
            return -1;
        }
        p.WaitForExit(); // cho doc het output con lai
        return p.ExitCode;
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%")]
    private static partial Regex PercentRx();

    string? FindCli()
    {
        if (_opt.Cli != null && File.Exists(_opt.Cli)) return _opt.Cli;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try { var f = Path.Combine(dir.Trim('"'), "arduino-cli.exe"); if (File.Exists(f)) return f; } catch { }
        }
        string[] ide =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Arduino IDE"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Arduino IDE"),
        ];
        return ide.Select(d => Path.Combine(d, "resources", "app", "lib", "backend", "resources", "arduino-cli.exe")).FirstOrDefault(File.Exists);
    }

    /// <summary>Tim thu muc "sketches" o thu muc exe hoac cac thu muc cha (luc chay tu bin\Release\...).</summary>
    static string FindSketchDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var s = Path.Combine(d.FullName, "sketches");
            if (Directory.Exists(s)) return s;
        }
        return Path.Combine(AppContext.BaseDirectory, "sketches");
    }
}
