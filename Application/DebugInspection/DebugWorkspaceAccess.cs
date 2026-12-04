using ICOGenerator.Data;
using ICOGenerator.Services.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Luật chung của hai query đọc workspace cho debug MCP: tìm thư mục gốc của dự án và quyết định file nào
/// KHÔNG được lộ ra. Chỉ đọc, và chỉ trong thư mục của đúng dự án được hỏi.
/// </summary>
public class DebugWorkspaceAccess
{
    /// <summary>Thư mục workspace của dự án (<c>{RootPath}/{project-key}</c>).</summary>
    public const string WorkspaceArea = "workspace";

    /// <summary>Thư mục biến thể POC thử model (<c>{RootPath}/.poc-variants/{projectId:N}</c>).</summary>
    public const string PocVariantsArea = "poc-variants";

    // Tên file thường chứa bí mật trong repo đích do agent sinh (src/ là git repo thật, có thể có .env,
    // chứng chỉ, khoá SSH). .git bị chặn riêng qua RegenerableDirectories: .git/config có thể giữ URL kèm token.
    private static readonly string[] SecretFileNamePrefixes = [".env", "id_rsa", "id_ed25519", ".npmrc", ".git-credentials"];
    private static readonly HashSet<string> SecretExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pfx", ".p12", ".pem", ".key", ".jks", ".keystore",
    };

    private readonly AppDbContext _db;
    private readonly WorkspacePathResolver _paths;

    public DebugWorkspaceAccess(AppDbContext db, WorkspacePathResolver paths)
    {
        _db = db;
        _paths = paths;
    }

    /// <returns>Đường dẫn tuyệt đối thư mục gốc, hoặc null khi không có dự án / area lạ.</returns>
    public async Task<string?> ResolveRootAsync(Guid projectId, string? area, CancellationToken cancellationToken)
    {
        var name = await _db.Projects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => p.Name)
            .FirstOrDefaultAsync(cancellationToken);
        if (name == null)
            return null;

        area = string.IsNullOrWhiteSpace(area) ? WorkspaceArea : area.Trim().ToLowerInvariant();
        return area switch
        {
            WorkspaceArea => _paths.GetProjectWorkspacePath(WorkspacePathResolver.GetWorkspaceFolder(projectId, name)),
            // Gốc của mọi biến thể dự án này = cha của thư mục một biến thể bất kỳ.
            PocVariantsArea => Path.GetDirectoryName(_paths.GetPocVariantPath(projectId, Guid.Empty))!,
            _ => null,
        };
    }

    /// <summary>
    /// Đường dẫn tuyệt đối an toàn bên trong <paramref name="root"/>; ném <see cref="InvalidOperationException"/>
    /// nếu thoát ra ngoài. Ngoài kiểm tra chuỗi của <see cref="WorkspacePathResolver.GetSafeFullPath"/>, còn
    /// từ chối khi BẤT KỲ thành phần nào giữa gốc và đích là symlink/junction: hàm kia chỉ resolve thành phần
    /// sâu nhất, nên <c>link-to-etc/passwd</c> (link ở thư mục cha) vẫn lọt — mà repo đích là git repo thật,
    /// một lần checkout là có thể sinh symlink.
    /// </summary>
    public string GetSafePath(string root, string? relativePath)
    {
        root = Path.GetFullPath(root);
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Trim() is "." or "/" or "\\")
            return root;

        var full = _paths.GetSafeFullPath(root, relativePath.Trim().TrimStart('/', '\\'));
        var current = root;
        foreach (var segment in Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.Exists && info.LinkTarget != null)
                throw new InvalidOperationException("Invalid file path (goes through a symbolic link).");
        }

        return full;
    }

    /// <summary>True khi file/thư mục nằm dưới .git, node_modules, bin, obj… hoặc trông như file bí mật.</summary>
    public static bool IsHidden(string root, string fullPath, bool isDirectory)
    {
        var relative = Path.GetRelativePath(root, fullPath);
        if (relative == ".")
            return false;

        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var directoryCount = isDirectory ? segments.Length : segments.Length - 1;
        for (var i = 0; i < directoryCount; i++)
            if (WorkspaceFileFilter.RegenerableDirectories.Contains(segments[i]))
                return true;

        if (isDirectory)
            return false;

        var fileName = segments[^1];
        return SecretExtensions.Contains(Path.GetExtension(fileName))
            || SecretFileNamePrefixes.Any(p => fileName.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }
}
