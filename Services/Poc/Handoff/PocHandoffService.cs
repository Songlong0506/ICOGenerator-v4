using System.Text;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Requirements.Templates;
using Markdig;

namespace ICOGenerator.Services.Poc.Handoff;

/// <summary>Gói bàn giao đã dựng trên đĩa: thư mục, dựng từ bản đã duyệt hay bản hiện tại, các file.</summary>
public sealed record PocHandoffPackage(
    string FolderRelativePath,
    bool Approved,
    DateTime? ApprovedAtUtc,
    IReadOnlyList<PocHandoffScreen> Screens,
    IReadOnlyList<string> Files);

/// <summary>Một màn trong gói: tên đúng bản thiết kế + route gợi ý (slug — cũng là tiền tố khoá khối của màn).</summary>
public sealed record PocHandoffScreen(string Name, string Route, int Blocks);

/// <summary>
/// GÓI BÀN GIAO giao diện từ bản demo dựng theo đặc tả màn hình — thứ dev và BA nhận để làm ĐÚNG như POC mà không
/// phải đoán từ HTML: đặc tả giao diện từng màn (Markdown/HTML/.docx), đặc tả màn hình gốc, design token
/// (CSS/SCSS/JSON), bản đồ component sang thư viện UI của ứng dụng thật và chính bản demo.
///
/// <para>
/// <b>Khoá phiên bản khi duyệt.</b> Lúc cổng POC được duyệt, <c>poc-screens.json</c> được chép thành
/// <c>poc-screens.approved.json</c> (<see cref="LockApprovedAsync"/>): Architecture/Implementation và nút tải gói đọc
/// ĐÚNG bản đã duyệt, không phải bản ai đó vá sau. Lượt dựng POC mới gỡ khoá (<see cref="ClearApproval"/>) —
/// bản đã duyệt nói về bản demo sắp bị thay. Bản demo viết HTML (không có đặc tả) không có gói: mọi hàm trả null.
/// </para>
/// Gói dựng TẤT ĐỊNH từ đặc tả + bản thiết kế, nên dựng lại bao nhiêu lần cũng ra cùng nội dung — không cần cache.
/// </summary>
public class PocHandoffService
{
    public const string FolderRelativePath = "04_Implementation/handoff";
    public const string ApprovedSpecRelativePath = "04_Implementation/poc-screens.approved.json";

    public const string ReadmeFile = "README.md";
    public const string UiSpecMarkdownFile = "ui-spec.md";
    public const string UiSpecHtmlFile = "ui-spec.html";
    public const string UiSpecDocxFile = "ui-spec.docx";
    public const string ScreenSpecFile = "poc-screens.json";
    public const string TokensCssFile = "design-tokens.css";
    public const string TokensScssFile = "_design-tokens.scss";
    public const string TokensJsonFile = "design-tokens.json";
    public const string ComponentMapFile = "component-map.json";
    public const string DemoFile = "poc-demo.html";

    // DisableHtml: tên màn, nhãn, dữ liệu mẫu trong đặc tả là chữ do model viết — HTML thô trong đó phải hiện ra
    // đúng như chữ, không được thành thẻ trong trang tải về.
    private static readonly MarkdownPipeline HtmlPipeline = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().DisableHtml().Build();

    private readonly PocBlueprintSource _blueprints;
    private readonly WorkspacePathResolver _paths;
    private readonly string _shellDirectory;
    private readonly ILogger<PocHandoffService> _logger;

    public PocHandoffService(
        PocBlueprintSource blueprints,
        WorkspacePathResolver paths,
        IHostEnvironment environment,
        ILogger<PocHandoffService> logger)
        : this(blueprints, paths, PocShell.DirectoryPath(environment.ContentRootPath), logger)
    {
    }

    internal PocHandoffService(
        PocBlueprintSource blueprints,
        WorkspacePathResolver paths,
        string shellDirectory,
        ILogger<PocHandoffService> logger)
    {
        _blueprints = blueprints;
        _paths = paths;
        _shellDirectory = shellDirectory;
        _logger = logger;
    }

    /// <summary>
    /// Chốt đặc tả màn hình hiện tại làm bản ĐÃ DUYỆT rồi dựng gói từ nó. Gọi khi cổng POC được duyệt.
    /// Bản demo không có đặc tả (định dạng html) ⇒ null, không ghi gì.
    /// </summary>
    public async Task<PocHandoffPackage?> LockApprovedAsync(Guid projectId, string projectName, CancellationToken cancellationToken = default)
    {
        var workspace = Workspace(projectId, projectName);
        var current = Path.Combine(workspace, PocSpecStore.RelativePath);
        if (!File.Exists(current))
            return null;
        var approved = Path.Combine(workspace, ApprovedSpecRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(approved)!);
        File.Copy(current, approved, overwrite: true);
        File.SetLastWriteTimeUtc(approved, DateTime.UtcNow);
        return await BuildAsync(projectId, projectName, cancellationToken);
    }

    /// <summary>Gỡ khoá + gói cũ — lượt dựng POC mới làm bản đã duyệt hết hiệu lực.</summary>
    public void ClearApproval(Guid projectId, string projectName)
    {
        var workspace = Workspace(projectId, projectName);
        var approved = Path.Combine(workspace, ApprovedSpecRelativePath);
        if (File.Exists(approved))
            File.Delete(approved);
        var folder = Path.Combine(workspace, FolderRelativePath);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    /// <summary>
    /// Dựng (lại) gói từ bản đã duyệt, chưa duyệt thì từ bản hiện tại. Null khi bản demo không có đặc tả màn hình
    /// hoặc không có bản thiết kế UX dựng được — khi đó không có gì để bàn giao ngoài chính bản demo.
    /// </summary>
    public async Task<PocHandoffPackage?> BuildAsync(Guid projectId, string projectName, CancellationToken cancellationToken = default)
    {
        var workspace = Workspace(projectId, projectName);
        var approvedPath = Path.Combine(workspace, ApprovedSpecRelativePath);
        var approved = File.Exists(approvedPath);
        var specPath = approved ? approvedPath : Path.Combine(workspace, PocSpecStore.RelativePath);
        if (!File.Exists(specPath))
            return null;

        var spec = await PocSpecStore.ReadAsync(specPath, cancellationToken);
        if (spec == null)
        {
            _logger.LogWarning("POC hand-off skipped for project {ProjectId}: {SpecPath} cannot be read.", projectId, specPath);
            return null;
        }
        var model = new PocSpecModel(await _blueprints.LoadAsync(projectId, null, cancellationToken));
        if (!model.CanRender)
            return null;

        var approvedAt = approved ? File.GetLastWriteTimeUtc(approvedPath) : (DateTime?)null;
        var files = Compose(model, spec, projectName, approvedAt, DateTime.UtcNow);
        var rendering = files.Rendering;

        // Ghi vào thư mục tạm rồi mới thay: hỏng giữa chừng không để lại gói nửa cũ nửa mới.
        var folder = Path.Combine(workspace, FolderRelativePath);
        var staging = folder + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var (name, content) in files.Text)
                await File.WriteAllTextAsync(Path.Combine(staging, name), content, new UTF8Encoding(false), cancellationToken);
            MarkdownDocxWriter.Create(Path.Combine(staging, UiSpecDocxFile),
                new DocxDocumentMeta("UI specification", projectName, approved ? "Approved POC" : "Draft (POC not approved)", DateTime.UtcNow, "ICOGenerator"),
                files.Text[UiSpecMarkdownFile]);
            var demo = Path.Combine(workspace, PocTemplate.MockupRelativePath);
            if (File.Exists(demo))
                File.Copy(demo, Path.Combine(staging, DemoFile), overwrite: true);

            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            Directory.Move(staging, folder);
        }
        catch
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
            throw;
        }

        var screens = model.Blueprint.Screens
            .Select(s => new PocHandoffScreen(s.Name, "/" + PocSpecModel.Slug(s.Name), rendering.Blocks.Count(b => PocSpecModel.SameName(b.Screen, s.Name))))
            .ToList();
        var written = Directory.GetFiles(folder).Select(Path.GetFileName).OfType<string>().OrderBy(f => f, StringComparer.Ordinal).ToList();
        return new PocHandoffPackage(FolderRelativePath, approved, approvedAt, screens, written);
    }

    /// <summary>
    /// Gói trên đĩa còn khớp đặc tả nguồn (bản đã duyệt, chưa duyệt thì bản hiện tại) không — dựng lại khi chưa có
    /// hoặc đặc tả đã ghi sau gói. Trả <c>false</c> khi không có gì để bàn giao. Dùng cho nút tải về: tải nhiều lần
    /// không dựng lại mỗi lần.
    /// </summary>
    public async Task<bool> EnsureCurrentAsync(Guid projectId, string projectName, CancellationToken cancellationToken = default)
    {
        var workspace = Workspace(projectId, projectName);
        var approvedPath = Path.Combine(workspace, ApprovedSpecRelativePath);
        var specPath = File.Exists(approvedPath) ? approvedPath : Path.Combine(workspace, PocSpecStore.RelativePath);
        if (!File.Exists(specPath))
            return false;
        var readme = Path.Combine(workspace, FolderRelativePath, ReadmeFile);
        if (File.Exists(readme) && File.GetLastWriteTimeUtc(readme) >= File.GetLastWriteTimeUtc(specPath))
            return true;
        return await BuildAsync(projectId, projectName, cancellationToken) != null;
    }

    /// <summary>Đường dẫn đầy đủ của thư mục gói (để nén tải về). Không kiểm tồn tại.</summary>
    public string FolderPath(Guid projectId, string projectName) =>
        Path.Combine(Workspace(projectId, projectName), FolderRelativePath);

    /// <summary>
    /// Các file VĂN BẢN của gói (tên → nội dung) — hàm thuần, không đụng workspace; .docx và bản demo do
    /// <see cref="BuildAsync"/> thêm. Tách ra để test được nội dung mà không cần DB.
    /// </summary>
    internal PocHandoffFiles Compose(PocSpecModel model, PocScreenSpec spec, string projectName, DateTime? approvedAtUtc, DateTime generatedAtUtc)
    {
        var version = PocShell.Exists(_shellDirectory) ? PocShell.ReadManifest(_shellDirectory).DesignSystemVersion : "unknown";
        var rendering = PocSpecRenderer.Render(model, spec);
        var markdown = PocUiSpecWriter.Write(new PocUiSpecInput(model, spec, rendering, projectName, version, approvedAtUtc, generatedAtUtc));

        var tokensPath = Path.Combine(_shellDirectory, "styles", "tokens.css");
        var tokens = File.Exists(tokensPath) ? PocDesignTokens.Parse(File.ReadAllText(tokensPath)) : Array.Empty<PocDesignToken>();
        var mapPath = Path.Combine(_shellDirectory, "handoff", ComponentMapFile);

        var text = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiSpecMarkdownFile] = markdown,
            [UiSpecHtmlFile] = Html(rendering.AppName.Length > 0 ? rendering.AppName : projectName, markdown),
            [ScreenSpecFile] = PocSpecStore.Serialize(spec),
            [TokensCssFile] = PocDesignTokens.ToCss(tokens, version),
            [TokensScssFile] = PocDesignTokens.ToScss(tokens, version),
            [TokensJsonFile] = PocDesignTokens.ToJson(tokens, version),
            [ReadmeFile] = Readme(projectName, approvedAtUtc, PocDesignTokens.ExportedCount(tokens),
                rendering.Blocks.Count(b => b.Type is PocBlockType.Widget or PocBlockType.Custom))
        };
        if (File.Exists(mapPath))
            text[ComponentMapFile] = File.ReadAllText(mapPath);
        return new PocHandoffFiles(text, rendering);
    }

    private string Workspace(Guid projectId, string projectName) =>
        _paths.GetProjectWorkspacePath(WorkspacePathResolver.GetWorkspaceFolder(projectId, projectName));

    // Trang HTML tự chứa (mở được không cần mạng): bảng có viền, chữ dễ đọc khi in.
    private static string Html(string title, string markdown)
    {
        var body = Markdown.ToHtml(markdown, HtmlPipeline);
        var encoded = System.Net.WebUtility.HtmlEncode(title + " — UI specification");
        return "<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>"
               + encoded + "</title>\n<style>\n"
               + "body{font-family:\"Bosch Sans\",\"Segoe UI\",Roboto,Arial,sans-serif;color:#1f2226;line-height:1.5;max-width:1100px;margin:2rem auto;padding:0 1.5rem}\n"
               + "h1{font-size:1.75rem}h2{font-size:1.35rem;margin-top:2.5rem;border-bottom:1px solid #d4d8db;padding-bottom:.25rem}h3{font-size:1.1rem;margin-top:2rem}\n"
               + "table{border-collapse:collapse;width:100%;margin:.75rem 0 1.25rem;font-size:.875rem}th,td{border:1px solid #d4d8db;padding:.375rem .5rem;text-align:left;vertical-align:top}th{background:#f4f6f8}\n"
               + "code{background:#f4f6f8;padding:0 .25rem;border-radius:3px;font-size:.85em}ul{padding-left:1.25rem}\n"
               + "@media print{body{margin:0;max-width:none}h2{break-before:page}}\n"
               + "</style>\n</head>\n<body>\n" + body + "</body>\n</html>\n";
    }

    private static string Readme(string projectName, DateTime? approvedAtUtc, int tokenCount, int handBuilt)
    {
        var sb = new StringBuilder();
        sb.Append("# UI hand-off — ").AppendLine(projectName).AppendLine();
        sb.AppendLine(approvedAtUtc is { } at
            ? "Built from the screen spec APPROVED on " + at.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture) + "."
            : "Built from the CURRENT screen spec: the POC has not been approved yet, so it can still change.");
        sb.AppendLine();
        sb.AppendLine("Read in this order:");
        sb.AppendLine();
        sb.AppendLine("1. `poc-demo.html` — the POC itself. Open it in a browser; VIEW AS switches roles, the Screen state picker shows loading / empty / error / no access.");
        sb.AppendLine("2. `ui-spec.html` (also `ui-spec.md`, `ui-spec.docx`) — every screen: route, audience, states, blocks, fields and rules, actions.");
        sb.AppendLine("3. `component-map.json` — which component of your UI library builds each POC component, and the behaviour it must keep.");
        sb.Append("4. `design-tokens.css` / `_design-tokens.scss` / `design-tokens.json` — the ").Append(tokenCount).AppendLine(" design tokens (colour, type, spacing, radius, shadow, motion). Use them instead of raw values.");
        sb.AppendLine("5. `poc-screens.json` — the machine-readable screen spec the POC is generated from. Block keys in the UI spec are `<screen route>-<block id>`.");
        if (handBuilt > 0)
            sb.AppendLine().Append("The UI spec lists ").Append(handBuilt).Append(handBuilt == 1 ? " hand-built part" : " hand-built parts")
              .AppendLine(" (section \"Hand-built parts\"): they are not components of your UI library. Build them as components of their own and review them with the designer before estimating.");
        sb.AppendLine();
        sb.AppendLine("This folder is generated. Do not edit it: change the POC and export again.");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- prompt

    /// <summary>
    /// Khối nối vào prompt của Architecture/Implementation: gói nằm đâu, đọc theo thứ tự nào, luật dựng giao diện
    /// từ gói. Không có gói ⇒ chuỗi rỗng (prompt y như trước — bản demo HTML không có đặc tả để bàn giao).
    /// </summary>
    public static string BuildPromptBlock(PocHandoffPackage? package, AgentTaskType taskType)
    {
        if (package == null)
            return string.Empty;

        var folder = package.FolderRelativePath;
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine(package.Approved
            ? "# GÓI BÀN GIAO GIAO DIỆN TỪ POC ĐÃ DUYỆT — NGUỒN CHÍNH CỦA PHẦN GIAO DIỆN"
            : "# GÓI BÀN GIAO GIAO DIỆN TỪ POC (bản demo CHƯA được duyệt ở cổng POC — có thể còn đổi)");
        sb.AppendLine();
        sb.AppendLine($"Bản demo POC của dự án được dựng TẤT ĐỊNH từ một đặc tả màn hình, và gói bàn giao sinh từ chính đặc tả đó nằm ở `{folder}/`:");
        sb.AppendLine($"- `{folder}/{UiSpecMarkdownFile}` — đặc tả giao diện từng màn: route, vai được xem, 5 trạng thái (bình thường/đang tải/rỗng/lỗi/không có quyền) kèm câu chữ, các khối từ trên xuống (cột, cỡ trang, bộ lọc, trường form, nhóm trường), bảng trường + ràng buộc + câu báo lỗi, bảng hành động (ai, ở đâu, độ nổi, hiện khi nào, làm gì).");
        sb.AppendLine($"- `{folder}/{ScreenSpecFile}` — đặc tả màn hình máy đọc được mà bản demo dựng từ đó.");
        sb.AppendLine($"- `{folder}/{TokensScssFile}`, `{folder}/{TokensCssFile}`, `{folder}/{TokensJsonFile}` — design token (màu, chữ, khoảng cách, bo góc, bóng, chuyển động).");
        sb.AppendLine($"- `{folder}/{ComponentMapFile}` — component của bản demo → component của thư viện UI, kèm hành vi bắt buộc giữ.");
        sb.AppendLine($"- `{folder}/{DemoFile}` — chính bản demo.");
        sb.AppendLine();
        sb.AppendLine("Luật:");
        sb.AppendLine($"1. ĐỌC `{UiSpecMarkdownFile}` TRƯỚC khi thiết kế/viết phần giao diện. Phần giao diện dựng TỪ gói này, không từ đoạn văn mô tả trong tài liệu yêu cầu: mỗi màn là một route/page đúng tên, mỗi khối là một component; khối cùng loại dùng chung một component.");
        sb.AppendLine("2. Nhãn nút, tiêu đề, tên trường, tên trạng thái, câu báo lỗi và câu của trạng thái rỗng/lỗi trích NGUYÊN VĂN từ đặc tả giao diện.");
        sb.AppendLine("3. Màu, cỡ chữ, khoảng cách, bo góc, bóng chỉ lấy từ design token (nạp một lần ở gốc ứng dụng) — không viết giá trị thô.");
        sb.AppendLine($"4. Đọc `package.json` để biết thư viện UI của ứng dụng, rồi dùng đúng cột đó trong `{ComponentMapFile}`; giữ mọi hành vi trong `behaviour` (sắp xếp, phân trang, chip bộ lọc, hộp xác nhận, toast, trạng thái màn…).");
        sb.AppendLine("5. Quyền xem màn và quyền bấm từng hành động theo cột Audience / Who; hành động có điều kiện trạng thái chỉ hiện ở bản ghi đúng trạng thái đó.");
        sb.AppendLine($"6. Khối ghi \"HAND-BUILT WIDGET\" hoặc \"Hand-made part\" (liệt kê ở mục \"Hand-built parts\" của `{UiSpecMarkdownFile}`) không có component thư viện tương ứng: dựng thành component riêng theo mã nguồn trích dưới khối, dữ liệu lấy từ API của ứng dụng thay cho dữ liệu mẫu, màu/cỡ chỉ từ design token.");
        sb.AppendLine(taskType switch
        {
            AgentTaskType.ArchitectureDesign => "7. Trong thiết kế kiến trúc, nêu rõ cách frontend hiện thực gói này: cây route theo danh sách màn dưới đây, bộ component dùng chung theo loại khối, cách nạp design token, chỗ đặt kiểm tra quyền theo vai.",
            AgentTaskType.Implementation => "7. Trong bàn giao cuối, liệt kê màn nào đã hiện thực đủ theo đặc tả giao diện và chỗ nào còn lệch (kèm lý do).",
            _ => "7. Khi đối chiếu với đặc tả giao diện, nêu rõ màn/khối nào lệch."
        });
        sb.AppendLine();
        sb.AppendLine("Các màn (tên → route gợi ý):");
        foreach (var screen in package.Screens)
            sb.Append("- ").Append(screen.Name).Append(" → `").Append(screen.Route).AppendLine("`");
        return sb.ToString();
    }
}

/// <summary>Các file văn bản của gói (tên file → nội dung).</summary>
internal sealed record PocHandoffFiles(IReadOnlyDictionary<string, string> Text, PocSpecRendering Rendering);
