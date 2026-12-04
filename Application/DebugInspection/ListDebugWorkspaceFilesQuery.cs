namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: liệt kê file trong workspace của dự án (đệ quy), bỏ qua thư mục sinh lại được (.git,
/// node_modules, bin, obj…) và file trông như bí mật. Có trần số dòng để một repo đích lớn không làm ngập
/// context; <c>Truncated = true</c> thì gọi lại với <c>path</c> hẹp hơn.
/// </summary>
public class ListDebugWorkspaceFilesQuery
{
    private const int MaxEntries = 1_000;
    private readonly DebugWorkspaceAccess _access;

    public ListDebugWorkspaceFilesQuery(DebugWorkspaceAccess access) => _access = access;

    public async Task<DebugWorkspaceListing?> ExecuteAsync(
        Guid projectId, string? area, string? path, CancellationToken cancellationToken = default)
    {
        var root = await _access.ResolveRootAsync(projectId, area, cancellationToken);
        if (root == null)
            return null;

        var start = _access.GetSafePath(root, path);
        if (!Directory.Exists(start) || DebugWorkspaceAccess.IsHidden(root, start, isDirectory: true))
            return new DebugWorkspaceListing(Path.GetRelativePath(root, start), Exists: false, [], Truncated: false);

        var files = new List<DebugWorkspaceFile>();
        var truncated = false;
        var pending = new Stack<string>();
        pending.Push(start);
        while (pending.Count > 0 && !truncated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            // Không theo symlink/junction ra ngoài gốc: thư mục là liên kết thì bỏ qua cả nhánh.
            foreach (var sub in Directory.EnumerateDirectories(directory).OrderByDescending(d => d, StringComparer.Ordinal))
            {
                var info = new DirectoryInfo(sub);
                if (info.LinkTarget == null && !DebugWorkspaceAccess.IsHidden(root, sub, isDirectory: true))
                    pending.Push(sub);
            }

            foreach (var file in Directory.EnumerateFiles(directory).OrderBy(f => f, StringComparer.Ordinal))
            {
                if (DebugWorkspaceAccess.IsHidden(root, file, isDirectory: false))
                    continue;
                if (files.Count >= MaxEntries)
                {
                    truncated = true;
                    break;
                }

                var info = new FileInfo(file);
                files.Add(new DebugWorkspaceFile(
                    Path.GetRelativePath(root, file).Replace('\\', '/'), info.Length, info.LastWriteTimeUtc));
            }
        }

        return new DebugWorkspaceListing(Path.GetRelativePath(root, start).Replace('\\', '/'), Exists: true, files, truncated);
    }
}

public sealed record DebugWorkspaceListing(string Path, bool Exists, IReadOnlyList<DebugWorkspaceFile> Files, bool Truncated);

public sealed record DebugWorkspaceFile(string Path, long Bytes, DateTime LastWriteUtc);
