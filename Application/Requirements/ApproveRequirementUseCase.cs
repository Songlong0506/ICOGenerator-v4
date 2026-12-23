using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Requirements.Documents;
using ICOGenerator.Services.Workflows;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Requirements;

public class ApproveRequirementUseCase
{
    private readonly AppDbContext _db;
    private readonly WorkspacePathResolver _workspacePathResolver;
    private readonly IProjectArtifactCatalog _artifactCatalog;
    private readonly IWorkflowOrchestrator _workflowOrchestrator;
    private readonly ILogger<ApproveRequirementUseCase> _logger;

    public ApproveRequirementUseCase(AppDbContext db, WorkspacePathResolver workspacePathResolver, IProjectArtifactCatalog artifactCatalog, IWorkflowOrchestrator workflowOrchestrator, ILogger<ApproveRequirementUseCase> logger)
    {
        _db = db;
        _workspacePathResolver = workspacePathResolver;
        _artifactCatalog = artifactCatalog;
        _workflowOrchestrator = workflowOrchestrator;
        _logger = logger;
    }

    /// <param name="acceptStaleBrief">Người dùng đã xác nhận duyệt bản nháp dù ghi chú gửi đi chưa vào bản đó.</param>
    public async Task<ApproveRequirementResult> ExecuteAsync(Guid projectId, bool acceptStaleBrief = false)
    {
        var project = await _db.Projects
            .Include(x => x.Documents)
            .FirstOrDefaultAsync(x => x.Id == projectId);

        if (project == null)
            return ApproveRequirementResult.ProjectNotFound;

        var draftDocs = project.Documents
            .Where(x => x.VersionName == ProjectDocument.DraftVersion)
            .ToList();

        if (!draftDocs.Any())
            return ApproveRequirementResult.NoDraftDocuments;

        // AI Design Spec không còn được sinh ở "Write Requirement" nữa — nó được sinh từ Product Brief
        // đã duyệt ngay bên dưới. Vì vậy điều kiện duyệt giờ là phải có Product Brief draft.
        var productBrief = draftDocs.FirstOrDefault(x => x.FileName == _artifactCatalog.ProductBrief.FileName);
        if (productBrief == null)
            return ApproveRequirementResult.MissingProductBrief;

        if (!acceptStaleBrief && await BriefNoteFreshness.HasPendingNotesAsync(_db, projectId))
            return ApproveRequirementResult.PendingBriefNotes;

        var nextVersion = project.Documents
            .Where(x => x.VersionName.StartsWith("V"))
            .Select(x => int.TryParse(x.VersionName.Replace("V", ""), out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;

        var versionName = $"V{nextVersion}";

        // Đường dẫn file Brief TRONG thư mục draft — vòng lặp dưới đây đổi FilePath sang V{n}.
        var draftBriefPath = productBrief.FilePath;

        foreach (var doc in draftDocs)
        {
            doc.VersionName = versionName;

            if (!string.IsNullOrWhiteSpace(doc.FilePath))
            {
                var fileName = Path.GetFileName(doc.FilePath);
                var phaseFolder = Path.GetDirectoryName(Path.GetDirectoryName(doc.FilePath)); // <root>/<phase>

                if (!string.IsNullOrWhiteSpace(phaseFolder))
                    doc.FilePath = Path.Combine(phaseFolder, versionName, fileName);
            }
        }

        // Ghi chú người dùng đã ghim lên bản draft đi CÙNG bản draft lên V{n}: chúng nói về đúng nội dung
        // vừa được duyệt, nên đóng dấu bất kỳ version nào khác là gán chúng cho một bản không tồn tại.
        // Đây là toàn bộ lý do ghi chú Brief đóng dấu "draft" lúc ghim thay vì đoán trước số version.
        var draftNotes = await _db.PocComments
            .Where(c => c.ProjectId == projectId
                        && c.Target == PocCommentTarget.Brief
                        && c.BriefVersion == BriefVersionResolver.DraftVersion)
            .ToListAsync();
        foreach (var note in draftNotes)
            note.BriefVersion = versionName;

        // HÀNG ĐỢI HỌC: bản vừa duyệt là lần đầu tiên có đủ hai vế để hỏi "buổi phỏng vấn thiếu câu nào" —
        // hội thoại đã dẫn tới bản mô tả, VÀ các ghi chú người dùng ghim lên chính bản đó. Rút ngay sau khi
        // SINH bản nháp (chỗ cũ) là sớm: lúc ấy chưa ai đọc bản nháp nên chỉ còn suy đoán gián tiếp. Ghi
        // tên version thay vì một cờ bool vì Brief duyệt được nhiều lần và mỗi bản có tập ghi chú riêng.
        // Chỉ là vài UPDATE ở đây — việc chắt lọc (một lời gọi LLM) do RequirementMemoryHarvester chạy nền
        // trong task kế tiếp, để màn hình Approve không treo. Xem ChecklistGapMemoryService.
        project.PendingChecklistHarvestVersion = versionName;

        // MỐC DUYỆT của hội thoại. Bản vừa duyệt là bản DUY NHẤT trong dự án có chữ ký người dùng, nên mọi
        // lượt chat trước thời điểm này đã được chính nó chở — vòng soạn Brief sau đó được phép nén phần
        // transcript trước mốc thay vì gửi lại nguyên văn (xem BriefContextWindow). Đếm TẤT CẢ lượt để
        // khớp con trỏ của các tầng bộ nhớ khác (chúng cũng đếm mọi dòng, không lọc).
        project.BriefApprovedTurnCount = await _db.AgentConversations.CountAsync(c => c.ProjectId == projectId);

        // Promote draft folders on disk BEFORE persisting: the doc changes are still only in the
        // change tracker, so if the destructive move fails we return without SaveChangesAsync and
        // the DB stays on the draft — no half-approved state, retryable. Previously an IOException
        // here (e.g. an open .docx) escaped as an HTTP 500.
        try
        {
            // Trang bìa/header/footer của Brief in nhãn phiên bản lúc SINH file ("draft" ⇒ "Bản nháp
            // (chưa duyệt)"). Thư mục draft được move nguyên sang V{n}, nên phải dựng lại file với nhãn
            // V{n} trước khi move — không thì bản đã duyệt vẫn tự nhận là bản nháp. Ghi qua file tạm nên
            // lỗi giữa chừng không làm hỏng bản draft, và rơi vào cùng nhánh PromotionFailed.
            if (!string.IsNullOrWhiteSpace(draftBriefPath) && File.Exists(draftBriefPath))
                RequirementDocumentGenerator.RenderProductBriefDocx(draftBriefPath, project, versionName, productBrief.Content);

            PromoteDraftFolders(WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name), draftDocs.Select(x => x.Folder).Distinct(), versionName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ApproveRequirementResult.PromotionFailed;
        }

        await _db.SaveChangesAsync();

        // Approval is now committed. Sinh AI Design Spec từ Product Brief đã duyệt là một lời gọi LLM chậm —
        // trước đây chạy ĐỒNG BỘ ngay đây làm màn hình Approve treo chờ. Nay đẩy sang một workflow NỀN
        // (panel tiến độ trong chat) để tiến độ report live; worker sinh spec xong sẽ tự khởi động delivery
        // workflow dựng POC. Đây chỉ là vài INSERT (nhanh), nên Approve trả về ngay.
        try
        {
            await _workflowOrchestrator.StartAiDesignSpecWorkflowAsync(projectId, versionName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Requirement {Version} approved for project {ProjectId} but starting the AI Design Spec workflow failed.", versionName, projectId);
            return ApproveRequirementResult.WorkflowStartFailed;
        }

        return ApproveRequirementResult.Approved;
    }

    private void PromoteDraftFolders(string projectKey, IEnumerable<string> phases, string versionName)
    {
        foreach (var phase in phases)
        {
            var draftPath = _workspacePathResolver.GetPhaseDraftPath(projectKey, phase);
            var versionPath = _workspacePathResolver.GetPhaseVersionPath(projectKey, phase, versionName);

            if (!Directory.Exists(draftPath))
                continue;

            if (Directory.Exists(versionPath))
                Directory.Delete(versionPath, true);

            Directory.Move(draftPath, versionPath);
        }
    }
}
