using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Interview;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Requirements;

public record RequirementWorkspaceResult(
    Project Project,
    string SelectedVersion,
    bool BaModelSupportsVision,
    // ĐỪNG TÌM "Điều đã chốt": nhật ký quyết định (Project.DecisionLog) và cổng soát mâu thuẫn dựng trên
    // nó đã gỡ hẳn.
    // Không có danh sách chắt lọc nào ở đây: OpenQuestions ra đời cùng bản đồ bao phủ ở mỗi lượt chat
    // nhưng không có panel nào trên trang render nó — nó làm ngữ cảnh chat của BA (BAChatService). Phạm
    // vi màn hình là bản thiết kế UX (Project.UxBlueprint), xem ở tab «Thiết kế màn hình» của hộp thoại "Chi tiết kỹ thuật" trang POC Review (GetPocReviewQuery).
    // Cũng KHÔNG có danh sách giả định của AI Design Spec: cổng rà giả định giữa spec và POC đã gỡ —
    // duyệt Product Brief là chạy thẳng một mạch tới bản demo.
    IReadOnlyList<CoverageMapItem> Coverage,
    // Id các bản Product Brief có ảnh chụp bảng luồng/bản thiết kế ⇒ popup dựng tab "Trực quan" cho chúng. Chỉ
    // là một cờ: hai cột JSON nặng không được kéo về trang, partial của tab nạp riêng (GetBriefVisualQuery).
    IReadOnlySet<Guid> BriefsWithVisual);

public class GetRequirementWorkspaceQuery
{
    private readonly AppDbContext _db;
    private readonly CoverageChecklist _coverageChecklist;
    private readonly BAAgentResolver _baResolver;

    public GetRequirementWorkspaceQuery(AppDbContext db, CoverageChecklist coverageChecklist, BAAgentResolver baResolver)
    {
        _db = db;
        _coverageChecklist = coverageChecklist;
        _baResolver = baResolver;
    }

    public async Task<RequirementWorkspaceResult?> ExecuteAsync(Guid projectId, string? version = null)
    {
        // Chỉ đọc để render màn hình workspace (controller trả thẳng vào View, không SaveChanges trên đồ
        // thị này) ⇒ AsNoTracking để khỏi tốn change-tracker cho cả Project + Documents + Conversations +
        // WorkflowRuns được Include bên dưới.
        // AsSplitQuery: nhiều collection Include trên cùng một query single-query sẽ JOIN chéo thành tích
        // Descartes |Conversations| × |WorkflowRuns| × |SourceFiles| dòng — trang này reload sau MỖI lượt
        // chat (Chat redirect về Index) nên hội thoại càng dài càng phình. Tách mỗi collection một query.
        // Khung chat chỉ là hội thoại với BA: lọc theo vai để bàn giao cuối của agent delivery mà các dự án
        // CŨ đã lỡ ghi vào AgentConversations (AgentRunService nay không ghi nữa) không hiện thành bubble.
        var project = await _db.Projects
            .AsNoTracking()
            .Include(x => x.Conversations
                .Where(c => c.Agent.RoleKey == AgentRoleKey.BusinessAnalyst)
                .OrderBy(c => c.CreatedAt))
            .Include(x => x.WorkflowRuns.OrderBy(w => w.CreatedAt))
            .Include(x => x.SourceFiles.OrderByDescending(s => s.CreatedAt))
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == projectId);

        if (project == null)
            return null;

        project.WorkflowRuns = VisibleRuns(project.WorkflowRuns, project.ConversationStartedAtUtc);

        // Documents nạp riêng và KHÔNG kéo cột Content: trang chỉ liệt kê tab theo FileName/VersionName,
        // nội dung preview được fetch on-demand qua DocumentPreview — kéo Content (nvarchar(max)) của MỌI
        // phiên bản tài liệu ở mỗi lần vào trang là phần nặng nhất của query cũ mà không ai đọc.
        var documentRows = await _db.ProjectDocuments
                .AsNoTracking()
                .Where(d => d.ProjectId == projectId)
                .Select(d => new
                {
                    d.Id, d.ProjectId, d.AgentId, d.Folder, d.VersionName,
                    d.FileName, d.FilePath, d.TokenUsed, d.CreatedAt,
                    HasVisual = d.FlowMapSnapshot != null || d.UxBlueprintSnapshot != null
                })
                .ToListAsync();
        var briefsWithVisual = documentRows.Where(d => d.HasVisual).Select(d => d.Id).ToHashSet();
        project.Documents = documentRows
            .Select(d => new ProjectDocument
            {
                Id = d.Id,
                ProjectId = d.ProjectId,
                AgentId = d.AgentId,
                Folder = d.Folder,
                VersionName = d.VersionName,
                FileName = d.FileName,
                FilePath = d.FilePath,
                TokenUsed = d.TokenUsed,
                CreatedAt = d.CreatedAt
            })
            .ToList();

        // Cờ vision của model BA đang cấu hình: dùng để cảnh báo trên UI rằng ảnh sẽ KHÔNG được model đọc
        // (chỉ phần text của PDF được dùng) khi model hiện tại không hỗ trợ vision.
        // Qua BAAgentResolver để cờ này nói về ĐÚNG agent BA mà luồng chat sẽ dùng.
        var baSupportsVision = (await _baResolver.FindConfiguredAsync())?.AiModel?.SupportsVision ?? false;

        var selectedVersion = version;
        if (string.IsNullOrWhiteSpace(selectedVersion))
        {
            selectedVersion = project.Documents.Any(x => x.VersionName == "draft")
                ? "draft"
                : project.Documents
                    .Where(x => x.VersionName.StartsWith("V"))
                    .OrderByDescending(x => int.TryParse(x.VersionName.Replace("V", ""), out var n) ? n : 0)
                    .Select(x => x.VersionName)
                    .FirstOrDefault();
        }

        // Panel tiến độ khai thác + "Điều đã chốt" cạnh khung chat: parse từ hai cột text trên Project
        // (đã nạp sẵn ở query trên — không thêm round-trip DB nào).
        // CHƯA CÓ BẢN ĐỒ (dự án vừa tạo, hoặc vừa "New Chat" nên cột bị xoá về null) ⇒ trả KHUNG RỖNG đủ
        // 11 nhóm [CHƯA HỎI] thay vì danh sách rỗng: panel hiện ngay từ lượt đầu để người dùng thấy cuộc
        // phỏng vấn gồm những nhóm gì và có điểm dừng. Xem CoverageChecklist.
        // Câu hỏi nằm ở cột khác, GẮN vào dòng để tooltip của panel vẫn đọc lên đủ "đã ghi nhận … còn
        // thiếu: …" như trước — xem CoverageMapParser.AttachQuestions.
        var coverage = CoverageMapParser.AttachQuestions(
            CoverageMapParser.Parse(project.RequirementCoverageMap),
            InterviewOutlookParser.ParseOpenQuestions(project.OpenQuestions));
        if (coverage.Count == 0)
            coverage = _coverageChecklist.Skeleton();

        return new RequirementWorkspaceResult(
            project,
            selectedVersion ?? "draft",
            baSupportsVision,
            coverage,
            briefsWithVisual);
    }

    // Sau "＋ New Chat", timeline chỉ còn hội thoại mới: run tạo TRƯỚC mốc New Chat thuộc hội thoại đã lưu
    // trữ nên bị ẩn — để nguyên thì thẻ "✓ POC đã tạo xong" đứng trơ ngay dưới lời chào như thể BA vừa dựng
    // POC. Ẩn khỏi trang, không xoá: POC vào qua POC Review, Product Brief vẫn ở sidebar.
    // NGOẠI LỆ: run còn Queued/Running vẫn hiện dù cũ hơn mốc — đang chạy thì người dùng cần thấy tiến độ,
    // và cổng "đang soạn" (draftRunInFlight ở view) phải còn khoá nút soạn Brief tới khi nó xong.
    // WaitingForHuman KHÔNG tính là đang chạy: cổng POC dừng ở trạng thái này lâu dài và chính nó là thẻ cần ẩn.
    internal static List<WorkflowRun> VisibleRuns(IEnumerable<WorkflowRun> runs, DateTime? conversationStartedAtUtc)
        => runs
            .Where(r => conversationStartedAtUtc == null
                || r.CreatedAt >= conversationStartedAtUtc.Value
                || r.Status is WorkflowRunStatus.Queued or WorkflowRunStatus.Running)
            .ToList();
}
