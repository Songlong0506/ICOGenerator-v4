using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Builds;
using ICOGenerator.Services.Workflows;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Quality;

// Một dòng "run thất bại theo giai đoạn": Failed run dừng ở stage nào — cho biết pipeline hay gãy ở đâu.
public record StageBreakdownItem(WorkflowStageKey Stage, string StageLabel, int Count);

// Một dòng của bảng "theo project": gộp hai chặng của cùng một dự án vào một hàng — khai thác yêu cầu
// (phỏng vấn → Brief → POC) rồi giao hàng (run → rework). Hai nhóm cột KHÔNG cùng mẫu lọc năm:
// Elicitation là số liệu trọn đời project (không lọc năm), Delivery chỉ đếm run tạo trong năm đang chọn
// và là null khi project không có run nào trong năm đó (chưa tới chặng giao hàng — view hiện "–").
public record ProjectQualityItem(
    Guid ProjectId,
    string ProjectName,
    ProjectElicitationStats Elicitation,
    ProjectDeliveryStats? Delivery);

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

// Giao hàng của một project trong năm: bao nhiêu run, tỷ lệ xong, và mức RƯỚC VIỆC (revision + bugfix) —
// project phải sửa nhiều vòng là tín hiệu requirement/spec chưa đủ rõ.
public record ProjectDeliveryStats(
    int Runs,
    int Completed,
    int Failed,
    int RevisionRequests,
    int BugFixRounds,
    double? AvgDurationMinutes);

// Độ tin cậy của model: tỷ lệ call thành công + độ trễ trung bình. Token và chi phí theo model thuộc về
// trang Usage — trang này chỉ đo chất lượng.
public record ModelReliabilityItem(
    string ModelId,
    int Calls,
    int SuccessCount,
    double SuccessRate,
    double AvgLatencyMs);

// Tóm tắt các run eval prompt gần nhất (trang Prompt Evals là nguồn chi tiết; đây chỉ là "nhiệt kế"
// đặt cạnh các chỉ số delivery — chất lượng giao hàng và chất lượng prompt nên được nhìn cùng nhau).
public record EvalRunSummaryItem(
    Guid Id,
    string? Note,
    string TargetModelName,
    string? PromptKey,
    double? AverageScore,
    EvalRunStatus Status,
    DateTime CreatedAt);

// Chất lượng CỦA CHÍNH CODE sinh ra, đo trên các run đã đi qua bước Implementation. Khác khối "rước
// việc" ở trên: rework đếm số vòng người/máy phải quay lại, còn khối này trả lời câu hỏi thẳng hơn —
// "thứ pipeline giao ra có biên dịch được không, có qua kiểm thử không, có tới được Pull Request không".
//
// Đây là BASELINE để so trước–sau mỗi thay đổi ở chặng sinh code (đổi prompt, đổi model, đổi ngân sách
// bước, hay đổi hẳn engine sinh code). Không có nó thì mọi tranh luận kiểu "cách này code tốt hơn" chỉ
// còn là cảm tính.
public record CodeQualityVm(
    int RunsWithImplementation,   // số run có ít nhất một bước Implementation hoàn tất
    int RunsMeasured,             // trong số đó, số run CỔNG BIÊN DỊCH thật sự chấm được (Pass/Fail)
    int RunsCompiledFirstTry,     // chấm được và XANH ngay vòng đầu (không cần vòng sửa lỗi biên dịch nào)
    int RunsStillRed,             // chấm được nhưng tới cuối vẫn đỏ (hết ngạch tự sửa)
    double? FirstPassBuildRate,   // RunsCompiledFirstTry / RunsMeasured, %
    int TotalBuildFixRounds,
    double? AvgBuildFixRounds,    // trung bình trên các run ĐO ĐƯỢC
    int RunsReachingTesting,
    int RunsTestPassed,
    double? TestPassRate,
    int RunsReachingPullRequest,
    double? PullRequestRate);     // RunsReachingPullRequest / RunsWithImplementation, %

public record DeliveryQualityVm(
    int SelectedYear,
    IReadOnlyList<int> AvailableYears,
    // ----- Kết quả run -----
    int TotalRuns,
    int CompletedRuns,
    int FailedRuns,
    int CanceledRuns,
    int InProgressRuns,
    double CompletionRate,   // completed / (số run đã kết thúc: completed + failed + canceled)
    double FailureRate,
    double? AvgDurationMinutes,
    // ----- Rước việc (rework) -----
    int TotalRevisionRequests,
    int TotalBugFixRounds,
    int RunsNeedingRevision,
    int RunsNeedingBugFix,
    double ReworkRate,       // (số run cần revision HOẶC bugfix) / tổng run
    // ----- Phân rã -----
    IReadOnlyList<StageBreakdownItem> FailedByStage,
    // Bảng theo project: HỢP của project có run trong năm và project tạo trong năm có hoạt động khai thác.
    IReadOnlyList<ProjectQualityItem> Projects,
    IReadOnlyList<ModelReliabilityItem> Models,
    // ----- Phễu khai thác yêu cầu: trung bình trên project TẠO trong năm có hoạt động (FunnelProjectCount) -----
    int FunnelProjectCount,
    double? AvgFunnelUserTurns,
    double? AvgFunnelBriefRewrites,
    double? AvgFunnelPocComments,
    // ----- Chất lượng code sinh ra -----
    CodeQualityVm CodeQuality,
    // ----- Prompt eval (không lọc theo năm — chỉ là các run gần nhất) -----
    IReadOnlyList<EvalRunSummaryItem> RecentEvalRuns);

/// <summary>
/// Tổng hợp "sức khỏe" quy trình giao hàng từ dữ liệu đã có (WorkflowRun + AgentTask + AgentModelCallLog):
/// tỷ lệ hoàn tất/thất bại, thời gian giao hàng, và mức rước việc (revision + bugfix). Cố ý KHÔNG có số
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

        // ----- Runs của năm đang chọn (một dòng / run) -----
        var runs = await _db.WorkflowRuns.AsNoTracking()
            .Where(r => r.CreatedAt.Year == selectedYear)
            .Select(r => new RunRow(
                r.Id,
                r.ProjectId,
                r.Status,
                r.CurrentStage,
                r.StartedAt,
                r.FinishedAt))
            .ToListAsync(cancellationToken);

        var runIds = runs.Select(r => r.Id).ToList();

        // ----- Rước việc: gộp AgentTask theo run (revision = task có RevisionFeedback; bugfix = task BugFix) -----
        var reworkByRun = (await _db.AgentTasks.AsNoTracking()
                .Where(t => t.WorkflowRun.CreatedAt.Year == selectedYear)
                .GroupBy(t => t.WorkflowRunId)
                .Select(g => new
                {
                    RunId = g.Key,
                    Revisions = g.Sum(x => x.RevisionFeedback != null ? 1 : 0),
                    BugFixes = g.Sum(x => x.Type == AgentTaskType.BugFix ? 1 : 0)
                })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.RunId, x => (x.Revisions, x.BugFixes));

        // ----- Độ tin cậy model: mọi call trong năm (kể cả chat BA) — đo endpoint/model, không chỉ delivery. -----
        var modelAgg = await _db.AgentModelCallLogs.AsNoTracking()
            .Where(x => x.CreatedAt.Year == selectedYear)
            .GroupBy(x => new { x.ModelId })
            .Select(g => new
            {
                g.Key.ModelId,
                Calls = g.Count(),
                SuccessCount = g.Sum(x => x.IsSuccess ? 1 : 0),
                DurationSum = g.Sum(x => x.DurationMs)
            })
            .ToListAsync(cancellationToken);

        var models = modelAgg
            .Select(m => new ModelReliabilityItem(
                string.IsNullOrWhiteSpace(m.ModelId) ? "(unknown)" : m.ModelId,
                m.Calls,
                m.SuccessCount,
                m.Calls == 0 ? 0 : Math.Round(m.SuccessCount * 100d / m.Calls, 1),
                m.Calls == 0 ? 0 : Math.Round((double)m.DurationSum / m.Calls, 0)))
            .OrderByDescending(m => m.Calls)
            .ToList();

        // ----- Kết quả run -----
        var completed = runs.Count(r => r.Status == WorkflowRunStatus.Completed);
        var failed = runs.Count(r => r.Status == WorkflowRunStatus.Failed);
        var canceled = runs.Count(r => r.Status == WorkflowRunStatus.Canceled);
        var inProgress = runs.Count(r => r.Status is WorkflowRunStatus.Queued or WorkflowRunStatus.Running or WorkflowRunStatus.WaitingForHuman);
        var finishedTerminal = completed + failed + canceled;

        var completedDurations = runs
            .Where(r => r.Status == WorkflowRunStatus.Completed && r.StartedAt.HasValue && r.FinishedAt.HasValue)
            .Select(r => (r.FinishedAt!.Value - r.StartedAt!.Value).TotalMinutes)
            .Where(m => m >= 0)
            .ToList();

        // ----- Rework tổng -----
        var totalRevisions = reworkByRun.Values.Sum(v => v.Revisions);
        var totalBugFixes = reworkByRun.Values.Sum(v => v.BugFixes);
        var runsNeedingRevision = reworkByRun.Values.Count(v => v.Revisions > 0);
        var runsNeedingBugFix = reworkByRun.Values.Count(v => v.BugFixes > 0);
        var runsNeedingRework = reworkByRun.Values.Count(v => v.Revisions > 0 || v.BugFixes > 0);

        // ----- Failed theo stage -----
        var failedByStage = runs
            .Where(r => r.Status == WorkflowRunStatus.Failed)
            .GroupBy(r => r.CurrentStage)
            .Select(g => new StageBreakdownItem(g.Key, g.Key.GetTitle(), g.Count()))
            .OrderByDescending(x => x.Count)
            .ToList();

        // ----- Phễu khai thác yêu cầu -----
        // Hai tập project: (1) project TẠO trong năm — mẫu của ba thẻ trung bình (baseline so tác dụng các
        // thay đổi prompt/flow, không phụ thuộc run); (2) project có run trong năm — đã nằm sẵn trong bảng
        // theo project nên cũng cần cột khai thác của chúng dù tạo năm khác. Đo trên HỢP hai tập, trung
        // bình chỉ lấy tập (1).
        // Số liệu lấy từ dữ liệu sẵn có: lượt user trong hội thoại hiện hành (global filter đã bỏ phần
        // lưu trữ của "New Chat"), số revision Product Brief trừ lần ghi đầu của mỗi document, và số
        // ghi chú ghim trên POC.
        var runProjectIds = runs.Select(r => r.ProjectId).Distinct().ToList();
        var tableProjects = await _db.Projects.AsNoTracking()
            .Where(p => p.CreatedAt.Year == selectedYear || runProjectIds.Contains(p.Id))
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

        // ----- Chất lượng CODE sinh ra -----
        // Nạp Output cho ĐÚNG bốn loại task cần đọc kết luận (cổng biên dịch + verdict kiểm thử + mốc
        // bàn giao). Đây là truy vấn duy nhất của trang mang theo text dài, nên nó phải hẹp: các loại
        // task khác (POC, tài liệu, review) không có kết luận máy-đọc-được nào để lấy.
        var codeTasks = await _db.AgentTasks.AsNoTracking()
            .Where(t => t.WorkflowRun.CreatedAt.Year == selectedYear
                        && t.Status == AgentTaskStatus.Completed
                        && (t.Type == AgentTaskType.Implementation
                            || t.Type == AgentTaskType.BuildFix
                            || t.Type == AgentTaskType.Testing
                            || t.Type == AgentTaskType.PullRequest))
            .Select(t => new CodeTaskRow(t.WorkflowRunId, t.Type, t.Output, t.FinishedAt ?? t.CreatedAt))
            .ToListAsync(cancellationToken);

        var codeQuality = BuildCodeQuality(codeTasks);

        // ----- Prompt eval gần nhất (nhiệt kế; chi tiết ở trang Prompt Evals) -----
        var recentEvalRuns = await _db.EvalRuns.AsNoTracking()
            .OrderByDescending(x => x.CreatedAt)
            .Take(5)
            .Select(x => new EvalRunSummaryItem(x.Id, x.Note, x.TargetModelName, x.PromptKey, x.AverageScore, x.Status, x.CreatedAt))
            .ToListAsync(cancellationToken);

        // ----- Theo project: một hàng gộp khai thác + giao hàng -----
        var deliveryByProject = runs
            .GroupBy(r => r.ProjectId)
            .ToDictionary(g => g.Key, g =>
            {
                var ids = g.Select(r => r.Id).ToList();
                var durations = g
                    .Where(r => r.Status == WorkflowRunStatus.Completed && r.StartedAt.HasValue && r.FinishedAt.HasValue)
                    .Select(r => (r.FinishedAt!.Value - r.StartedAt!.Value).TotalMinutes)
                    .Where(m => m >= 0)
                    .ToList();
                return new ProjectDeliveryStats(
                    g.Count(),
                    g.Count(r => r.Status == WorkflowRunStatus.Completed),
                    g.Count(r => r.Status == WorkflowRunStatus.Failed),
                    ids.Sum(id => reworkByRun.TryGetValue(id, out var v) ? v.Revisions : 0),
                    ids.Sum(id => reworkByRun.TryGetValue(id, out var v) ? v.BugFixes : 0),
                    durations.Count == 0 ? null : Math.Round(durations.Average(), 1));
            });

        // Hàng của bảng: project có run trong năm, cộng project tạo trong năm đã có hoạt động khai thác
        // (chưa có run — nhóm Delivery trống). Project tạo trong năm mà chưa làm gì thì bỏ, như phễu cũ.
        // Sắp: số run giảm dần; project chưa có run xếp sau, mới tạo trước.
        var projects = tableProjects
            .Where(p => deliveryByProject.ContainsKey(p.Id) || elicitationByProject[p.Id].HasActivity)
            .Select(p => new
            {
                p.CreatedAt,
                Item = new ProjectQualityItem(p.Id, p.Name, elicitationByProject[p.Id], deliveryByProject.GetValueOrDefault(p.Id))
            })
            .OrderByDescending(x => x.Item.Delivery?.Runs ?? 0)
            .ThenByDescending(x => x.Item.Delivery is null ? x.CreatedAt : DateTime.MinValue)
            .ThenBy(x => x.Item.ProjectName)
            .Select(x => x.Item)
            .ToList();

        return new DeliveryQualityVm(
            selectedYear,
            availableYears,
            runs.Count,
            completed,
            failed,
            canceled,
            inProgress,
            finishedTerminal == 0 ? 0 : Math.Round(completed * 100d / finishedTerminal, 1),
            finishedTerminal == 0 ? 0 : Math.Round(failed * 100d / finishedTerminal, 1),
            completedDurations.Count == 0 ? null : Math.Round(completedDurations.Average(), 1),
            totalRevisions,
            totalBugFixes,
            runsNeedingRevision,
            runsNeedingBugFix,
            runs.Count == 0 ? 0 : Math.Round(runsNeedingRework * 100d / runs.Count, 1),
            failedByStage,
            projects,
            models,
            funnelCohort.Count,
            avgUserTurns,
            avgBriefRewrites,
            avgPocComments,
            codeQuality,
            recentEvalRuns);
    }

    /// <summary>
    /// Gộp các chỉ số chất lượng code theo RUN.
    /// <para>
    /// Hai luật đọc quan trọng, cả hai đều là chỗ dễ nói dối bằng số:
    /// </para>
    /// <para>
    /// 1. <b>Mẫu số của tỷ lệ build là các run ĐO ĐƯỢC</b>, không phải mọi run. Run chạy TRƯỚC khi có
    /// cổng biên dịch (<see cref="BuildVerdict.Unknown"/>) và run mà cổng tự bỏ qua
    /// (<see cref="BuildVerdict.Skipped"/> — không dò ra dự án, hoặc <c>npm install</c> hỏng vì mạng)
    /// KHÔNG được tính là "biên dịch được", mà cũng không được tính là trượt. Gộp chúng vào mẫu số là
    /// tỷ lệ tụt xuống vì lý do chẳng liên quan gì tới chất lượng code, đúng lúc người ta định dùng con
    /// số này để quyết định.
    /// </para>
    /// <para>
    /// 2. <b>Kết luận của một run là kết luận của lượt chấm CUỐI CÙNG.</b> Một run phải qua ba vòng sửa
    /// lỗi biên dịch rồi mới xanh vẫn là một run "xanh" — nhưng KHÔNG phải "xanh ngay lần đầu"; đó là
    /// hai cột riêng vì chúng trả lời hai câu hỏi khác nhau ("giao được không" và "giao được ngay không").
    /// </para>
    /// </summary>
    private static CodeQualityVm BuildCodeQuality(IReadOnlyList<CodeTaskRow> tasks)
    {
        var runsWithImplementation = 0;
        var runsMeasured = 0;
        var runsFirstTry = 0;
        var runsStillRed = 0;
        var totalBuildFixRounds = 0;
        var buildFixRoundsMeasured = 0;
        var runsReachingTesting = 0;
        var runsTestPassed = 0;
        var runsReachingPr = 0;

        foreach (var group in tasks.GroupBy(t => t.RunId))
        {
            var rows = group.OrderBy(t => t.FinishedAt).ToList();

            var buildRows = rows.Where(t => t.Type is AgentTaskType.Implementation or AgentTaskType.BuildFix).ToList();
            if (buildRows.Count == 0)
                continue; // run chưa từng tới bước sinh code — không thuộc phép đo này.

            runsWithImplementation++;

            var buildFixRounds = buildRows.Count(t => t.Type == AgentTaskType.BuildFix);
            totalBuildFixRounds += buildFixRounds;

            var verdict = BuildVerdictParser.Parse(buildRows[^1].Output);
            if (verdict is BuildVerdict.Pass or BuildVerdict.Fail)
            {
                runsMeasured++;
                buildFixRoundsMeasured += buildFixRounds;
                if (verdict == BuildVerdict.Pass && buildFixRounds == 0) runsFirstTry++;
                if (verdict == BuildVerdict.Fail) runsStillRed++;
            }

            var testingRows = rows.Where(t => t.Type == AgentTaskType.Testing).ToList();
            if (testingRows.Count > 0)
            {
                runsReachingTesting++;
                // Cùng luật với worker: verdict không rõ được coi như PASS (xem TestVerdictParser).
                if (TestVerdictParser.Parse(testingRows[^1].Output) != TestVerdict.Fail)
                    runsTestPassed++;
            }

            if (rows.Any(t => t.Type == AgentTaskType.PullRequest))
                runsReachingPr++;
        }

        return new CodeQualityVm(
            runsWithImplementation,
            runsMeasured,
            runsFirstTry,
            runsStillRed,
            runsMeasured == 0 ? null : Math.Round(runsFirstTry * 100d / runsMeasured, 1),
            totalBuildFixRounds,
            runsMeasured == 0 ? null : Math.Round((double)buildFixRoundsMeasured / runsMeasured, 2),
            runsReachingTesting,
            runsTestPassed,
            runsReachingTesting == 0 ? null : Math.Round(runsTestPassed * 100d / runsReachingTesting, 1),
            runsReachingPr,
            runsWithImplementation == 0 ? null : Math.Round(runsReachingPr * 100d / runsWithImplementation, 1));
    }

    // Một task có kết luận máy-đọc-được, rút gọn cho phép gộp trong RAM.
    private sealed record CodeTaskRow(Guid RunId, AgentTaskType Type, string? Output, DateTime FinishedAt);

    // Dòng run rút gọn cho tổng hợp trong RAM.
    private sealed record RunRow(
        Guid Id,
        Guid ProjectId,
        WorkflowRunStatus Status,
        WorkflowStageKey CurrentStage,
        DateTime? StartedAt,
        DateTime? FinishedAt);
}
