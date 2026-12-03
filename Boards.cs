using System.Text.RegularExpressions;

namespace EspRemoteFlash;

/// <summary>
/// Board cho tung sketch: luu "default_fqbn" trong sketches\&lt;ten&gt;\sketch.yaml (dinh dang chuan cua arduino-cli,
/// Arduino IDE 2 cung doc duoc). Sketch khong co sketch.yaml -> dung --fqbn mac dinh cua app.
/// </summary>
static partial class Boards
{
    public sealed record Preset(string Id, string Label, string Fqbn);

    /// <summary>Cac board hay dung. Dien thoai hien thanh menu; "khac" thi go FQBN tu do.</summary>
    public static readonly Preset[] Presets =
    [
        new("s3", "ESP32-S3 (4MB, mặc định)", "esp32:esp32:esp32s3"),
        new("s3-n16r8", "ESP32-S3 N16R8 (16MB + PSRAM 8MB)", "esp32:esp32:esp32s3:FlashSize=16M,PSRAM=opi,PartitionScheme=app3M_fat9M_16MB"),
        new("s3-supermini", "ESP32-S3 Supermini (USB trực tiếp)", "esp32:esp32:esp32s3:CDCOnBoot=cdc"),
        new("esp32", "ESP32 thường (WROOM / DevKit V1)", "esp32:esp32:esp32"),
    ];

    // vendor:arch:board[:opt=val,opt=val] — chi chu/so/_/-/. -> khong chen duoc ky tu la vao tham so arduino-cli.
    [GeneratedRegex(@"^[A-Za-z0-9_\-]+:[A-Za-z0-9_\-]+:[A-Za-z0-9_\-]+(:[A-Za-z0-9_\-]+=[A-Za-z0-9_\-.]+(,[A-Za-z0-9_\-]+=[A-Za-z0-9_\-.]+)*)?$")]
    private static partial Regex FqbnRx();
    public static bool ValidFqbn(string? f) => f != null && f.Length <= 300 && FqbnRx().IsMatch(f);

    [GeneratedRegex(@"^\s*default_fqbn\s*:\s*(.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex DefaultFqbnRx();

    static string YamlPath(string sketchDir, string name) => Path.Combine(sketchDir, name, "sketch.yaml");

    public static string? Get(string sketchDir, string name)
    {
        try
        {
            var m = DefaultFqbnRx().Match(File.ReadAllText(YamlPath(sketchDir, name)));
            var f = m.Success ? m.Groups[1].Value.Trim('"', '\'') : null;
            return ValidFqbn(f) ? f : null;
        }
        catch { return null; }
    }

    /// <summary>Ghi/xoa default_fqbn, giu nguyen cac dong khac trong sketch.yaml (profiles... neu nguoi dung tu viet).</summary>
    public static void Set(string sketchDir, string name, string? fqbn)
    {
        var path = YamlPath(sketchDir, name);
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        text = DefaultFqbnRx().Replace(text, "").Trim('\r', '\n');
        if (fqbn != null) text = $"default_fqbn: {fqbn}\n" + (text.Length > 0 ? text + "\n" : "");
        if (text.Trim().Length == 0) { if (File.Exists(path)) File.Delete(path); return; }
        File.WriteAllText(path, text);
    }
}
