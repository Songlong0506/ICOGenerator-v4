using System.Net;
using ICOGenerator.Data;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Requirements.Templates;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Documents;

// Rendered preview of one document (file name + HTML body), serialized to camelCase JSON for the
// preview pane.
public record DocumentPreviewVm(string Name, string Html);

public class GetDocumentPreviewQuery
{
    private readonly AppDbContext _db;
    private readonly DocxTemplateWriter _docxWriter;
    private readonly WorkspacePathResolver _workspacePathResolver;
    private readonly ILogger<GetDocumentPreviewQuery> _logger;

    public GetDocumentPreviewQuery(
        AppDbContext db,
        DocxTemplateWriter docxWriter,
        WorkspacePathResolver workspacePathResolver,
        ILogger<GetDocumentPreviewQuery> logger)
    {
        _db = db;
        _docxWriter = docxWriter;
        _workspacePathResolver = workspacePathResolver;
        _logger = logger;
    }

    // Addressed either by DB row Id, or by projectId + workspace-relative path for on-disk-only
    // files (no DB row). Those previously got a fresh random Guid each request so the Id lookup
    // never matched and preview was broken; the path branch fixes that.
    public async Task<DocumentPreviewVm?> ExecuteAsync(Guid id, Guid projectId = default, string? path = null)
    {
        if (!string.IsNullOrWhiteSpace(path))
            return await PreviewWorkspaceFileAsync(projectId, path);

        var doc = await _db.ProjectDocuments
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id);

        if (doc == null)
            return null;

        var html = BuildHtml(doc.FilePath, doc.Content);

        if (string.IsNullOrWhiteSpace(html))
            html = "<p class=\"doc-empty\">No document yet</p>";

        return new DocumentPreviewVm(doc.FileName, html);
    }

    private async Task<DocumentPreviewVm?> PreviewWorkspaceFileAsync(Guid projectId, string relativePath)
    {
        // Chỉ cần Id + Name (thư mục workspace): không kéo các cột JSON lớn của Project.
        var project = await _db.Projects.AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => new { x.Id, x.Name })
            .FirstOrDefaultAsync();
        if (project == null)
            return null;

        var workspacePath = _workspacePathResolver.GetProjectWorkspacePath(
            WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name));

        string fullPath;
        try
        {
            // The path is client-supplied, so enforce workspace containment (rejects any
            // '..'/symlink escape) before touching the filesystem.
            fullPath = _workspacePathResolver.GetSafeFullPath(workspacePath, relativePath);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (!File.Exists(fullPath))
            return null;

        var content = ReadWorkspaceContent(fullPath);
        var html = IsMarkdown(fullPath) ? RenderMarkdown(content) : BuildHtml(fullPath, content);

        if (string.IsNullOrWhiteSpace(html))
            html = "<p class=\"doc-empty\">No document yet</p>";

        return new DocumentPreviewVm(Path.GetFileName(fullPath), html);
    }

    private const int PreviewChars = 12000;

    // Tài liệu .md trong workspace (bản kiến trúc kèm Database Design, báo cáo review/test) là thứ người duyệt
    // phải đọc TRỌN ở cổng duyệt, nên trần rộng hơn hẳn file code; trần này chỉ chặn file bất thường.
    private const int MarkdownPreviewChars = 200_000;

    // DisableHtml: nội dung do model viết và trang gán vào innerHTML — HTML thô phải hiện ra như chữ.
    private static readonly MarkdownPipeline MarkdownPreviewPipeline =
        new MarkdownPipelineBuilder().UsePipeTables().DisableHtml().Build();

    private static bool IsMarkdown(string path) =>
        Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase);

    internal static string RenderMarkdown(string content)
    {
        var document = Markdown.Parse(content, MarkdownPreviewPipeline);

        // DisableHtml không chặn được liên kết "javascript:" và ảnh trỏ ra ngoài: chỉ giữ liên kết http(s) và neo
        // trong trang, còn lại bỏ đích (chữ vẫn hiện).
        foreach (var link in document.Descendants<LinkInline>())
        {
            var url = link.Url ?? string.Empty;
            var safe = !link.IsImage
                       && (url.StartsWith('#')
                           || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                           || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
            if (!safe)
                link.Url = string.Empty;
        }

        // Autolink (<scheme:...>) là một loại inline riêng, cũng nhận mọi scheme.
        foreach (var link in document.Descendants<AutolinkInline>())
        {
            if (!link.IsEmail
                && !link.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && !link.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                link.Url = string.Empty;
        }

        return document.ToHtml(MarkdownPreviewPipeline);
    }

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".css", ".csv", ".html", ".htm", ".js", ".json", ".md", ".sql", ".txt", ".xml", ".yml", ".yaml"
    };

    // Mirrors the dashboard's preview rules: .docx is rendered from the file by BuildHtml (so the
    // returned content is unused); text files are read; anything else gets a "no preview" note.
    private string ReadWorkspaceContent(string fullPath)
    {
        var extension = Path.GetExtension(fullPath);
        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        if (!TextExtensions.Contains(extension))
            return $"Preview is not available for binary file: {Path.GetFileName(fullPath)}";

        try
        {
            // Chỉ đọc đủ trần (+1 để biết còn nữa không) thay vì cả file — preview không bao giờ hiện
            // quá ngần đó. StreamReader mặc định = cùng cách dò encoding/BOM với File.ReadAllText.
            var limit = IsMarkdown(fullPath) ? MarkdownPreviewChars : PreviewChars;
            using var reader = new StreamReader(fullPath);
            var buffer = new char[limit + 1];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            return read > limit
                ? new string(buffer, 0, limit) + "\n...[truncated]"
                : new string(buffer, 0, read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read workspace file {FilePath} for preview.", fullPath);
            return $"Preview unavailable ({Path.GetFileName(fullPath)}): {ex.Message}";
        }
    }

    private string BuildHtml(string? filePath, string content)
    {
        if (!string.IsNullOrWhiteSpace(filePath)
            && filePath.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
            && File.Exists(filePath))
        {
            try
            {
                return _docxWriter.ExtractHtml(filePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
            {
                // Fall back to stored plain-text if the file can't be read/parsed. Narrowed from a
                // bare catch (which hid every failure) and logged so a corrupt .docx is diagnosable.
                _logger.LogWarning(ex, "Could not extract HTML from document {FilePath}; falling back to stored content.", filePath);
            }
        }

        return RenderPlainText(content);
    }

    private static string RenderPlainText(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return "";

        var encoded = WebUtility.HtmlEncode(content)
            .Replace("\r\n", "\n")
            .Replace("\n", "<br>");

        return "<p>" + encoded + "</p>";
    }
}
