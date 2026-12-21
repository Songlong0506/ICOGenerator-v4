using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Quality;

// Một dòng của bảng "theo project": số liệu khai thác yêu cầu (phỏng vấn → Brief → POC) trọn đời project,
// không lọc năm — năm chỉ quyết định project nào có hàng (xem GetDeliveryQualityQuery).
public record ProjectQualityItem(
    Guid ProjectId,
    string ProjectName,
    ProjectElicitationStats Elicitation);

// Phễu khai thác yêu cầu của một project: cuộc phỏng vấn tốn bao nhiêu lượt, Brief phải viết lại mấy lần,
// POC bị ghim bao nhiêu ghi chú. Ba con số này là "đồng hồ" đo tác dụng của mọi thay đổi prompt/flow ở
// chặng requirement → POC: cải tiến thật thì các số này giảm dần qua các dự án.
public record ProjectElicitationStats(
    int UserTurns,          // số lượt NGƯỜI DÙNG phải trả lời trong phỏng vấn (hội thoại hiện hành)
    int BriefRewrites,      // số lần Product Brief bị ghi lại SAU bản đầu (revision - lần ghi đầu)
    int PocComments)        // số ghi chú ghim trên POC
{
    public bool HasActivity => UserTurns > 0 || BriefRewrites > 0 || PocComments > 0;
}

// Độ tin cậy của model: tỷ lệ call thành công. Token và chi phí theo model thuộc về trang Usage — trang này
// chỉ đo chất lượng.
public record ModelReliabilityItem(
    string ModelId,
    int Calls,
    int SuccessCount,
    double SuccessRate);

public record DeliveryQualityVm(
    int SelectedYear,
    IReadOnlyList<int> AvailableYears,
    int TotalRuns,           // số run trong năm — chỉ để quyết định hiện khối độ tin cậy model hay trạng thái rỗng
    // Bảng theo project: HỢP của project có run trong năm và project tạo trong năm có hoạt động khai thác.
    IReadOnlyList<ProjectQualityItem> Projects,
    IReadOnlyList<ModelReliabilityItem> Models,
    // ----- Phễu khai thác yêu cầu: trung bình trên project TẠO trong năm có hoạt động (FunnelProjectCount) -----
    int FunnelProjectCount,
    double? AvgFunnelUserTurns,
    double? AvgFunnelBriefRewrites,
    double? AvgFunnelPocComments,
    // Thời gian sinh trung bình (phút) — trung bình trên từng LƯỢT sinh của project tạo trong năm, không phải
    // trên project: Product Brief = task "Write Requirement" hoàn tất có ra tài liệu (bỏ lượt chỉ hỏi thêm);
    // POC = task PocPreview dựng MỚI hoàn tất (bỏ lượt sửa theo revision — đó là chỉnh một phần, không cùng cỡ).
    double? AvgBriefGenerationMinutes,
    int BriefGenerations,
    double? AvgPocGenerationMinutes,
    int PocGenerations);

/// <summary>
/// Tổng hợp chất lượng quy trình từ dữ liệu đã có (WorkflowRun + AgentTask + AgentModelCallLog): độ tin cậy
/// model và phễu khai thác yêu cầu (kèm thời gian sinh Product Brief/POC). Cố ý KHÔNG có số
/// chi phí/token — đó là việc của trang Usage; trang này chỉ nhìn CHẤT LƯỢNG/THÔNG LƯỢNG. Lọc theo năm như Usage.
/// </summary>
public class GetDeliveryQualityQuery
{
    private readonly AppDbContext _db;
    public GetDeliveryQualityQuery(AppDbContext db) => _db = db;

    public async Task<DeliveryQualityVm> ExecuteAsync(int? year = null, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        var availableYears = (await _db.WorkflowRuns.AsNoTracking()
                .Select(r => r.CreatedAt.Year)
                .Distinct()
                .ToListAsync(cancellationToken))
            .Append(now.Year)
            .Distinct()
            .OrderByDescending(y => y)
            .ToList();

        var selectedYear = year is int y && availableYears.Contains(y) ? y : now.Year;

        // Lọc năm bằng khoảng [01/01, 01/01 năm sau) thay vì CreatedAt.Year == …: DATEPART trên cột không
        // dùng được index CreatedAt ⇒ quét toàn bảng AgentModelCallLogs (bảng lớn nhất) mỗi lần mở trang.
        var yearStart = new DateTime(selectedYear, 1, 1);
        var yearEnd = yearStart.AddYears(1);

        // ----- Số run của năm đang chọn theo project -----
        var runsByProject = (await _db.WorkflowRuns.AsNoTracking()
                .Where(r => r.CreatedAt >= yearStart && r.CreatedAt < yearEnd)
                .GroupBy(r => r.ProjectId)
                .Select(g => new { ProjectId = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.ProjectId, x => x.Count);
        var totalRuns = runsByProject.Values.Sum();

        // ----- Độ tin cậy model: mọi call trong năm (kể cả chat BA) — đo endpoint/model, không chỉ delivery. -----
        var modelAgg = await _db.AgentModelCallLogs.AsNoTracking()
            .Where(x => x.CreatedAt >= yearStart && x.CreatedAt < yearEnd)
            .GroupBy(x => new { x.ModelId })
            .Select(g => new
            {
                g.Key.ModelId,
                Calls = g.Count(),
                SuccessCount = g.Sum(x => x.IsSuccess ? 1 : 0)
            })
            .ToListAsync(cancellationToken);

        var models = modelAgg
            .Select(m => new ModelReliabilityItem(
                string.IsNullOrWhiteSpace(m.ModelId) ? "(unknown)" : m.ModelId,
                m.Calls,
                m.SuccessCount,
                m.Calls == 0 ? 0 : Math.Round(m.SuccessCount * 100d / m.Calls, 1)))
            .OrderByDescending(m => m.Calls)
            .ToList();

        // ----- Phễu khai thác yêu cầu -----
        // Hai tập project: (1) project TẠO trong năm — mẫu của ba thẻ trung bình (baseline so tác dụng các
        // thay đổi prompt/flow, không phụ thuộc run); (2) project có run trong năm — đã nằm sẵn trong bảng
        // theo project nên cũng cần cột khai thác của chúng dù tạo năm khác. Đo trên HỢP hai tập, trung
        // bình chỉ lấy tập (1).
        // Số liệu lấy từ dữ liệu sẵn có: lượt user trong hội thoại hiện hành (global filter đã bỏ phần
        // lưu trữ của "New Chat"), số revision Product Brief trừ lần ghi đầu của mỗi document, và số
        // ghi chú ghim trên POC.
        var runProjectIds = runsByProject.Keys.ToList();
        var tableProjects = await _db.Projects.AsNoTracking()
            .Where(p => (p.CreatedAt >= yearStart && p.CreatedAt < yearEnd) || runProjectIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, p.CreatedAt })
            .ToListAsync(cancellationToken);

        var elicitationByProject = new Dictionary<Guid, ProjectElicitationStats>();
        if (tableProjects.Count > 0)
        {
            var projectIds = tableProjects.Select(p => p.Id).ToList();

            var userTurnsByProject = (await _db.AgentConversations.AsNoTracking()
                    .Where(c => projectIds.Contains(c.ProjectId) && c.Role != "assistant")
                    .GroupBy(c => c.ProjectId)
                    .Select(g => new { ProjectId = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken))
                .ToDictionary(x => x.ProjectId, x => x.Count);

            // revisions - số document = số lần GHI LẠI (mỗi document luôn có revision 1 là bản đầu).
            var briefAgg = (await _db.ProjectDocumentRevisions.AsNoTracking()
                    .Where(r => projectIds.Contains(r.ProjectDocument.ProjectId) && r.ProjectDocument.FileName == "ProductBrief.docx")
                    .GroupBy(r => r.ProjectDocument.ProjectId)
                    .Select(g => new { ProjectId = g.Key, Revisions = g.Count(), Documents = g.Select(x => x.ProjectDocumentId).Distinct().Count() })
                    .ToListAsync(cancellationToken))
                .ToDictionary(x => x.ProjectId, x => Math.Max(0, x.Revisions - x.Documents));

            // Bản nháp khách chưa gửi chưa phải là góp ý dự án nhận được.
            var pocByProject = (await _db.PocComments.AsNoTracking()
                    .Where(c => projectIds.Contains(c.ProjectId) && c.Status != PocCommentStatus.GuestDraft)
                    .GroupBy(c => c.ProjectId)
                    .Select(g => new { ProjectId = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken))
                .ToDictionary(x => x.ProjectId, x => x.Count);

            elicitationByProject = projectIds.ToDictionary(id => id, id => new ProjectElicitationStats(
                userTurnsByProject.GetValueOrDefault(id),
                briefAgg.GetValueOrDefault(id),
                pocByProject.GetValueOrDefault(id)));
        }

        // Mẫu của thẻ trung bình: project tạo trong năm CÓ hoạt động — project trống chỉ gây nhiễu trung bình.
        var funnelCohort = tableProjects
            .Where(p => p.CreatedAt.Year == selectedYear && elicitationByProject[p.Id].HasActivity)
            .Select(p => elicitationByProject[p.Id])
            .ToList();
        double? avgUserTurns = null, avgBriefRewrites = null, avgPocComments = null;
        if (funnelCohort.Count > 0)
        {
            avgUserTurns = Math.Round(funnelCohort.Average(f => f.UserTurns), 1);
            avgBriefRewrites = Math.Round(funnelCohort.Average(f => f.BriefRewrites), 1);
            avgPocComments = Math.Round(funnelCohort.Average(f => f.PocComments), 1);
        }

        // ----- Thời gian sinh Product Brief / POC -----
        // Cùng mẫu với các thẻ trung bình ở trên (project TẠO trong năm). Thời lượng là StartedAt → FinishedAt
        // của task — gồm cả LLM lẫn tầng tự kiểm/dựng demo, đúng thứ người dùng phải chờ.
        var cohortProjectIds = tableProjects.Where(p => p.CreatedAt.Year == selectedYear).Select(p => p.Id).ToList();
        var generationTasks = cohortProjectIds.Count == 0
            ? []
            : await _db.AgentTasks.AsNoTracking()
                .Where(t => cohortProjectIds.Contains(t.ProjectId)
                            && t.Status == AgentTaskStatus.Completed
                            && t.StartedAt != null && t.FinishedAt != null
                            && ((t.Type == AgentTaskType.RequirementAnalysis && t.Output != RequirementDraftMarkers.NeedsMoreInfo)
                                || (t.Type == AgentTaskType.PocPreview && t.RevisionFeedback == null)))
                .Select(t => new { t.Type, StartedAt = t.StartedAt!.Value, FinishedAt = t.FinishedAt!.Value })
                .ToListAsync(cancellationToken);

        List<double> GenerationMinutes(AgentTaskType type) => generationTasks
            .Where(t => t.Type == type)
            .Select(t => (t.FinishedAt - t.StartedAt).TotalMinutes)
            .Where(m => m >= 0)
            .ToList();
        var briefMinutes = GenerationMinutes(AgentTaskType.RequirementAnalysis);
        var pocMinutes = GenerationMinutes(AgentTaskType.PocPreview);

        // Hàng của bảng: project có run trong năm, cộng project tạo trong năm đã có hoạt động khai thác.
        // Project tạo trong năm mà chưa làm gì thì bỏ. Sắp: số run trong năm giảm dần; project chưa có
        // run xếp sau, mới tạo trước.
        var projects = tableProjects
            .Where(p => runsByProject.ContainsKey(p.Id) || elicitationByProject[p.Id].HasActivity)
            .Select(p => new
            {
                p.CreatedAt,
                Runs = runsByProject.GetValueOrDefault(p.Id),
                Item = new ProjectQualityItem(p.Id, p.Name, elicitationByProject[p.Id])
            })
            .OrderByDescending(x => x.Runs)
            .ThenByDescending(x => x.Runs == 0 ? x.CreatedAt : DateTime.MinValue)
            .ThenBy(x => x.Item.ProjectName)
            .Select(x => x.Item)
            .ToList();

        return new DeliveryQualityVm(
            selectedYear,
            availableYears,
            totalRuns,
            projects,
            models,
            funnelCohort.Count,
            avgUserTurns,
            avgBriefRewrites,
            avgPocComments,
            briefMinutes.Count == 0 ? null : Math.Round(briefMinutes.Average(), 1),
            briefMinutes.Count,
            pocMinutes.Count == 0 ? null : Math.Round(pocMinutes.Average(), 1),
            pocMinutes.Count);
    }
}
