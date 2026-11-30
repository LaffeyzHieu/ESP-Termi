using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace EspRemoteFlash;

/// <summary>
/// Buoc 3: nha cong COM -> arduino-cli compile --upload -> mo lai cong.
/// Log cua arduino-cli duoc day ve client dang {t:"build"}.
/// </summary>
sealed partial class Uploader
{
    readonly SerialBridge _bridge;
    readonly Hub _hub;
    readonly Options _opt;
    int _busy;

    public bool Busy => Volatile.Read(ref _busy) == 1;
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

    public void Request(string? sketch)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            _hub.PublishSys("Đang nạp rồi, chờ xong đã");
            return;
        }
        BusyChanged?.Invoke();
        _ = Task.Run(async () =>
        {
            try { await RunAsync(sketch); }
            catch (Exception ex) { _hub.PublishSys("Lỗi khi nạp: " + ex.Message); }
            finally
            {
                _bridge.Resume();
                Volatile.Write(ref _busy, 0);
                BusyChanged?.Invoke();
            }
        });
    }

    async Task RunAsync(string? sketch)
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
        var port = _bridge.CurrentPort ?? _opt.Port;
        if (port == null) { _hub.PublishSys("Chưa có cổng COM nào, cắm ESP trước đã"); return; }

        _hub.PublishSys($"Nạp '{name}' lên {port} ({_opt.Fqbn}) — nhả cổng COM...");
        await _bridge.PauseAsync();

        var args = new List<string>();
        var cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".arduinoIDE", "arduino-cli.yaml");
        if (File.Exists(cfg)) args.AddRange(["--config-file", cfg]); // dung chung core/thu vien voi Arduino IDE
        args.AddRange(["compile", "--upload", "-p", port, "--fqbn", _opt.Fqbn, Path.Combine(SketchDir, name)]);

        // arduino-cli khong in gi trong luc compile -> bao truoc de khoi tuong bi treo.
        _hub.PublishSys("Đang compile... (sketch mới / vừa sửa nhiều có thể mất 1–3 phút)");
        var sw = Stopwatch.StartNew();
        int code = await RunCliAsync(cli, args);
        if (code == 0)
            _hub.PublishSys($"Nạp xong sau {sw.Elapsed.TotalSeconds:0.0}s, mở lại {port}...");
        else
            _hub.PublishSys($"Nạp lỗi (mã {code}). Nếu code cũ làm treo/nóng ESP: giữ nút BOOT rồi cắm lại USB, sau đó bấm Nạp lại.");
    }

    async Task<int> RunCliAsync(string cli, List<string> args)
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
        void OnLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            // esptool in ~60 dong "Writing at ... 37.5%": chi gui moi 10% cho do spam.
            if (line.StartsWith("Writing at") && PercentRx().Match(line) is { Success: true } m)
            {
                int dec = (int)double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) / 10;
                if (dec == lastDecile) return;
                lastDecile = dec;
            }
            _hub.PublishBuild(line.TrimEnd());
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
