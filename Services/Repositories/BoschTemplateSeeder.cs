using ICOGenerator.Localization;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Common;
namespace ICOGenerator.Services.Repositories;

/// <summary>
/// Đổ NỘI DUNG bộ khung chuẩn Bosch (cấu hình ở section <c>BoschTemplate</c>) vào các repo đích của
/// project để làm skeleton cho bước Architecture và Implementation, khi project chọn "Use Bosch Template".
/// Backend → <c>04_Implementation/src/backend</c>; frontend → <c>04_Implementation/src/frontend</c>.
///
/// <para>
/// <b>Chép nội dung, KHÔNG clone thẳng vào chỗ đó.</b> Template được clone ra một thư mục tạm rồi chép
/// file sang (bỏ <c>.git</c>). Lý do: thư mục đích đã là repo CỦA DỰ ÁN do
/// <see cref="ProjectRepositorySeeder"/> dựng, và nó phải giữ nguyên lịch sử + remote của repo đích.
/// Clone thẳng template vào đó sẽ biến repo template thành repo làm việc — nghĩa là bước Pull Request
/// đẩy nhánh feature của khách hàng lên chính repo khung chuẩn. Chép nội dung thì skeleton vào PR như
/// một commit bình thường, đúng thứ người review muốn thấy.
/// </para>
///
/// Idempotent: thư mục đích đã có file (ngoài <c>.git</c>) thì bỏ qua — re-run/retry không ghi đè code
/// agent đã sửa, và repo dự án vốn đã có code thì không bị đổ skeleton lên trên.
/// URL/branch lấy từ cấu hình (admin), KHÔNG phải từ LLM; clone chạy qua <see cref="GitCli"/>
/// (ArgumentList, không qua shell) nên không có nguy cơ shell-injection.
/// </summary>
public class BoschTemplateSeeder
{
    private readonly IConfiguration _configuration;
    private readonly WorkspacePathResolver _workspacePathResolver;

    public const string BackendFolderName = "backend";
    public const string FrontendFolderName = "frontend";

    private const string BackendUrlKey = "BoschTemplate:BackendRepoUrl";
    private const string FrontendUrlKey = "BoschTemplate:FrontendRepoUrl";

    public BoschTemplateSeeder(IConfiguration configuration, WorkspacePathResolver workspacePathResolver)
    {
        _configuration = configuration;
        _workspacePathResolver = workspacePathResolver;
    }

    /// <summary>
    /// Đổ skeleton backend + frontend cho project (theo <paramref name="projectKey"/> — folder key
    /// duy nhất, xem <see cref="WorkspacePathResolver.GetWorkspaceFolder"/>). Trả về tóm tắt dạng đọc được.
    /// Ném ngoại lệ nếu repo đích còn trống mà chưa cấu hình URL template, hoặc lệnh clone bị fail, để worker đánh dấu task thất bại rõ ràng
    /// thay vì âm thầm cho Developer code vào skeleton rỗng.
    /// </summary>
    public async Task<string> SeedAsync(string projectKey, CancellationToken cancellationToken)
    {
        var srcPath = _workspacePathResolver.GetImplementationSourcePath(projectKey);
        Directory.CreateDirectory(srcPath);

        // Thiếu template thì dừng TRƯỚC khi clone bất cứ thứ gì, và nêu đủ mọi key còn thiếu trong một lần.
        ThrowIfMissing(MissingTemplateKeys(projectKey, backendGitUrl: null, frontendGitUrl: null));

        var branch = _configuration["BoschTemplate:Branch"];

        var backend = await CopyIfEmptyAsync(
            BackendUrlKey, Path.Combine(srcPath, BackendFolderName), branch, "backend", cancellationToken);
        var frontend = await CopyIfEmptyAsync(
            FrontendUrlKey, Path.Combine(srcPath, FrontendFolderName), branch, "frontend", cancellationToken);

        return $"{backend} | {frontend}";
    }

    /// <summary>
    /// Các key URL template còn thiếu cho một dự án dùng khung Bosch — rỗng nghĩa là chạy được. Một repo đích
    /// KHÔNG cần template khi đã có code trên đĩa, hoặc khi dự án khai Git URL cho nó (repo thật sẽ được clone về,
    /// có code hay không thì chỉ biết sau khi clone — <see cref="SeedAsync"/> chấm lại lúc đó).
    /// Cổng duyệt gọi hàm này để báo thiếu cấu hình TRƯỚC khi enqueue bước Architecture; worker gọi lại TRƯỚC khi
    /// dựng repo, để một lượt chắc chắn hỏng không để lại repo rỗng trong workspace.
    /// </summary>
    public IReadOnlyList<string> MissingTemplateKeys(string projectKey, string? backendGitUrl, string? frontendGitUrl)
    {
        var srcPath = _workspacePathResolver.GetImplementationSourcePath(projectKey);
        return new[]
            {
                (Key: BackendUrlKey, Folder: BackendFolderName, GitUrl: backendGitUrl),
                (Key: FrontendUrlKey, Folder: FrontendFolderName, GitUrl: frontendGitUrl)
            }
            .Where(t => string.IsNullOrWhiteSpace(_configuration[t.Key])
                        && string.IsNullOrWhiteSpace(t.GitUrl)
                        && !HasContent(Path.Combine(srcPath, t.Folder)))
            .Select(t => t.Key)
            .ToList();
    }

    /// <summary>Ném lỗi nêu đủ các key còn thiếu; danh sách rỗng thì không làm gì.</summary>
    public static void ThrowIfMissing(IReadOnlyList<string> missingKeys)
    {
        if (missingKeys.Count > 0)
            throw new InvalidOperationException(
                Loc.T("BoschTemplateSeeder.MissingTemplateUrl", string.Join(", ", missingKeys)));
    }

    private async Task<string> CopyIfEmptyAsync(
        string urlKey, string targetDir, string? branch, string label, CancellationToken cancellationToken)
    {
        if (HasContent(targetDir))
            return $"{label}: skeleton đã có sẵn — bỏ qua";

        var url = _configuration[urlKey]!; // SeedAsync đã chặn ca trống

        Directory.CreateDirectory(targetDir);

        var tempDir = Path.Combine(Path.GetTempPath(), $"icogen-skeleton-{Guid.NewGuid():N}");
        try
        {
            var args = new List<string> { "clone", "--depth", "1" };
            // branch lấy từ config; vẫn chặn dạng "-…" để không bị hiểu nhầm thành option của git.
            if (!string.IsNullOrWhiteSpace(branch) && !branch.StartsWith('-'))
            {
                args.Add("--branch");
                args.Add(branch);
            }
            args.Add(url);
            args.Add(tempDir);

            var (exitCode, output) = await GitCli.RunAsync(args, workingDirectory: null, cancellationToken);
            if (exitCode != 0)
                throw new InvalidOperationException($"git clone skeleton Bosch ({label}) thất bại (exit {exitCode}): {output}");

            CopyDirectoryExceptGit(tempDir, targetDir);
            return $"{label}: đã chép skeleton từ template";
        }
        finally
        {
            // Git đặt cờ read-only trên các file trong .git (packfile) ⇒ Delete có thể ném trên Windows. Dọn thư
            // mục tạm là việc phụ, không được làm hỏng một lượt seed đã thành công.
            SafeFile.TryDeleteDirectory(tempDir);
        }
    }

    // "Có nội dung" = có bất kỳ thứ gì NGOÀI .git: thư mục đích thường đã là một repo trống vừa được
    // ProjectRepositorySeeder dựng, và một repo trống thì vẫn phải được đổ skeleton vào.
    internal static bool HasContent(string dir) =>
        Directory.Exists(dir)
        && Directory.EnumerateFileSystemEntries(dir)
            .Any(entry => !string.Equals(Path.GetFileName(entry), ".git", StringComparison.Ordinal));

    // Chép cây thư mục, bỏ mọi thư mục .git của template: lịch sử cần giữ là của repo ĐÍCH.
    private static void CopyDirectoryExceptGit(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir))
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);

        foreach (var directory in Directory.EnumerateDirectories(sourceDir))
        {
            var name = Path.GetFileName(directory);
            if (string.Equals(name, ".git", StringComparison.Ordinal))
                continue;

            CopyDirectoryExceptGit(directory, Path.Combine(targetDir, name));
        }
    }
}
