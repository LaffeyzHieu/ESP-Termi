using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EspRemoteFlash;

/// <summary>Cai dat luu o %LocalAppData%\EspRemoteFlash\settings.json (hien chi co ma PIN).</summary>
sealed class Settings
{
    public string Pin { get; set; } = "";
    /// <summary>Cong / baud chon tu dien thoai (null = tu chon cong). --port / --baud tren dong lenh duoc uu tien.</summary>
    public string? Port { get; set; }
    public int? Baud { get; set; }

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EspRemoteFlash");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        Settings s;
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { s = new(); }
        if (s.Pin.Length != 6 || !s.Pin.All(char.IsAsciiDigit)) { s.Pin = NewPin(); s.Save(); }
        return s;
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static string NewPin() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
}

enum PinResult { Ok, Wrong, Blocked }

/// <summary>
/// Kiem tra ma PIN. Sai 5 lan lien tiep tu 1 IP -> khoa IP do 60 giay (chong do thu 1 trieu ma).
/// </summary>
sealed class PinGuard(Settings settings)
{
    const int MaxFails = 5;
    static readonly TimeSpan BlockFor = TimeSpan.FromSeconds(60);

    readonly ConcurrentDictionary<IPAddress, (int Fails, DateTime BlockedUntil)> _ips = new();

    public PinResult Check(IPAddress? ip, string? pin)
    {
        ip ??= IPAddress.None;
        var now = DateTime.UtcNow;
        var st = _ips.GetValueOrDefault(ip);
        if (st.BlockedUntil > now) return PinResult.Blocked;

        // So sanh thoi gian co dinh: khong lo ma qua do thoi gian tra loi.
        bool ok = pin != null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(pin.Trim()), Encoding.UTF8.GetBytes(settings.Pin));
        if (ok) { _ips.TryRemove(ip, out _); return PinResult.Ok; }

        int fails = st.Fails + 1;
        _ips[ip] = fails >= MaxFails ? (0, now + BlockFor) : (fails, DateTime.MinValue);
        return fails >= MaxFails ? PinResult.Blocked : PinResult.Wrong;
    }

    public static bool IsLoopback(IPAddress? ip) => ip != null && IPAddress.IsLoopback(ip);
}
