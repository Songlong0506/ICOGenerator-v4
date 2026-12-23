using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Poc.Handoff;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Spec;
using ICOGenerator.Services.Requirements.Ux;
using ICOGenerator.Services.Workflows;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Poc;

/// <summary>Một quy tắc nghiệp vụ của spec + các kịch bản UAT kiểm nó (cross-link BR-n ↔ RuleRefs) — truy vết yêu cầu↔POC.</summary>
public record PocRuleCoverage(string Rule, IReadOnlyList<string> ScenarioTitles);

/// <summary>
/// "Yêu cầu POC này bao phủ" — chắt từ AI Design Spec đã duyệt để người review thấy POC ĐÁNG LẼ phủ gì
/// (màn hình, quy tắc nghiệp vụ) và quy tắc nào có kịch bản UAT kiểm — không chỉ đi tìm lỗi mà còn biết
/// độ phủ so với yêu cầu.
/// </summary>
public record PocReviewCoverage(
    IReadOnlyList<string> Screens,
    IReadOnlyList<PocRuleCoverage> Rules);

/// <summary>Một ghi chú đã được gửi vào vòng dựng này — dòng "yêu cầu → kết quả" của change log.</summary>
public record PocBuildRoundNote(
    string PageView,
    string ElementLabel,
    string Comment,
    // Ghi chú bị mở lại sau vòng này ("vẫn chưa đạt") hoặc đã thu hồi — dev cần biết lần sửa ấy chưa ăn.
    bool ReopenedLater);

/// <summary>
/// CHANGE LOG của một vòng dựng POC: vòng này khác vòng liền trước ở đâu, để đội dev khỏi phải mở hai
/// bản demo ra so bằng mắt. Ghép từ ba nguồn đã có sẵn: màn hình thêm/bỏ (so hai bản chụp), các ghi chú
/// mà vòng này mang đi (<c>PocComment.RevisionTaskId</c> = task đã dựng vòng) và bàn giao của Developer
/// (<c>AgentTask.Output</c> — lời TỰ KỂ của agent, view phải ghi rõ như vậy).
/// </summary>
public record PocBuildRound(
    PocSnapshot Snapshot,
    PocBuildRoundKind Kind,
    // null ở vòng đầu tiên còn giữ (không có gì để so).
    int? PreviousVersion,
    PocSnapshotDiff ScreenDiff,
    IReadOnlyList<PocBuildRoundNote> Notes,
    // Góp ý gõ tay ở cổng duyệt khi vòng sửa không đi từ ghi chú ghim (cắt ngắn).
    string? TypedFeedback,
    string? DeveloperReport);

public enum PocBuildRoundKind
{
    /// <summary>Bản chụp không lưu kèm task (có trước tính năng change log, hoặc task đã bị xoá).</summary>
    Unknown,
    /// <summary>Lượt dựng không mang yêu cầu chỉnh sửa (dựng mới, chạy tiếp, dựng lại sau khi Brief đổi).</summary>
    Build,
    /// <summary>Vòng "Request revision" theo ghi chú/góp ý.</summary>
    Revision
}

/// <summary>
/// Các vòng dựng POC đã được chụp lại (cũ trước mới sau), mỗi vòng kèm change log so với vòng liền trước.
/// Tab «Build history» của hộp thoại "Technical details" — chỉ cho đội delivery.
/// </summary>
public record PocVersionHistory(IReadOnlyList<PocBuildRound> Rounds);

public record PocReviewPage(
    Guid ProjectId,
    string ProjectName,
    bool HasMockup,
    UatScenarioSet Scenarios,
    // Nhãn các màn hình (data-view) của bản demo đang phục vụ, theo thứ tự xuất hiện — dropdown "Screen"
    // của popup Add Note. Lấy từ CHÍNH file POC chứ không từ Spec/UAT: PocComment.PageView lưu đúng nhãn
    // data-view, và annotator vẽ pin/mở màn hình theo nhãn đó — một tên lệch là ghi chú mồ côi màn hình.
    IReadOnlyList<string> Screens,
    PocReviewCoverage Coverage,
    PocVerificationSummary? Verification,
    // Những gì vòng kiểm này SỬA ĐƯỢC so với vòng trước (rule/kịch bản FAIL→PASS, số điểm chưa đạt giảm).
    // Đối trọng của Verification.Regressions: người review vòng thứ hai trở đi cần biết lần sửa vừa rồi
    // đụng vào những gì để nhìn đúng chỗ, thay vì rà lại cả bản demo từ đầu.
    IReadOnlyList<string> VerificationFixes,
    // Lịch sử các vòng dựng POC (bản chụp mở lại được) + change log từng vòng so với vòng liền trước.
    PocVersionHistory Versions,
    // Cổng POC đang mở (có run chờ duyệt ĐÚNG ở bước PocPreview) ⇒ trang này còn gửi được yêu cầu chỉnh
    // bản demo cho Developer; đã đi qua bước POC thì nút đó vô nghĩa và bị ẩn.
    bool PocGateOpen,
    // Số vòng chỉnh sửa POC đã dùng / trần cho phép — hiện thẳng trên nút để người dùng biết còn mấy lượt
    // trước khi hết (trần là DeliveryPipeline.MaxRevisionRounds).
    int PocRevisionsUsed,
    int PocRevisionLimit,
    // Nghiệm thu của người yêu cầu: null = chưa ai xác nhận bản demo đạt. Trang review đổi khối hành động
    // cuối thành một dòng "đã nghiệm thu bởi X lúc Y" khi có giá trị.
    DateTime? PocAcceptedAtUtc,
    string? PocAcceptedBy,
    // BẢN THIẾT KẾ UX (Project.UxBlueprint) — tab «Thiết kế màn hình» của hộp thoại "Chi tiết kỹ thuật".
    // Ở đây chứ không ở trang Requirements: người dùng nghiệp vụ không đọc bảng thiết kế, họ nhìn màn hình
    // thật trên bản demo; bảng này chỉ có ích cho đội delivery khi soi vì sao bản demo được tổ chức như vậy.
    // null khi dự án chưa được thiết kế.
    UxBlueprint? UxBlueprint,
    // Bản demo dựng từ đặc tả màn hình (poc-screens.json) ⇒ có gói bàn giao cho dev/BA để tải (đặc tả UI, token,
    // bản đồ component — xem PocHandoffService). Bản demo viết HTML thì không có gì ngoài chính bản demo.
    bool HasScreenSpec = false,
    // Đặc tả đã được chốt khi duyệt cổng POC — gói tải về là bản đã duyệt, không phải bản nháp.
    bool ScreenSpecApproved = false,
    // Giả định nghiệp vụ BA tự đưa khi viết spec (dòng [Business] của §10) — người nghiệm thu gật/lắc trước khi Approve.
    IReadOnlyList<string>? BusinessAssumptions = null);

/// <summary>
/// Dữ liệu cho trang review POC (Projects/PocReview): tên project, POC đã tồn tại chưa, bộ kịch bản
/// UAT (checklist đi từng bước, sinh sau khi POC dựng xong — xem <see cref="UatScenarioService"/>) và
/// changelog các vòng chỉnh sửa đã chạy (bàn giao của agent, để người review thấy NHỮNG GÌ ĐÃ ĐỔI sau
/// khi gửi ghi chú thay vì phải tự so hai bản POC).
/// </summary>
public class GetPocReviewQuery
{
    private readonly AppDbContext _db;
    private readonly WorkspacePathResolver _workspacePathResolver;
    private readonly UatScenarioService _uatScenarios;
    private readonly IProjectArtifactCatalog _artifactCatalog;

    public GetPocReviewQuery(AppDbContext db, WorkspacePathResolver workspacePathResolver, UatScenarioService uatScenarios, IProjectArtifactCatalog artifactCatalog)
    {
        _db = db;
        _workspacePathResolver = workspacePathResolver;
        _uatScenarios = uatScenarios;
        _artifactCatalog = artifactCatalog;
    }

    public async Task<PocReviewPage?> ExecuteAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        // Chỉ các cột trang cần: entity đầy đủ + Include(Documents) kéo Content/snapshot (nvarchar(max)) của
        // MỌI phiên bản tài liệu, trong khi trang chỉ đọc Content của AI Design Spec mới nhất (BuildCoverage).
        var project = await _db.Projects.AsNoTracking()
            .Where(x => x.Id == projectId)
            .Select(x => new { x.Id, x.Name, x.UxBlueprint, x.PocAcceptedAtUtc, x.PocAcceptedBy })
            .FirstOrDefaultAsync(cancellationToken);
        if (project == null)
            return null;

        var workspaceFolder = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);
        var mockupPath = _workspacePathResolver.GetMockupPath(workspaceFolder);

        // Kết quả vòng tự kiểm CUỐI của AuditPocContent (nếu có) — panel "Máy đã tự kiểm" trên trang
        // review. Fail-open: chưa có file (POC cũ) ⇒ null, view tự ẩn panel.
        var verification = PocVerification.TryLoad(_workspacePathResolver.GetProjectWorkspacePath(workspaceFolder));

        // So với vòng kiểm LIỀN TRƯỚC để nêu "đã sửa được gì" — cùng nguồn lịch sử mà tầng hồi quy dùng.
        var workspacePath = _workspacePathResolver.GetProjectWorkspacePath(workspaceFolder);
        var previousVerification = PocVerification.TryLoadHistory(workspacePath).LastOrDefault();
        var verificationFixes = verification == null
            ? new List<string>()
            : PocVerification.DetectFixes(previousVerification, verification);

        // Các vòng dựng đã chụp, mỗi vòng kèm change log so với vòng liền trước.
        var versions = await BuildVersionHistoryAsync(projectId, workspacePath, cancellationToken);

        var scenarios = await _uatScenarios.LoadAsync(project.Id, project.Name, cancellationToken);

        // Truy vết yêu cầu↔POC (U2): parse AI Design Spec (bản duyệt mới nhất) thành checklist — cùng
        // PocSpec mà audit dùng — để trang review nêu POC ĐÁNG LẼ phủ gì và quy tắc nào có kịch bản kiểm.
        var specFileName = _artifactCatalog.AiDesignSpec.FileName;
        var specContent = await _db.ProjectDocuments.AsNoTracking()
            .Where(d => d.ProjectId == projectId && d.FileName == specFileName)
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => d.Content)
            .FirstOrDefaultAsync(cancellationToken);
        var coverage = BuildCoverage(specContent, scenarios);

        // Cùng điều kiện "đã thiết kế" với UxBlueprintBuilder.IsDesigned, nhưng chỉ parse một lần.
        var uxBlueprint = UxBlueprintBuilder.Parse(project.UxBlueprint);

        var screens = PocContentScreens.ExtractFromDocument(PocSnapshots.TryReadContent(mockupPath));

        // Cổng POC còn mở không, và đã dùng mấy vòng chỉnh sửa — đếm CÙNG cách với
        // RequestStageRevisionUseCase (task PocPreview có RevisionFeedback) để con số trên nút không vênh
        // với cổng thật; đếm trên toàn project vì mỗi lần Approve là một delivery run mới cho cùng POC.
        var pocGateOpen = await _db.WorkflowRuns.AsNoTracking()
            .AnyAsync(r => r.ProjectId == projectId
                           && r.Status == WorkflowRunStatus.WaitingForHuman
                           && r.CurrentStage == WorkflowStageKey.PocPreview, cancellationToken);

        var revisionsUsed = await _db.AgentTasks.AsNoTracking()
            .CountAsync(t => t.ProjectId == projectId
                             && t.Type == AgentTaskType.PocPreview
                             && t.RevisionFeedback != null, cancellationToken);

        return new PocReviewPage(
            project.Id, project.Name, File.Exists(mockupPath), scenarios, screens, coverage, verification, verificationFixes,
            versions, pocGateOpen, revisionsUsed, DeliveryPipeline.MaxRevisionRounds,
            project.PocAcceptedAtUtc, project.PocAcceptedBy,
            uxBlueprint.Screens.Count > 0 ? uxBlueprint : null,
            File.Exists(Path.Combine(workspacePath, PocSpecStore.RelativePath)),
            File.Exists(Path.Combine(workspacePath, PocHandoffService.ApprovedSpecRelativePath)),
            BusinessAssumptions.Extract(specContent));
    }

    private const int MaxReportChars = 1500;
    private const int MaxFeedbackChars = 800;

    // Bản chụp của MỖI vòng dựng (xem PocSnapshots) + change log từng vòng. Ít hơn hai vòng thì không có
    // gì để so ⇒ trả rỗng và view ẩn hẳn tab — fail-open, không đổi hành vi cũ.
    private async Task<PocVersionHistory> BuildVersionHistoryAsync(Guid projectId, string workspacePath, CancellationToken cancellationToken)
    {
        var snapshots = PocSnapshots.List(workspacePath);
        if (snapshots.Count < 2)
            return new PocVersionHistory(Array.Empty<PocBuildRound>());

        var taskIds = snapshots.Where(s => s.TaskId.HasValue).Select(s => s.TaskId!.Value).ToList();

        var tasks = taskIds.Count == 0
            ? new Dictionary<Guid, (string? RevisionFeedback, string? Output)>()
            : (await _db.AgentTasks.AsNoTracking()
                .Where(t => t.ProjectId == projectId && taskIds.Contains(t.Id))
                .Select(t => new { t.Id, t.RevisionFeedback, t.Output })
                .ToListAsync(cancellationToken))
                .ToDictionary(t => t.Id, t => (t.RevisionFeedback, t.Output));

        var notesByTask = taskIds.Count == 0
            ? new Dictionary<Guid, List<PocBuildRoundNote>>()
            : (await _db.PocComments.AsNoTracking()
                .Where(c => c.ProjectId == projectId && c.RevisionTaskId != null && taskIds.Contains(c.RevisionTaskId.Value))
                .OrderBy(c => c.CreatedAt)
                .Select(c => new { TaskId = c.RevisionTaskId!.Value, c.PageView, c.ElementLabel, c.Comment, c.Status, c.WithdrawnAtUtc })
                .ToListAsync(cancellationToken))
                .GroupBy(c => c.TaskId)
                .ToDictionary(g => g.Key, g => g.Select(c => new PocBuildRoundNote(
                    c.PageView, c.ElementLabel, c.Comment,
                    ReopenedLater: c.WithdrawnAtUtc != null || c.Status == PocCommentStatus.Open)).ToList());

        var rounds = new List<PocBuildRound>(snapshots.Count);
        IReadOnlyList<string>? previousScreens = null;
        for (var i = 0; i < snapshots.Count; i++)
        {
            var snapshot = snapshots[i];
            // Mỗi bản chụp trích màn hình MỘT lần (có nhớ đệm) thay vì đọc cả file rồi quét regex hai lần
            // (một lần làm "sau" của vòng này, một lần làm "trước" của vòng kế).
            var screens = PocSnapshots.TryReadScreens(snapshot.FilePath);
            var diff = i == 0 ? PocSnapshotDiff.Empty : PocSnapshots.DiffScreens(previousScreens, screens);
            previousScreens = screens;

            var kind = PocBuildRoundKind.Unknown;
            string? typedFeedback = null, report = null;
            IReadOnlyList<PocBuildRoundNote> notes = Array.Empty<PocBuildRoundNote>();
            if (snapshot.TaskId is { } taskId && tasks.TryGetValue(taskId, out var task))
            {
                kind = task.RevisionFeedback != null ? PocBuildRoundKind.Revision : PocBuildRoundKind.Build;
                notes = notesByTask.TryGetValue(taskId, out var list) ? list : notes;
                // Góp ý gõ tay chỉ hiện khi vòng không có ghi chú ghim — có ghi chú thì RevisionFeedback
                // chỉ là bản gom lại của chính chúng, in ra lần nữa là trùng.
                if (notes.Count == 0)
                    typedFeedback = TextClip.Excerpt(task.RevisionFeedback, MaxFeedbackChars);
                report = TextClip.Excerpt(task.Output, MaxReportChars);
            }

            rounds.Add(new PocBuildRound(snapshot, kind, i == 0 ? null : snapshots[i - 1].Version,
                diff, notes, typedFeedback, report));
        }

        return new PocVersionHistory(rounds);
    }

    // Nạp AI Design Spec mới nhất (mọi phiên bản), parse bằng chính PocSpec của audit, rồi cross-link mỗi
    // BR-n với các kịch bản UAT có RuleRefs chứa nó. Không có spec/parse rỗng ⇒ coverage rỗng (view tự ẩn
    // panel) — fail-open, không đổi hành vi cũ.
    private static PocReviewCoverage BuildCoverage(string? specContent, UatScenarioSet scenarios)
    {
        var spec = PocSpec.Parse(specContent);
        if (spec.Screens.Count == 0 && spec.Rules.Count == 0)
            return new PocReviewCoverage(Array.Empty<string>(), Array.Empty<PocRuleCoverage>());

        var rules = spec.Rules.Select(rule =>
        {
            var refTag = RuleRefTag(rule);
            var titles = string.IsNullOrEmpty(refTag)
                ? Array.Empty<string>()
                : scenarios.Scenarios
                    .Where(s => s.RuleRefs.Any(r => string.Equals(r, refTag, StringComparison.OrdinalIgnoreCase)))
                    .Select(s => s.Title)
                    .Distinct()
                    .ToArray();
            return new PocRuleCoverage(rule, titles);
        }).ToList();

        return new PocReviewCoverage(spec.Screens, rules);
    }

    // "BR-3: đơn đã duyệt thì khóa sửa" → "BR-3" (để cross-link với UatScenario.RuleRefs). Không khớp ⇒ "".
    private static string RuleRefTag(string rule)
    {
        var m = System.Text.RegularExpressions.Regex.Match(rule ?? string.Empty, @"^\s*(BR-\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : string.Empty;
    }
}
