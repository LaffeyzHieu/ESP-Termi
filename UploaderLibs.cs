using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EspRemoteFlash;

/// <summary>Thu vien Arduino: tim, liet ke, cai (qua arduino-cli), va goi y khi code thieu file .h.</summary>
sealed partial class Uploader
{
    public sealed record LibInfo(string Name, string Version, string Author, string Sentence, string[] Includes);

    // Ten thu vien Arduino: chu, so, cach, _ - . ( ) — du de khong chen tham so la vao arduino-cli.
    [GeneratedRegex(@"^[A-Za-z0-9 _.\-()]{1,80}$")]
    private static partial Regex LibNameRx();
    public static bool ValidLibName(string? n) => n != null && LibNameRx().IsMatch(n);

    List<string> BaseArgs()
    {
        var cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".arduinoIDE", "arduino-cli.yaml");
        return File.Exists(cfg) ? ["--config-file", cfg] : [];
    }

    /// <summary>Chay arduino-cli, lay stdout (khong day log ve client). Dung cho lenh chi doc: lib search / lib list.</summary>
    async Task<(int Code, string Out)> CaptureCliAsync(List<string> args, int timeoutSec = 90)
    {
        if (FindCli() is not { } cli) return (-1, "");
        var psi = new ProcessStartInfo(cli)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in BaseArgs().Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, ""); }
        return (p.ExitCode, await outTask);
    }

    /// <summary>Tim thu vien theo tu khoa (ten, mo ta, ten file .h). Toi da 30 ket qua.</summary>
    public async Task<List<LibInfo>> SearchLibsAsync(string query)
    {
        var (code, json) = await CaptureCliAsync(["lib", "search", query, "--format", "json"]);
        if (code != 0 || json.Length == 0) return [];
        var list = new List<LibInfo>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("libraries", out var libs) || libs.ValueKind != JsonValueKind.Array) return [];
        foreach (var l in libs.EnumerateArray())
        {
            var latest = l.TryGetProperty("latest", out var lt) ? lt : default;
            string S(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
            // provides_includes nam trong ban phat hanh moi nhat (releases[version]).
            string[] includes = [];
            var ver = S(latest, "version");
            if (l.TryGetProperty("releases", out var rels) && rels.ValueKind == JsonValueKind.Object
                && rels.TryGetProperty(ver, out var rel) && rel.TryGetProperty("provides_includes", out var inc) && inc.ValueKind == JsonValueKind.Array)
                includes = inc.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray();
            list.Add(new LibInfo(l.GetProperty("name").GetString() ?? "", ver, S(latest, "author"), S(latest, "sentence"), includes));
        }
        // arduino-cli tra ve theo bang chu cai ("AARUNO" dung truoc "DHT sensor library") -> xep theo do lien quan roi moi cat 30.
        var q = query.Trim();
        var qn = new string(q.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        int Rank(LibInfo l)
        {
            var n = l.Name.ToLowerInvariant();
            var nn = new string(n.Where(char.IsLetterOrDigit).ToArray());
            if (nn == qn) return 0;                                                    // "TinyGPSPlus"
            if (l.Includes.Any(i => string.Equals(i, q, StringComparison.OrdinalIgnoreCase))) return 1; // tim theo "xyz.h"
            if (n.StartsWith(q.ToLowerInvariant())) return 2;                          // "DHT sensor library"
            if (nn.Contains(qn)) return 3;
            if (l.Includes.Any(i => i.Contains(q, StringComparison.OrdinalIgnoreCase))) return 4;
            return 5;                                                                  // chi khop trong mo ta
        }
        return list.OrderBy(Rank).ThenBy(l => l.Name.Length).Take(30).ToList();
    }

    public async Task<List<(string Name, string Version)>> ListInstalledLibsAsync()
    {
        var (code, json) = await CaptureCliAsync(["lib", "list", "--format", "json"]);
        if (code != 0 || json.Length == 0) return [];
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("installed_libraries", out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        return arr.EnumerateArray()
            .Select(x => x.TryGetProperty("library", out var lib) ? lib : default)
            .Where(lib => lib.ValueKind == JsonValueKind.Object)
            .Select(lib => (lib.GetProperty("name").GetString() ?? "", lib.TryGetProperty("version", out var v) ? v.GetString() ?? "" : ""))
            .OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Cai thu vien (dung chung "khoa" voi nap/kiem tra de khong chay song song arduino-cli).</summary>
    public void RequestLibInstall(string name)
    {
        if (!ValidLibName(name)) { _hub.PublishSys($"Tên thư viện không hợp lệ: {name}"); return; }
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) { _hub.PublishSys("Đang bận (nạp/kiểm tra/cài), chờ xong đã"); return; }
        _task = "lib";
        BusyChanged?.Invoke();
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                if (FindCli() is not { } cli) { _hub.PublishSys("Không tìm thấy arduino-cli"); return; }
                _hub.PublishSys($"Cài thư viện '{name}'...");
                int code = await RunCliAsync(cli, [.. BaseArgs(), "lib", "install", name]);
                _hub.PublishSys(code == 0 ? $"Đã cài thư viện '{name}'" : $"Cài '{name}' lỗi (mã {code}) — xem log");
                _hub.Publish(new { t = "lib.installed", name, ok = code == 0, ts = Hub.Now });
            }
            catch (Exception ex) { _hub.PublishSys("Lỗi cài thư viện: " + ex.Message); }
            finally
            {
                _task = null;
                Volatile.Write(ref _busy, 0);
                BusyChanged?.Invoke();
            }
        });
    }

    /// <summary>Sau compile: moi file .h bi thieu -> tim thu vien cung cap dung file do -> {t:"lib.missing"}.</summary>
    async Task SuggestLibrariesAsync(string sketch, List<string> headers)
    {
        foreach (var h in headers)
        {
            // File .h cua chinh sketch (vd "config.h" go sai) thi khong goi y thu vien.
            var file = Path.GetFileName(h);
            List<LibInfo> found;
            try { found = await SearchLibsAsync(Path.GetFileNameWithoutExtension(file)); } catch { continue; }
            // 1) Thu vien khai bao dung file .h nay (provides_includes).
            // 2) Du phong: nhieu thu vien khong khai bao (vd TinyGPSPlus) -> so ten thu vien voi ten file,
            //    bo qua cach/_/- va hoa thuong ("Adafruit_NeoPixel.h" ~ "Adafruit NeoPixel").
            static string Norm(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            var stem = Norm(Path.GetFileNameWithoutExtension(file));
            var exact = found.Where(l => l.Includes.Any(i => string.Equals(i, file, StringComparison.OrdinalIgnoreCase)))
                             .Concat(found.Where(l => Norm(l.Name) == stem))
                             .Select(l => l.Name).Distinct().Take(4).ToList();
            _hub.Publish(new { t = "lib.missing", sketch, header = file, candidates = exact, ts = Hub.Now });
            _hub.PublishSys(exact.Count > 0
                ? $"Thiếu {file} — có thể cài thư viện: {string.Join(", ", exact)}"
                : $"Thiếu {file} — không tìm thấy thư viện nào có file này (kiểm tra lại tên file?)");
        }
    }
}
