using System.IO.Ports;
using System.Text;

namespace EspRemoteFlash;

/// <summary>
/// Giu cong COM: mo, doc tung dong, tu mo lai khi ESP reset / rut ra cam lai.
/// Giong mot "service" chay nen ben Android: vong lap rieng, ban su kien ra ngoai.
/// </summary>
sealed class SerialBridge : IDisposable
{
    public string? PreferredPort { get; private set; }   // null = tu chon cong dau tien tim thay
    public int Baud { get; private set; } = 115200;

    public SerialBridge(string? port, int baud) { PreferredPort = port; Baud = baud; }

    public static readonly int[] Bauds = [9600, 19200, 38400, 57600, 74880, 115200, 230400, 460800, 921600];

    /// <summary>Doi cong / baud dang chay: dong cong hien tai, vong lap tu mo lai voi cau hinh moi.</summary>
    public void Reconfigure(string? port, int baud)
    {
        PreferredPort = port;
        Baud = baud;
        _lastSys = null;
        _reconfig = true;
        lock (_lock) { if (port != null && port != CurrentPort) CurrentPort = null; try { _port?.Close(); } catch { } }
        Report($"Đổi cấu hình: {(port ?? "tự chọn cổng")} @ {baud}");
    }

    public string? CurrentPort { get; private set; }
    public bool IsOpen { get { lock (_lock) return _port?.IsOpen == true; } }

    public event Action<string>? Line;          // 1 dong serial tu ESP
    public event Action<string>? Sys;           // thong bao cua app (mo/mat cong...)
    public event Action? StatusChanged;

    readonly object _lock = new();
    readonly CancellationTokenSource _cts = new();
    SerialPort? _port;
    string? _lastSys;
    volatile bool _paused;
    volatile bool _reconfig;   // vua doi cong/baud: dong cong co chu dich, khong bao "mat ket noi"

    public void Start() => _ = Task.Run(() => LoopAsync(_cts.Token));

    /// <summary>Nha cong COM cho arduino-cli dung (1 cong chi 1 chuong trinh mo duoc). Cho toi khi nha xong.</summary>
    public async Task PauseAsync()
    {
        _paused = true;
        lock (_lock) { try { _port?.Close(); } catch { } }
        for (int i = 0; i < 50; i++)
        {
            lock (_lock) if (_port == null) return;
            await Task.Delay(100);
        }
    }

    /// <summary>Cho phep mo lai cong; vong lap se tu mo (va thu lai neu ESP dang reset).</summary>
    public void Resume()
    {
        _lastSys = null;
        _paused = false;
    }

    /// <summary>Gui 1 dong xuong ESP. Tra false neu cong chua mo.</summary>
    public bool WriteLine(string text)
    {
        lock (_lock)
        {
            if (_port is not { IsOpen: true }) return false;
            try { _port.Write(text + "\n"); return true; }
            catch { return false; }
        }
    }

    // Chi bao 1 lan cho moi thong bao giong nhau, tranh spam khi dang cho cam ESP.
    void Report(string msg)
    {
        if (msg == _lastSys) return;
        _lastSys = msg;
        Sys?.Invoke(msg);
    }

    /// <summary>Cac cong COM dang co + ten de hieu tu Device Manager (vd "USB-Enhanced-SERIAL CH343 (COM6)").</summary>
    public static List<(string Port, string Name)> ListPorts()
    {
        var friendly = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
            foreach (var o in s.Get())
                if (o["Name"] is string n && System.Text.RegularExpressions.Regex.Match(n, @"\((COM\d+)\)") is { Success: true } m)
                    friendly[m.Groups[1].Value] = n;
        }
        catch { }
        return SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => int.TryParse(p.AsSpan(3), out var k) ? k : 999)
            .Select(p => (p, friendly.GetValueOrDefault(p, p))).ToList();
    }

    string? PickPort()
    {
        var names = SerialPort.GetPortNames();
        if (PreferredPort != null)
            return names.Contains(PreferredPort, StringComparer.OrdinalIgnoreCase) ? PreferredPort : null;
        if (CurrentPort != null && names.Contains(CurrentPort)) return CurrentPort;
        return names.OrderBy(n => n).FirstOrDefault();
    }

    async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (_paused)
            {
                await DelayAsync(100, ct);
                continue;
            }

            var name = PickPort();
            _reconfig = false;
            if (name == null)
            {
                Report(PreferredPort != null ? $"Chưa thấy {PreferredPort}, chờ cắm ESP..." : "Không thấy cổng COM nào, chờ cắm ESP...");
                await DelayAsync(300, ct);
                continue;
            }

            try
            {
                // DTR/RTS = false: khong keo chan EN/IO0, mo cong khong lam ESP reset.
                var p = new SerialPort(name, Baud) { DtrEnable = false, RtsEnable = false };
                p.Open();
                lock (_lock) { _port = p; CurrentPort = name; }
                Report($"Đã mở {name} @ {Baud}");
                StatusChanged?.Invoke();
                await ReadLoopAsync(p, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (!_paused && !_reconfig) { Report($"Không mở/đọc được {name}: {ex.Message}"); }
            catch { } // dong cong co chu dich (PauseAsync / Reconfigure) -> khong bao loi
            finally
            {
                lock (_lock) { try { _port?.Dispose(); } catch { } _port = null; }
                StatusChanged?.Invoke();
            }

            if (ct.IsCancellationRequested) break;
            if (_paused) continue;
            if (_reconfig) { _reconfig = false; continue; }
            Report($"Mất kết nối {name}, đang thử mở lại...");
            // Sau khi nap, ESP reset: thu lai nhanh de bat duoc log khoi dong.
            await DelayAsync(300, ct);
        }
    }

    async Task ReadLoopAsync(SerialPort p, CancellationToken ct)
    {
        var stream = p.BaseStream;
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[4096];
        var chars = new char[8192];
        var sb = new StringBuilder();
        using var reg = ct.Register(() => { try { p.Close(); } catch { } });

        while (true)
        {
            int n = await stream.ReadAsync(bytes.AsMemory(), ct); // rut day -> IOException -> vong ngoai mo lai
            if (n <= 0) return;
            int c = decoder.GetChars(bytes, 0, n, chars, 0);
            for (int i = 0; i < c; i++)
            {
                char ch = chars[i];
                if (ch == '\n' || sb.Length >= 2000)
                {
                    Line?.Invoke(sb.ToString().TrimEnd('\r'));
                    sb.Clear();
                    if (ch == '\n') continue;
                }
                sb.Append(ch);
            }
        }
    }

    static async Task DelayAsync(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); } catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        lock (_lock) { try { _port?.Dispose(); } catch { } }
    }
}
