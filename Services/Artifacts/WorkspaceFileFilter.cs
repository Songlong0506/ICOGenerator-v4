using System.IO.Enumeration;

namespace ICOGenerator.Services.Artifacts;

/// <summary>
/// Single source of truth for "regenerable" directories — dependency installs, build output and VCS
/// metadata (node_modules, bin, obj, .git, .vs) — that the app must never surface as project artifacts.
/// Shared by everything that walks a workspace tree (source packaging, the agent dashboard's document
/// loader, and the agent's own ListFiles/SearchFiles tools) so a built project's tens of thousands of
/// node_modules/bin/obj files are never enumerated, read into memory, or shown.
/// </summary>
public static class WorkspaceFileFilter
{
    // Matched per path segment, so nested copies (e.g. a sub-package's own node_modules) are skipped too.
    public static readonly IReadOnlySet<string> RegenerableDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", ".git", ".vs"
    };

    /// <summary>
    /// True when <paramref name="fullPath"/> sits under a regenerable directory anywhere between
    /// <paramref name="rootPath"/> and the file itself.
    /// </summary>
    public static bool IsInRegenerableDirectory(string rootPath, string fullPath)
    {
        var relative = Path.GetRelativePath(rootPath, fullPath);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Skip the last segment: it's the file name, not a directory.
        for (var i = 0; i < segments.Length - 1; i++)
            if (RegenerableDirectories.Contains(segments[i]))
                return true;

        return false;
    }

    /// <summary>
    /// Như <c>Directory.EnumerateFiles(rootPath, searchPattern, SearchOption.AllDirectories)</c> (cùng cách
    /// khớp mẫu, cùng thứ tự, cùng đường dẫn trả về) nhưng KHÔNG ĐI VÀO các thư mục tái sinh được. Lọc sau
    /// khi liệt kê như trước thì vẫn phải duyệt hết node_modules/bin/obj (hàng chục nghìn mục sau một lần
    /// <c>npm install</c>) chỉ để bỏ đi — cắt nhánh ngay khi gặp thư mục là bỏ hẳn phần duyệt đó.
    /// </summary>
    public static IEnumerable<string> EnumerateFiles(string rootPath, string searchPattern = "*")
    {
        var expression = FileSystemName.TranslateWin32Expression(searchPattern);
        var ignoreCase = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

        // Tuỳ chọn giống hệt Directory.EnumerateFiles bản có SearchOption (EnumerationOptions.Compatible):
        // không bỏ file ẩn/hệ thống, lỗi quyền truy cập vẫn ném ra như cũ.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            MatchType = MatchType.Win32
        };

        return new FileSystemEnumerable<string>(rootPath, (ref FileSystemEntry entry) => entry.ToSpecifiedFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                !entry.IsDirectory && FileSystemName.MatchesWin32Expression(expression, entry.FileName, ignoreCase),
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                !RegenerableDirectories.Contains(entry.FileName.ToString())
        };
    }
}
