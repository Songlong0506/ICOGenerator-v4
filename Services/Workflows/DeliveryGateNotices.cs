using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Builds;
using ICOGenerator.Services.Requirements.Spec;

namespace ICOGenerator.Services.Workflows;

/// <summary>Một điều người duyệt cần biết TRƯỚC khi bấm Approve. <paramref name="Level"/>: "fail", "wait" hoặc "ok".</summary>
public sealed record DeliveryGateNotice(string Level, string Title, IReadOnlyList<string> Items);

/// <summary>
/// Rút từ sản phẩm của bước đang chờ duyệt những điều không được để chìm trong tài liệu dài: code đã được kiểm tới
/// đâu, và Tech Lead đã tự quyết điều gì về nghiệp vụ.
/// <para>
/// Cổng biên dịch cố ý fail-open (thiếu công cụ thì cho qua), nên "đã kiểm và đạt" với "chưa hề kiểm" trước đây trông
/// giống hệt nhau ở màn duyệt — khác biệt duy nhất nằm trong một dòng của file báo cáo.
/// </para>
/// </summary>
public class DeliveryGateNotices
{
    private const string ArchitectureFile = "architecture-design.md";

    private readonly WorkspacePathResolver _workspacePathResolver;

    public DeliveryGateNotices(WorkspacePathResolver workspacePathResolver) => _workspacePathResolver = workspacePathResolver;

    public async Task<IReadOnlyList<DeliveryGateNotice>> LoadAsync(string projectKey, WorkflowStageKey stage)
    {
        var root = _workspacePathResolver.GetProjectWorkspacePath(projectKey);
        return stage switch
        {
            WorkflowStageKey.ArchitectureDesign => ForArchitecture(
                await ReadAsync(Path.Combine(root, "03_Architecture", ArchitectureFile))),
            WorkflowStageKey.Implementation => ForBuildReport(
                await ReadAsync(Path.Combine(root, "04_Implementation", BuildVerdictParser.ReportFileName))),
            _ => []
        };
    }

    public static IReadOnlyList<DeliveryGateNotice> ForArchitecture(string? markdown)
    {
        var items = BusinessAssumptions.Extract(markdown);
        return items.Count == 0
            ? []
            : [new DeliveryGateNotice("wait", "The Tech Lead decided these business points without asking — check them before approving", items)];
    }

    public static IReadOnlyList<DeliveryGateNotice> ForBuildReport(string? report)
    {
        if (BuildVerdictParser.ReadVerdict(report, "BUILD") is not { } build)
            return [];

        // Dòng tóm tắt đứng ngay sau dòng kết luận đầu tiên của mỗi phần báo cáo.
        var summary = BuildVerdictParser.ReadSummary(report, "BUILD");
        if (build == BuildVerdict.Skipped)
            return [new DeliveryGateNotice("wait", "This code has NOT been compiled or tested — the check could not run on the server", summary)];

        var runtime = BuildVerdictParser.ReadVerdict(report, "RUNTIME");
        if (build == BuildVerdict.Fail)
            return [new DeliveryGateNotice("fail", "The generated code still fails its build or its own tests", summary)];

        return runtime switch
        {
            BuildVerdict.Pass => [new DeliveryGateNotice("ok", "The code builds, and the running app passed the acceptance scenarios", BuildVerdictParser.ReadSummary(report, "RUNTIME"))],
            BuildVerdict.Fail => [new DeliveryGateNotice("fail", "The code builds, but the running app still breaks", BuildVerdictParser.ReadSummary(report, "RUNTIME"))],
            BuildVerdict.Skipped => [new DeliveryGateNotice("wait", "The code builds, but nobody has started the app yet", BuildVerdictParser.ReadSummary(report, "RUNTIME"))],
            _ => []
        };
    }

    private static async Task<string?> ReadAsync(string path)
    {
        try
        {
            return File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
        }
        catch (IOException)
        {
            return null; // agent đang ghi file: lượt poll sau đọc lại
        }
    }
}
