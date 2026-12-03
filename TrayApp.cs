using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace EspRemoteFlash;

/// <summary>Icon duoi khay: cham xanh = cong COM dang mo, xam = chua co ESP.</summary>
sealed class TrayApp : ApplicationContext
{
    readonly Runtime _rt;
    readonly NotifyIcon _icon;
    readonly ToolStripMenuItem _statusItem, _lanItem, _pinItem;
    readonly SynchronizationContext _ui;
    readonly Icon _iconOn = MakeIcon(Color.FromArgb(29, 158, 117)), _iconOff = MakeIcon(Color.FromArgb(136, 135, 128));

    public TrayApp(Runtime rt)
    {
        _rt = rt;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _statusItem = new ToolStripMenuItem { Enabled = false };
        _lanItem = new ToolStripMenuItem("Copy địa chỉ cho điện thoại");
        _lanItem.DropDownOpening += (_, _) => FillLanMenu();
        _pinItem = new ToolStripMenuItem();
        _pinItem.DropDownItems.Add("Copy mã PIN", null, (_, _) => Copy(_rt.Settings.Pin, "Đã copy mã PIN"));
        _pinItem.DropDownItems.Add("Đổi mã PIN mới", null, (_, _) => NewPin());
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Mở trang điều khiển", null, (_, _) => OpenPage());
        menu.Items.Add(_lanItem);
        menu.Items.Add(_pinItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Thoát", null, (_, _) => ExitThread());

        _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _icon.DoubleClick += (_, _) => OpenPage();

        rt.Bridge.StatusChanged += () => _ui.Post(_ => Refresh(), null);
        rt.Hub.ClientsChanged += () => _ui.Post(_ => Refresh(), null);
        rt.Uploader.BusyChanged += () => _ui.Post(_ => Refresh(), null);
        Refresh();
    }

    void Refresh()
    {
        bool open = _rt.Bridge.IsOpen;
        string port = _rt.Bridge.CurrentPort ?? "chưa có cổng";
        string status = _rt.Uploader.Busy
            ? $"{port} · {_rt.Uploader.Task switch { "compile" => "đang kiểm tra code", "lib" => "đang cài thư viện", _ => "đang nạp code" }} · {_rt.Hub.ClientCount} client"
            : $"{port} · {(open ? "đang mở" : "chưa mở")} · {_rt.Hub.ClientCount} client";
        _icon.Icon = open ? _iconOn : _iconOff;
        _icon.Text = ("EspRemoteFlash\n" + status)[..Math.Min(63, 15 + status.Length)];
        _statusItem.Text = status;
        _pinItem.Text = $"Mã PIN cho điện thoại: {_rt.Settings.Pin}";
        _lanItem.Enabled = !_rt.Opt.LocalOnly;
        if (_rt.Opt.LocalOnly) _lanItem.Text = "Chỉ chạy localhost (--local)";
        FillLanMenu();
    }

    // Lay lai IP moi lan mo menu: cam/rut USB tethering, doi WiFi thi IP doi.
    void FillLanMenu()
    {
        _lanItem.DropDownItems.Clear();
        foreach (var (name, url) in _rt.LanUrls)
            _lanItem.DropDownItems.Add($"{url}   ({name})", null, (_, _) => CopyLan(url));
        if (_lanItem.DropDownItems.Count == 0)
            _lanItem.DropDownItems.Add(new ToolStripMenuItem("Không có mạng LAN") { Enabled = false });
    }

    void OpenPage() => Process.Start(new ProcessStartInfo(_rt.LocalUrl) { UseShellExecute = true });

    void CopyLan(string url) => Copy(url, "Đã copy địa chỉ", url + "\nMở trên trình duyệt điện thoại (cùng WiFi).");

    void Copy(string text, string title, string? body = null)
    {
        Clipboard.SetText(text);
        _icon.ShowBalloonTip(2000, title, body ?? text, ToolTipIcon.Info);
    }

    // Client dang ket noi van giu ket noi; lan ket noi sau phai dung ma moi.
    void NewPin()
    {
        _rt.Settings.Pin = Settings.NewPin();
        _rt.Settings.Save();
        Refresh();
        Copy(_rt.Settings.Pin, "Mã PIN mới (đã copy)");
    }

    static Icon MakeIcon(Color c)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var chip = new SolidBrush(Color.FromArgb(68, 68, 65));
            g.FillRectangle(chip, 6, 6, 20, 20);
            using var pin = new Pen(Color.FromArgb(68, 68, 65), 2);
            for (int i = 10; i <= 22; i += 6)
            {
                g.DrawLine(pin, i, 1, i, 6); g.DrawLine(pin, i, 26, i, 31);
                g.DrawLine(pin, 1, i, 6, i); g.DrawLine(pin, 26, i, 31, i);
            }
            using var dot = new SolidBrush(c);
            g.FillEllipse(dot, 10, 10, 12, 12);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    protected override void ExitThreadCore()
    {
        _icon.Visible = false;
        _icon.Dispose();
        base.ExitThreadCore();
    }
}
