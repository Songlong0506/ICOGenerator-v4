using ICOGenerator.Data;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc.Handoff;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Poc;

/// <summary>Các dạng tải gói bàn giao POC ở màn POC Review.</summary>
public enum PocHandoffDownloadKind
{
    UiSpecHtml,
    UiSpecDocx,
    Package
}

/// <summary>
/// File cần trả về. <see cref="IsTemporary"/> = file tạm (zip) mà caller phải xoá sau khi gửi.
/// </summary>
public sealed record PocHandoffDownload(string FilePath, string ContentType, string DownloadFileName, bool IsTemporary);

/// <summary>
/// Gói bàn giao của bản demo (đặc tả UI, token, bản đồ component — xem <see cref="PocHandoffService"/>) để BA/dev tải về
/// từ màn POC Review: đặc tả UI dạng HTML hoặc Word, hoặc cả thư mục nén zip. Dựng gói khi chưa có hoặc đặc tả đã đổi
/// sau lần dựng trước. Null khi dự án không tồn tại hoặc bản demo không có đặc tả màn hình (định dạng html).
/// </summary>
public class GetPocHandoffQuery
{
    private readonly AppDbContext _db;
    private readonly PocHandoffService _handoff;
    private readonly ImplementationSourcePackager _packager;

    public GetPocHandoffQuery(AppDbContext db, PocHandoffService handoff, ImplementationSourcePackager packager)
    {
        _db = db;
        _handoff = handoff;
        _packager = packager;
    }

    public async Task<PocHandoffDownload?> ExecuteAsync(Guid projectId, PocHandoffDownloadKind kind, CancellationToken cancellationToken = default)
    {
        var project = await _db.Projects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new { p.Id, p.Name })
            .FirstOrDefaultAsync(cancellationToken);
        if (project == null)
            return null;
        if (!await _handoff.EnsureCurrentAsync(project.Id, project.Name, cancellationToken))
            return null;

        var folder = _handoff.FolderPath(project.Id, project.Name);
        var baseName = WorkspacePathResolver.MakeSafeFolderName(project.Name);
        switch (kind)
        {
            case PocHandoffDownloadKind.UiSpecHtml:
                return Existing(Path.Combine(folder, PocHandoffService.UiSpecHtmlFile), "text/html", $"{baseName}-ui-spec.html");
            case PocHandoffDownloadKind.UiSpecDocx:
                return Existing(Path.Combine(folder, PocHandoffService.UiSpecDocxFile),
                    "application/vnd.openxmlformats-officedocument.wordprocessingml.document", $"{baseName}-ui-spec.docx");
            default:
                var zip = await _packager.CreateArchiveAsync(folder);
                return zip == null ? null : new PocHandoffDownload(zip, "application/zip", $"{baseName}-poc-handoff.zip", IsTemporary: true);
        }
    }

    private static PocHandoffDownload? Existing(string path, string contentType, string downloadName) =>
        File.Exists(path) ? new PocHandoffDownload(path, contentType, downloadName, IsTemporary: false) : null;
}
