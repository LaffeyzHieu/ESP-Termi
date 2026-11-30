using System.Text;
using System.Text.RegularExpressions;

namespace EspRemoteFlash;

sealed record SketchFile(string Path, string Content);

/// <summary>
/// Doc/ghi sketch nhieu file (.ino + .h/.cpp...) trong thu muc sketches\&lt;ten&gt;\.
/// Moi ten / duong dan tu dien thoai deu bi kiem tra: khong "..", khong o dia, chi duoi file code.
/// </summary>
sealed partial class SketchStore(string root)
{
    public const int MaxFiles = 50, MaxFileBytes = 512 * 1024, MaxTotalBytes = 2 * 1024 * 1024;
    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase) { ".ino", ".h", ".hpp", ".c", ".cpp", ".S" };

    public string Root => root;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,62}$")]
    private static partial Regex NameRx();
    [GeneratedRegex(@"^[A-Za-z0-9_\-][A-Za-z0-9_\-.]{0,99}$")]
    private static partial Regex SegmentRx();

    public static bool ValidName(string? name) => name != null && NameRx().IsMatch(name);

    /// <summary>Duong dan tuong doi kieu "config.h" hoac "src/wifi.cpp" (Arduino bien dich ca thu muc src/).</summary>
    public static bool ValidPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var segs = path.Split('/');
        return segs.Length <= 3
            && segs.All(s => SegmentRx().IsMatch(s) && !s.StartsWith('.') && !s.Contains(".."))
            && Exts.Contains(System.IO.Path.GetExtension(path));
    }

    public List<SketchFile>? Get(string name)
    {
        if (!ValidName(name)) return null;
        var dir = System.IO.Path.Combine(root, name);
        if (!File.Exists(System.IO.Path.Combine(dir, name + ".ino"))) return null;
        return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => System.IO.Path.GetRelativePath(dir, f).Replace('\\', '/'))
            .Where(ValidPath)
            .OrderBy(p => p == name + ".ino" ? "" : p, StringComparer.OrdinalIgnoreCase) // file .ino chinh dung dau
            .Take(MaxFiles)
            .Select(p => new SketchFile(p, File.ReadAllText(System.IO.Path.Combine(dir, p))))
            .ToList();
    }

    /// <summary>
    /// Ghi de ca sketch: file code nao khong co trong danh sach moi thi xoa (de xoa file tren dien thoai cung xoa tren PC).
    /// Tra ve loi (tieng Viet) hoac null neu ok.
    /// </summary>
    public string? Save(string? name, IReadOnlyList<SketchFile> files)
    {
        if (!ValidName(name)) return "Tên sketch chỉ gồm chữ, số, _ và - (tối đa 63 ký tự)";
        if (files.Count == 0 || files.Count > MaxFiles) return $"Sketch phải có 1–{MaxFiles} file";
        if (files.FirstOrDefault(f => !ValidPath(f.Path)) is { } bad) return $"Tên file không hợp lệ: {bad.Path} (chỉ .ino .h .hpp .c .cpp, không dấu cách)";
        if (files.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dup) return $"Trùng file: {dup.Key}";
        if (!files.Any(f => f.Path == name + ".ino")) return $"Thiếu file chính {name}.ino (Arduino bắt buộc trùng tên thư mục)";
        if (files.FirstOrDefault(f => Encoding.UTF8.GetByteCount(f.Content) > MaxFileBytes) is { } big) return $"File quá lớn: {big.Path}";
        if (files.Sum(f => Encoding.UTF8.GetByteCount(f.Content)) > MaxTotalBytes) return "Sketch quá lớn (tối đa 2 MB)";

        var dir = System.IO.Path.Combine(root, name!);
        var full = System.IO.Path.GetFullPath(dir);
        Directory.CreateDirectory(dir);

        var keep = new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var old in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList())
        {
            var rel = System.IO.Path.GetRelativePath(dir, old).Replace('\\', '/');
            if (ValidPath(rel) && !keep.Contains(rel)) File.Delete(old);
        }
        foreach (var f in files)
        {
            var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, f.Path));
            if (!target.StartsWith(full + System.IO.Path.DirectorySeparatorChar)) return $"Đường dẫn không hợp lệ: {f.Path}";
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.WriteAllText(target, f.Content.Replace("\r\n", "\n"));
        }
        return null;
    }
}
