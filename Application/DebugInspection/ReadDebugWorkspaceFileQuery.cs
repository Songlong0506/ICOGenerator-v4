using System.Text;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: đọc một file văn bản trong workspace của dự án (Product Brief .md/.docx đã render, AI Design
/// Spec, <c>poc-demo.html</c>, <c>poc-history/</c>, code trong <c>src/</c>…), theo cửa sổ ký tự. File nhị
/// phân (vd .docx) chỉ trả kích thước — nội dung chữ của tài liệu nằm ở DB, đọc qua <see cref="GetDebugDocumentQuery"/>.
/// </summary>
public class ReadDebugWorkspaceFileQuery
{
    private const long MaxFileBytes = 20 * 1024 * 1024;
    private const int BinarySniffBytes = 8_000;

    private readonly DebugWorkspaceAccess _access;

    public ReadDebugWorkspaceFileQuery(DebugWorkspaceAccess access) => _access = access;

    public async Task<DebugWorkspaceFileContent> ExecuteAsync(
        Guid projectId, string? area, string path, int offset, int maxChars, CancellationToken cancellationToken = default)
    {
        var root = await _access.ResolveRootAsync(projectId, area, cancellationToken);
        if (root == null)
            return DebugWorkspaceFileContent.Failed(path, "Project not found or unknown area.");

        string full;
        try
        {
            full = _access.GetSafePath(root, path);
        }
        catch (InvalidOperationException)
        {
            return DebugWorkspaceFileContent.Failed(path, "Path is outside the project workspace.");
        }

        if (DebugWorkspaceAccess.IsHidden(root, full, isDirectory: false))
            return DebugWorkspaceFileContent.Failed(path, "This file is not exposed (VCS metadata, build output or a likely secret).");
        if (!File.Exists(full))
            return DebugWorkspaceFileContent.Failed(path, "File not found.");

        var info = new FileInfo(full);
        if (info.Length > MaxFileBytes)
            return DebugWorkspaceFileContent.Failed(path, $"File is too large ({info.Length} bytes).", info.Length);

        var bytes = await File.ReadAllBytesAsync(full, cancellationToken);
        if (bytes.AsSpan(0, Math.Min(bytes.Length, BinarySniffBytes)).IndexOf((byte)0) >= 0)
            return DebugWorkspaceFileContent.Failed(path, "Binary file; content not returned.", info.Length);

        var text = Encoding.UTF8.GetString(bytes);
        if (text.Length > 0 && text[0] == '﻿')
            text = text[1..];

        return new DebugWorkspaceFileContent(
            path, info.Length, info.LastWriteTimeUtc, null, DebugTextWindow.Create(text, offset, maxChars));
    }
}

public sealed record DebugWorkspaceFileContent(
    string Path, long Bytes, DateTime? LastWriteUtc, string? Error, DebugTextWindow? Content)
{
    public static DebugWorkspaceFileContent Failed(string path, string error, long bytes = 0) =>
        new(path, bytes, null, error, null);
}
