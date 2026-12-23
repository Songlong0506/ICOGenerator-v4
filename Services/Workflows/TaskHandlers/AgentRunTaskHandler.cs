using ICOGenerator.Localization;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain;
using ICOGenerator.Services.Agents;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Tools;
using Microsoft.EntityFrameworkCore;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Repositories;
using ICOGenerator.Services.Requirements.Sources;
using ICOGenerator.Configuration;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Poc.Handoff;
using Microsoft.Extensions.Options;

namespace ICOGenerator.Services.Workflows.TaskHandlers;

/// <summary>
/// Đường CHUNG của mọi bước delivery chưa có handler riêng (POC, Architecture, Implementation, BuildFix,
/// Code Review, Testing, BugFix, Pull Request…): một lượt agent theo prompt của bước
/// (<see cref="WorkflowTaskPromptBuilder"/>), có checkpoint để chạy tiếp sau khi hỏng. Bước POC thêm phần
/// chuẩn bị (template, UAT, quy ước trình bày, ghi chú hoãn) và cổng kịch bản nghiệm thu; bước
/// Implementation/PR thêm phần dựng repo đích. Xong thì giao <see cref="DeliveryPipelineAdvancer"/> quyết định
/// run đi đâu tiếp.
/// </summary>
internal sealed class AgentRunTaskHandler : IAgentTaskHandler
{
    private readonly IWorkflowProgressReporter _progress;
    private readonly ILogger<AgentRunTaskHandler> _logger;
    private readonly IWebHostEnvironment _environment;
    private readonly DeliveryPipelineAdvancer _pipeline;

    public AgentRunTaskHandler(IWorkflowProgressReporter progress, ILogger<AgentRunTaskHandler> logger,
        IWebHostEnvironment environment, DeliveryPipelineAdvancer pipeline)
    {
        _progress = progress;
        _logger = logger;
        _environment = environment;
        _pipeline = pipeline;
    }

    /// <summary>Bước nào cần bộ khung Bosch có sẵn trên đĩa trước khi agent chạy.</summary>
    internal static bool NeedsBoschTemplate(AgentTaskType taskType, bool useBoschTemplate) =>
        useBoschTemplate && taskType is (AgentTaskType.ArchitectureDesign or AgentTaskType.Implementation);

    public async Task HandleAsync(AgentTaskContext context, CancellationToken cancellationToken)
    {
        var (scope, db, task, notifier, gateProgress) = context;
        var agentRunService = scope.ServiceProvider.GetRequiredService<AgentRunService>();

        var project = await db.Projects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == task.ProjectId, cancellationToken)
            ?? throw new InvalidOperationException(Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.5", task.ProjectId));

        // CHẠY TIẾP hay CHẠY MỚI. Task này từng chạy (Retry sau khi Failed, hoặc reaper re-queue sau khi
        // app restart) và lượt agent của nó đã xong ít nhất một bước ⇒ có checkpoint: hội thoại agent
        // được khôi phục và chạy tiếp đúng bước bị hỏng, thay vì dựng lại từ đầu và trả lại toàn bộ số
        // token đã tiêu. Quyết định MỘT lần ở đây vì mọi khâu chuẩn bị "cho một lượt mới" bên dưới
        // (ghi đè bản demo về template, sinh lại UAT, đường dựng một lượt) đều phải theo đúng nó: sản
        // phẩm của các bước đã xong nằm trên đĩa, chuẩn bị lại là xoá chính thứ hội thoại đang nói tới.
        // Task CHỈNH SỬA là một AgentTask mới nên không bao giờ thừa hưởng checkpoint của vòng trước.
        var checkpoints = scope.ServiceProvider.GetRequiredService<AgentRunCheckpointStore>();
        var resumeFrom = await checkpoints.TryLoadAsync(task.Id, cancellationToken);
        if (resumeFrom != null)
            _progress.Report(task.WorkflowRunId, "setup",
                Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.18", resumeFrom.CompletedSteps, resumeFrom.CompletedSteps + 1));

        // Vòng DỰNG MỚI của POC theo nghĩa "bắt đầu từ template trống": không phải vòng chỉnh sửa, và
        // cũng không phải chạy tiếp một lượt dựng đang dở.
        var freshPocBuild = task.Type == AgentTaskType.PocPreview && task.RevisionFeedback == null && resumeFrom == null;

        // Kịch bản nghiệm thu (UAT) của bước POC — sinh TRƯỚC khi agent đặt bút, không phải sau. Trước
        // đây bộ này sinh sau khi POC dựng xong và chỉ để NGƯỜI đọc trên trang review, nên Developer
        // agent dựng POC mà không biết mình sẽ bị nghiệm thu bằng đường đi nào, còn mọi assertion máy
        // chạy đều do chính agent viết (cùng tác giả, cùng cách hiểu, sai cùng nhau). Sinh trước ⇒ nó
        // vừa là ĐÍCH trong prompt, vừa là cổng đối chiếu độc lập ở AuditPocContent.
        UatScenarioSet? uatScenarios = null;

        // Quy ước trình bày đã chốt của dự án — các góp ý giao diện người dùng đã ghim ở những vòng
        // trước và Dev đã sửa theo. Bản demo mang chúng bị EnsureDesignAssetsAsync ghi đè về template
        // ở mỗi vòng dựng mới, nên đây là đường DUY NHẤT chúng còn tới được agent.
        PocUiConventionSet? uiConventions = null;

        // Ghi chú chỉnh trình bày bị HOÃN ở lượt gửi trước (cùng lượt đó có ghi chú đi đường tài liệu,
        // nên bản demo cũ sắp bị thay). Chỉ vòng DỰNG MỚI mang chúng — vòng chỉnh sửa đã có ghi chú
        // của riêng nó và đang vá đúng bản demo người dùng vừa xem. Xem PocDeferredFeedbackService.
        IReadOnlyList<PocComment> deferredPocComments = Array.Empty<PocComment>();

        // Bản demo của lượt này dựng theo ĐẶC TẢ MÀN HÌNH (định dạng spec) hay viết HTML. Lượt dựng mới theo cấu
        // hình Poc:Format; lượt sửa / chạy tiếp theo đúng định dạng của bản demo đang có trên đĩa — đổi định dạng
        // giữa chừng là đổi cả cách agent được dạy sửa nó.
        var pocScreenSpec = false;

        // POC template chỉ cần cho bước POC preview.
        if (task.Type == AgentTaskType.PocPreview)
        {
            // Task CHỈNH SỬA giữ nguyên POC hiện có để agent sửa theo nhận xét — re-seed ở đây
            // sẽ ghi đè poc-demo.html về placeholder và xoá sạch sản phẩm lần trước. Lượt CHẠY TIẾP
            // cũng vậy: các màn hình đã dựng ở lần thử trước nằm trong chính file đó.
            if (freshPocBuild)
            {
                _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.6"));
                await EnsureDesignAssetsAsync(scope, db, task.ProjectId);
                ClearPocApproval(scope, project);
            }

            // Đưa AI Design Spec của run này (task.Input) cho AuditPocContent qua PocTools
            // CÙNG SCOPE (agentRunService và tool registry cùng resolve instance scoped này), để
            // audit đối chiếu ĐỘ PHỦ so với spec — màn hình thiếu, business rule chưa chạy —
            // thay vì chỉ soát wiring nội bộ rồi "OK" trên một POC mới phủ nửa spec.
            var pocTools = scope.ServiceProvider.GetRequiredService<PocTools>();
            pocTools.SetPocSpec(task.Input);
            // Bối cảnh cho tầng Visual QA (agent UI/UX vision chấm ảnh): spec gốc + project/run để log.
            pocTools.SetPocReviewContext(task.Input, task.ProjectId, task.WorkflowRunId);
            // Dữ liệu mẫu THẬT (Excel/Word người dùng đính kèm) làm chuẩn đối chiếu cho audit: cùng
            // nguồn đã nạp vào prompt sinh spec, giờ dùng để KIỂM CHỨNG POC có demo bằng danh mục của
            // đơn vị yêu cầu không — thay vì chỉ hy vọng prompt được nghe lời.
            pocTools.SetPocRealSampleData(
                await RealSampleDataReader.ReadAsync(db, task.ProjectId, cancellationToken));

            pocScreenSpec = await PreparePocFormatAsync(scope, project, task, pocTools, freshPocBuild, cancellationToken);

            // Vòng CHỈNH SỬA dùng lại bộ kịch bản đã sinh (spec không đổi) — sinh lại chỉ tốn một lời
            // gọi LLM và làm lệch đích giữa hai vòng. Fail-open: sinh lỗi ⇒ bộ rỗng, mọi tầng UAT tự bỏ qua.
            // Lượt CHẠY TIẾP cũng dùng lại: hội thoại đã khôi phục được viết theo đúng bộ kịch bản cũ.
            // Lượt DỰNG MỚI chỉ sinh lại khi spec đã đổi kể từ lần sinh trước (vd. Thử lại sau khi lần trước
            // chết ngay lời gọi model đầu tiên — chưa có checkpoint nên đó là một lượt mới).
            var uatService = scope.ServiceProvider.GetRequiredService<UatScenarioService>();
            if (freshPocBuild)
            {
                if (await uatService.IsCurrentAsync(task.ProjectId, project.Name, task.Input, cancellationToken))
                {
                    _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.19"));
                }
                else
                {
                    _progress.Report(task.WorkflowRunId, "tool", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.7"));
                    await uatService.TryGenerateAsync(task.ProjectId, task.Input, task.WorkflowRunId, cancellationToken);
                }
            }

            uatScenarios = await uatService.LoadAsync(task.ProjectId, project.Name, cancellationToken);
            pocTools.SetPocUatScenarios(uatScenarios);
            if (uatScenarios.Scenarios.Count > 0)
                _progress.Report(task.WorkflowRunId, "setup",
                    Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.8", uatScenarios.Scenarios.Count));

            // Nạp cho CẢ vòng dựng mới lẫn vòng chỉnh sửa: vòng dựng mới cần để không đánh rơi các
            // góp ý cũ, vòng chỉnh sửa cần để không vô tình gỡ bỏ chính chúng khi sửa việc khác.
            uiConventions = await scope.ServiceProvider.GetRequiredService<PocUiConventionService>()
                .LoadAsync(task.ProjectId, project.Name, cancellationToken);
            if (uiConventions.Conventions.Count > 0)
                _progress.Report(task.WorkflowRunId, "setup",
                    Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.9", uiConventions.Conventions.Count));

            if (task.RevisionFeedback == null)
            {
                deferredPocComments = await scope.ServiceProvider.GetRequiredService<PocDeferredFeedbackService>()
                    .LoadAsync(task.ProjectId, cancellationToken);
                if (deferredPocComments.Count > 0)
                    _progress.Report(task.WorkflowRunId, "setup",
                        Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.10", deferredPocComments.Count));
            }
        }

        // Generation Mode do TeamDev chọn ở Agent Dashboard. Cổng Approve đã chặn pipeline đi quá POC
        // khi giá trị còn null, nên tới các bước Architecture/Implementation nó luôn đã được chốt;
        // null ở đây chỉ là phòng thủ và được coi như "không dùng Bosch" để cả seeding lẫn prompt nhất quán.
        var useBoschTemplate = project.IsUseBoschTemplate == true;

        // REPO ĐÍCH của dự án. Tra KHÔNG điều kiện vì Resolve là hàm thuần (không chạm đĩa) và cổng
        // biên dịch — chạy sau bước Implementation VÀ sau mỗi vòng BuildFix — cũng cần đúng danh
        // sách thư mục này để biết build cái gì.
        var repositories = ProjectRepositoryLayout.Resolve(useBoschTemplate, project.BackendGitUrl, project.FrontendGitUrl);
        // Nhánh đích + tài khoản Git của dự án (popup Config delivery) — dùng chung cho seeder và GitTools.
        var gitSettings = ProjectGitSettings.From(project);

        // Khung Bosch phải có trên đĩa TỪ bước Architecture: Tech Lead ánh xạ yêu cầu vào đúng khung đó nên
        // phải đọc được nó. Bước Implementation chạy lại y hệt (idempotent) cho run đã qua Architecture
        // trước khi có luật này.
        var seedBoschTemplate = NeedsBoschTemplate(task.Type, useBoschTemplate);

        // DỰNG repo (git init/clone + remote + danh tính commit) ở bước đầu tiên đụng tới thư mục code —
        // Architecture với khung Bosch (skeleton đổ VÀO repo đích nên repo phải có trước), Implementation với
        // dự án thường — và kiểm lại ở bước Pull Request. Hai lý do cho lần kiểm cuối:
        // workspace tạo trước khi có cơ chế này chưa có repo nào, và Git URL chỉ bị cổng duyệt đòi ở
        // ngay trước bước PR nên nó có thể vừa mới được điền sau khi code đã sinh xong. Seeder
        // idempotent nên lần hai gần như miễn phí.
        if (seedBoschTemplate || task.Type is AgentTaskType.Implementation or AgentTaskType.PullRequest)
        {
            var workspaceKey = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);

            // Khung Bosch chưa cấu hình ⇒ dừng TRƯỚC khi dựng repo: hỏng sau đó sẽ để lại hai repo rỗng.
            if (seedBoschTemplate)
                BoschTemplateSeeder.ThrowIfMissing(scope.ServiceProvider.GetRequiredService<BoschTemplateSeeder>()
                    .MissingTemplateKeys(workspaceKey, project.BackendGitUrl, project.FrontendGitUrl));

            _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.11"));
            var repoSummary = await scope.ServiceProvider.GetRequiredService<ProjectRepositorySeeder>()
                .SeedAsync(workspaceKey, repositories, gitSettings, cancellationToken);
            // GitTools là scoped: instance agent sắp dùng chính là instance này.
            scope.ServiceProvider.GetRequiredService<GitTools>().SetProjectGit(gitSettings);
            _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.12", repoSummary));

            // Bosch template: đổ bộ khung chuẩn (.NET + Angular) vào repo còn TRỐNG, để Tech Lead thiết kế
            // trên khung thật và bước Implementation code THÊM vào skeleton thay vì dựng khung từ đầu. Chạy SAU seeder repo:
            // skeleton là nội dung đổ vào repo của dự án, không phải repo thay thế nó.
            if (seedBoschTemplate)
            {
                _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.13"));
                var seedSummary = await scope.ServiceProvider.GetRequiredService<BoschTemplateSeeder>()
                    .SeedAsync(workspaceKey, cancellationToken);
                _progress.Report(task.WorkflowRunId, "setup", $"Bosch skeleton: {seedSummary}");
            }
        }

        // Khối liệt kê repo chỉ có nghĩa ở bước BÀN GIAO: nó bảo agent chạy CreateBranch/GitCommit/
        // OpenPullRequest cho từng repo. Bước Implementation đã biết thư mục code của mình từ chính
        // prompt của nó, và nhận thêm khối này chỉ mời nó tạo PR sớm một bước.
        var repositoriesBlock = task.Type == AgentTaskType.PullRequest
            ? ProjectRepositoryLayout.BuildPromptBlock(repositories, gitSettings.BaseBranch)
            : string.Empty;

        // Task chỉnh sửa: kèm bàn giao của lần gần nhất vào prompt để agent biết mình đã làm gì
        // (sản phẩm thật vẫn nằm trong workspace; đây chỉ là phần tóm tắt bàn giao).
        var previousOutput = task.RevisionFeedback == null
            ? null
            : await db.AgentTasks
                .Where(t => t.WorkflowRunId == task.WorkflowRunId
                            && t.Type == task.Type
                            && t.Status == AgentTaskStatus.Completed
                            && t.Id != task.Id)
                .OrderByDescending(t => t.FinishedAt ?? t.CreatedAt)
                .ThenByDescending(t => t.CreatedAt)
                .Select(t => t.Output)
                .FirstOrDefaultAsync(cancellationToken);

        // Gói bàn giao của bản demo đã duyệt (đặc tả UI, token, bản đồ component) — chỉ hai bước biến bản demo
        // thành code thật đọc nó. Dựng lại mỗi lượt để luôn khớp bản thiết kế UX hiện tại.
        var handoffBlock = task.Type is AgentTaskType.ArchitectureDesign or AgentTaskType.Implementation
            ? PocHandoffService.BuildPromptBlock(await BuildPocHandoffAsync(scope, project, cancellationToken), task.Type)
            : string.Empty;

        var promptBuilder = scope.ServiceProvider.GetRequiredService<WorkflowTaskPromptBuilder>();
        var prompt = promptBuilder.Build(task.Type, task.Input, useBoschTemplate, task.RevisionFeedback, previousOutput,
            UatScenarioService.BuildPromptBlock(uatScenarios),
            PocUiConventionService.BuildPromptBlock(uiConventions),
            repositoriesBlock,
            PocDeferredFeedbackService.BuildPromptBlock(deferredPocComments),
            pocScreenSpec,
            handoffBlock);
        var maxSteps = DeliveryPipeline.Find(task.WorkflowRun.CurrentStage)?.MaxSteps ?? 6;

        // Bước POC: ngân sách suy theo SỐ MÀN HÌNH của spec (task.Input) thay vì một con số cứng —
        // mỗi màn hình tốn ít nhất một call AppendPocContent, nên spec lớn cạn bước giữa chừng và audit
        // báo thiếu màn hình mà không còn lượt nào để sửa. Chỉ nới lên, không siết xuống.
        if (task.Type == AgentTaskType.PocPreview)
        {
            var screenCount = PocSpec.Parse(task.Input).Screens.Count;
            maxSteps = DeliveryPipeline.PocStepBudget(screenCount);
            if (screenCount > 0)
                _progress.Report(task.WorkflowRunId, "setup",
                    Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.14", screenCount, maxSteps));
        }

        // POC được dựng qua VÀI call (SetPocContent cho nhóm màn đầu, rồi các AppendPocContent mỗi call gom
        // vài màn) để không call nào phải chứa cả trang và bị cắt do giới hạn token/thời gian của một lời
        // gọi (gateway đứng trước endpoint có thể cắt ở vài phút). Agent tự nối hết các phần rồi kết thúc;
        // mỗi call ghi thẳng ra đĩa nên phần đã dựng vẫn được giữ kể cả khi chạm giới hạn bước.
        var output = await agentRunService.RunAsync(
            task.ProjectId,
            task.AgentId!.Value, // worker đã chặn task không có agent trước khi claim
            prompt,
            maxSteps,
            onProgress: (kind, message, detail) => _progress.Report(task.WorkflowRunId, kind, message, detail),
            onToken: token => _progress.ReportToken(task.WorkflowRunId, token),
            workflowRunId: task.WorkflowRunId,
            cancellationToken: cancellationToken,
            // Vòng DỰNG MỚI của POC: chỉ bộ tool POC (xem PocTools.PocBuildToolNames). Vòng chỉnh sửa
            // giữ đủ tool vì phải đọc được bản demo đang có.
            overrides: task.Type == AgentTaskType.PocPreview && task.RevisionFeedback == null
                ? new AgentRunOverrides(AllowedTools: pocScreenSpec ? PocTools.PocSpecBuildToolNames : PocTools.PocBuildToolNames)
                : null,
            // Checkpoint bền theo task: ghi quanh mỗi lời gọi model; có resumeFrom ⇒ chạy tiếp (prompt
            // ở trên bị bỏ qua — hội thoại đã khôi phục mang sẵn prompt gốc của lần chạy đầu).
            checkpoint: new AgentRunCheckpointScope(task.Id, resumeFrom));

        // Nếu agent đạt giới hạn số bước mà chưa hoàn tất (chưa gọi tool tạo deliverable),
        // coi là thất bại để báo lỗi rõ thay vì ghi nhận Completed sai lệch.
        if (string.Equals(output, AgentRunService.MaxStepsReachedResult, StringComparison.Ordinal))
        {
            // Cạn cả trần cứng mà không ra kết quả: chạy TIẾP hội thoại này chỉ lặp lại đúng ngõ cụt đó
            // (không còn bước nào để cấp). Bỏ checkpoint để "Thử lại" là một lượt mới với ngân sách mới.
            await DropCheckpointAsync(checkpoints, task.Id);
            throw new InvalidOperationException(
                task.Type == AgentTaskType.PocPreview
                    ? Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.15")
                    : Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.16", task.Title));
        }

        // CỔNG KỊCH BẢN NGHIỆM THU: bản demo chỉ tới cổng duyệt (tức tới tay người dùng) sau khi MÁY đã tự
        // chạy hết bộ UAT trên nó — còn kịch bản gãy thì giao lại Developer sửa ngay trong task này rồi kiểm
        // lại. Áp cho mọi lượt POC: dựng mới, chạy tiếp, và cả vòng "Yêu cầu chỉnh sửa" (một bản vá theo
        // ghi chú có thể làm gãy kịch bản đang đạt). Xem PocUatGate.
        if (task.Type == AgentTaskType.PocPreview)
            output = await EnforcePocUatGateAsync(scope, agentRunService, promptBuilder, task, output,
                UatScenarioService.BuildPromptBlock(uatScenarios),
                PocUiConventionService.BuildPromptBlock(uiConventions),
                pocScreenSpec,
                cancellationToken);

        task.Status = AgentTaskStatus.Completed;
        task.Output = output;
        task.FinishedAt = DateTime.UtcNow;

        // Chụp lại bản POC vừa dựng xong. Vòng "Yêu cầu chỉnh sửa" kế tiếp GHI ĐÈ thẳng lên
        // poc-demo.html, nên đây là lúc DUY NHẤT còn giữ được bản này — không có nó, người nghiệm thu
        // ở vòng sau không mở lại được bản họ vừa xem để đối chiếu. Fail-open bên trong PocSnapshots.
        if (task.Type == AgentTaskType.PocPreview)
        {
            var resolver = scope.ServiceProvider.GetRequiredService<WorkspacePathResolver>();
            var projectKey = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);
            PocSnapshots.TryCapture(resolver.GetProjectWorkspacePath(projectKey), resolver.GetMockupPath(projectKey), task.Id);
        }

        // Vòng dựng mới vừa mang các ghi chú hoãn: từ đây chúng đi ĐÚNG đường đóng vòng của một lần sửa
        // POC bên dưới (Sent → quy ước trình bày → Addressed), như thể đã được gửi cho Dev.
        var carriedDeferred = deferredPocComments.Count == 0
            ? 0
            : await scope.ServiceProvider.GetRequiredService<PocDeferredFeedbackService>()
                .MarkSentAsync(deferredPocComments.Select(c => c.Id).ToList(), task.Id, cancellationToken);

        // Vòng DỰNG MỚI (không phải vòng chỉnh sửa) xong ⇒ ghi chú đã gửi về Requirement trước đó đã đi
        // hết đường của nó: tài liệu đã sửa, bản demo đã dựng lại từ đó. Xem MarkRoutedAppliedAsync.
        if (task.Type == AgentTaskType.PocPreview && task.RevisionFeedback == null)
            await scope.ServiceProvider.GetRequiredService<PocDeferredFeedbackService>()
                .MarkRoutedAppliedAsync(task.ProjectId, task.Id, task.StartedAt ?? task.CreatedAt, cancellationToken);

        // Vòng CHỈNH SỬA POC (hoặc vòng dựng mới đã mang ghi chú hoãn) vừa xong: các ghi chú ghim đã
        // thật sự dẫn tới một lần sửa, nên chúng thành QUY ƯỚC TRÌNH BÀY của CHÍNH dự án này. (Bài học
        // cho bộ câu hỏi của BA thì KHÔNG rút ở đây nữa — nó đợi tới mốc người dùng DUYỆT bản demo, xem
        // RequirementMemoryHarvester.)
        if (task.Type == AgentTaskType.PocPreview && (task.RevisionFeedback != null || carriedDeferred > 0))
        {
            // Bản vá vừa rồi chỉ nằm trong poc-demo.html, mà vòng dựng POC kế tiếp ghi đè cả file đó
            // về template — không chắt lọc ở đây thì mọi góp ý giao diện người dùng đã chấp nhận mất
            // trắng. Phải chạy TRƯỚC MarkSentPocCommentsAddressedAsync: nó đọc đúng tập ghi chú còn ở
            // trạng thái Sent.
            await scope.ServiceProvider.GetRequiredService<PocUiConventionService>()
                .TryHarvestAsync(task.ProjectId, task.WorkflowRunId, cancellationToken);

            // Các ghi chú đã đi vào vòng sửa này chuyển sang "đã xử lý" kèm bàn giao của agent. Không
            // có bước này, người review vòng sau nhìn danh sách ghi chú y hệt vòng trước và không có
            // cách nào biết cái nào đã được đụng tới — họ phải rà lại cả bản demo từ đầu.
            await MarkSentPocCommentsAddressedAsync(db, task, cancellationToken);
        }

        // CỔNG BIÊN DỊCH: code vừa sinh phải build được thì mới đi tiếp. Chấm bằng MÁY (app tự chạy
        // dotnet build/npm run build), không phải bằng lời tự khai của agent — xem
        // ImplementationBuildVerifier. Đỏ thì đây là một CHU TRÌNH (Implementation ⇄ BuildFix) như
        // Testing↔BugFix, nên xử lý cùng chỗ và cùng kiểu với nó.
        //
        // Vòng tự sửa lỗi (Testing↔BugFix) là một CHU TRÌNH (không phải hand-off tuyến tính) nên
        // được xử lý riêng. Nếu task này không thuộc chu trình nào thì rơi về cổng duyệt tuyến tính.
        if (!await _pipeline.TryAdvanceBuildGateAsync(gateProgress, scope, db, task, project, repositories, cancellationToken))
            if (!await _pipeline.TryAdvanceTestFixCycleAsync(gateProgress, db, task, notifier, cancellationToken))
                await DeliveryPipelineAdvancer.AdvanceLinearPipelineAsync(gateProgress, notifier, task, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        // Task đã Completed và ĐÃ LƯU ⇒ checkpoint hết việc. Xoá SAU khi lưu: nếu lần lưu trên hỏng,
        // task rơi về Failed và checkpoint còn đó để "Thử lại" chỉ phải xin lại câu trả lời cuối.
        await DropCheckpointAsync(checkpoints, task.Id);
        gateProgress.Flush();
    }

    // Chạy cổng kịch bản nghiệm thu cho một lượt POC vừa xong và trả bàn giao đã nối mục kết quả của cổng.
    // Vòng tự sửa chạy NGAY TRONG task này (không enqueue task mới): nó không phải một bước người duyệt được
    // hỏi tới, không được tiêu lượt "Yêu cầu chỉnh sửa" của người dùng (trần đó đếm task có RevisionFeedback),
    // và bản chụp POC + đóng vòng ghi chú bên dưới phải chạy trên bản demo ĐÃ qua cổng. Vòng sửa giữ đủ tool
    // (như vòng chỉnh sửa): model của lượt mới không nhớ bản demo nên phải đọc được nó. Không checkpoint: sản
    // phẩm nằm trên đĩa, lượt chạy tiếp sau một lần hỏng giữa chừng sẽ chấm lại đúng bản demo đó.
    private async Task<string> EnforcePocUatGateAsync(IServiceScope scope, AgentRunService agentRunService,
        WorkflowTaskPromptBuilder promptBuilder, AgentTask task, string output, string acceptanceBlock,
        string conventionsBlock, bool pocScreenSpec, CancellationToken cancellationToken)
    {
        var pocTools = scope.ServiceProvider.GetRequiredService<PocTools>();
        var fixHandoffs = new List<string>();
        void Report(string kind, string message, string? detail) =>
            _progress.Report(task.WorkflowRunId, kind, message, detail);

        var outcome = await PocUatGate.EnforceAsync(
            _ => pocTools.AuditPocForGateAsync(),
            async (_, failures, token) =>
            {
                // Bàn giao lượt trước = bàn giao gốc + các vòng tự sửa đã chạy: vòng 2 phải biết vòng 1 đã thử gì.
                var previous = string.Join(Environment.NewLine + Environment.NewLine,
                    new[] { output }.Concat(fixHandoffs).Where(x => !string.IsNullOrWhiteSpace(x)));
                var prompt = promptBuilder.BuildPocUatFix(task.Input, acceptanceBlock, conventionsBlock, previous,
                    PocUatGate.FormatFailures(failures), pocScreenSpec);
                var fixOutput = await agentRunService.RunAsync(
                    task.ProjectId,
                    task.AgentId!.Value,
                    prompt,
                    DeliveryPipeline.PocUatFixMaxSteps,
                    onProgress: Report,
                    onToken: t => _progress.ReportToken(task.WorkflowRunId, t),
                    workflowRunId: task.WorkflowRunId,
                    cancellationToken: token,
                    // Trần cứng: vòng kế (nếu còn ngạch) được mở với báo cáo audit MỚI — đó mới là "làm tiếp"
                    // đúng nghĩa; kéo dài vòng này tới gấp ba số bước chỉ đốt token trên hướng sửa cũ.
                    overrides: new AgentRunOverrides(AutoContinue: false));
                // Cạn bước giữa vòng sửa không phải lỗi của cả task: bản vá đã ghi xuống đĩa vẫn được chấm lại.
                fixHandoffs.Add(string.Equals(fixOutput, AgentRunService.MaxStepsReachedResult, StringComparison.Ordinal)
                    ? string.Empty
                    : fixOutput);
            },
            DeliveryPipeline.MaxPocUatFixRounds,
            Report,
            cancellationToken);

        var section = PocUatGate.BuildHandoffSection(outcome, fixHandoffs);
        return section == null ? output : output.TrimEnd() + Environment.NewLine + Environment.NewLine + section;
    }

    // Chọn định dạng bản demo cho lượt POC này và chuẩn bị PocTools theo nó (xem PocSettings):
    // - Dựng MỚI + Poc:Format=spec + có bản thiết kế UX dựng được ⇒ gieo đặc tả mặc định và dựng khung TRƯỚC khi
    //   model chạy (model mở đầu từ bản demo đã đủ menu/màn/nút). Không có bản thiết kế ⇒ lùi về html, có báo.
    // - Dựng MỚI ở html ⇒ xoá đặc tả cũ, kẻo vòng sửa sau nhận nhầm bản demo là định dạng spec.
    // - Sửa / chạy tiếp ⇒ đúng định dạng của bản demo đang có (có poc-screens.json ⇔ spec).
    // PocTools chưa gắn workspace trước RunAsync nên đặt ở đây — RunAsync đặt lại đúng giá trị đó.
    private async Task<bool> PreparePocFormatAsync(IServiceScope scope, Project project, AgentTask task, PocTools pocTools,
        bool freshPocBuild, CancellationToken cancellationToken)
    {
        var workspace = scope.ServiceProvider.GetRequiredService<WorkspaceTools>();
        workspace.SetWorkspace(WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name));
        workspace.SetRunCancellation(cancellationToken);

        var wantsSpec = freshPocBuild
            ? scope.ServiceProvider.GetRequiredService<IOptions<PocSettings>>().Value.UsesScreenSpec
            : pocTools.IsScreenSpecMode;
        if (!wantsSpec)
        {
            if (freshPocBuild)
                pocTools.DropPocScreens();
            return false;
        }

        var blueprint = await scope.ServiceProvider.GetRequiredService<PocBlueprintSource>()
            .LoadAsync(task.ProjectId, task.Input, cancellationToken);
        pocTools.SetPocBlueprint(blueprint);
        if (!freshPocBuild)
        {
            if (pocTools.CanRenderScreenSpec)
                return true;
            // Bản thiết kế không còn dựng được (bị xoá/đổi rỗng): bản demo đang có vẫn sửa được dưới dạng HTML —
            // giữ poc-screens.json thì mọi tool HTML từ chối còn tool spec không dựng được, agent kẹt cả hai đường.
            pocTools.DropPocScreens();
            return false;
        }

        // Dựng lại (spec đổi sau khi đã có bản demo) GIỮ phần đặc tả cũ còn hợp lệ: dữ liệu mẫu, khối đã chọn và id
        // khối mà ghi chú review neo vào — model chỉ vá phần thiết kế đã đổi thay vì viết lại từ đầu.
        if (await pocTools.SeedPocScreensAsync(project.Name, carryOver: true))
        {
            _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.20", blueprint.Screens.Count));
            if (pocTools.CarriedPocScreens + pocTools.CarriedPocObjects > 0)
                _progress.Report(task.WorkflowRunId, "setup",
                    Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.22", pocTools.CarriedPocScreens, pocTools.CarriedPocObjects));
            return true;
        }

        pocTools.DropPocScreens();
        _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.21"));
        return false;
    }

    // Lượt dựng MỚI bản demo làm bản đã duyệt hết hiệu lực: gói bàn giao cũ mô tả một bản demo không còn nữa.
    // Fail-open — gói cũ sót lại chỉ bị dựng đè ở lần duyệt kế.
    private void ClearPocApproval(IServiceScope scope, Project project)
    {
        try
        {
            scope.ServiceProvider.GetRequiredService<PocHandoffService>().ClearApproval(project.Id, project.Name);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear the approved POC hand-off for project {ProjectId}.", project.Id);
        }
    }

    // Fail-open: không dựng được gói thì bước kế vẫn chạy như trước (đọc bản demo trực tiếp).
    private async Task<PocHandoffPackage?> BuildPocHandoffAsync(IServiceScope scope, Project project, CancellationToken cancellationToken)
    {
        try
        {
            return await scope.ServiceProvider.GetRequiredService<PocHandoffService>()
                .BuildAsync(project.Id, project.Name, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not build the POC hand-off package for project {ProjectId}.", project.Id);
            return null;
        }
    }

    // Dọn checkpoint là việc phụ trợ: lỗi ở đây không được biến một task đã xong thành Failed. Dòng mồ côi
    // (nếu có) vô hại — task Completed không bao giờ chạy lại, và nó bị xoá theo task.
    private async Task DropCheckpointAsync(AgentRunCheckpointStore checkpoints, Guid taskId)
    {
        try
        {
            await checkpoints.DeleteAsync(taskId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete the checkpoint of agent task {TaskId}.", taskId);
        }
    }

    /// <summary>
    /// Đóng vòng phản hồi cho các ghi chú ghim đã được gửi vào vòng chỉnh sửa POC vừa chạy xong: chuyển
    /// <see cref="PocCommentStatus.Sent"/> → <see cref="PocCommentStatus.Addressed"/> kèm thời điểm và
    /// bàn giao (cắt ngắn) của agent. Người review nhìn là biết cái nào đã được đụng tới, và mở lại đúng
    /// những cái CHƯA đạt cho vòng sau. Best-effort: lỗi ở đây không được làm hỏng task đã hoàn tất.
    /// </summary>
    private static async Task MarkSentPocCommentsAddressedAsync(AppDbContext db, AgentTask task, CancellationToken cancellationToken)
    {
        const int maxNoteChars = 1500;
        try
        {
            var comments = await db.PocComments
                .Where(c => c.ProjectId == task.ProjectId && c.Status == PocCommentStatus.Sent)
                .ToListAsync(cancellationToken);
            if (comments.Count == 0)
                return;

            var note = (task.Output ?? string.Empty).Trim();
            note = TextClip.Ellipsize(note, maxNoteChars);

            foreach (var comment in comments)
            {
                comment.Status = PocCommentStatus.Addressed;
                comment.AddressedAtUtc = DateTime.UtcNow;
                comment.AddressedNote = note.Length == 0 ? null : note;
                // Vòng nào đã xử lý ghi chú này — bằng chứng còn lại khi ghi chú được mở lại ("vẫn chưa đạt")
                // và là ranh giới xoá thật / thu hồi mềm (WasDispatched). RequestStageRevisionUseCase đã nối sẵn cho đường Dispatch; dòng này
                // phủ nốt các ghi chú đi qua nút "Yêu cầu chỉnh sửa" thường ở Agent Dashboard.
                comment.RevisionTaskId ??= task.Id;
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Bước phụ trợ cho trang review — không được làm fail một vòng sửa đã chạy xong.
        }
    }

    private async Task EnsureDesignAssetsAsync(IServiceScope scope, AppDbContext db, Guid projectId)
    {
        try
        {
            var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId);
            if (project == null)
                return;

            var resolver = scope.ServiceProvider.GetRequiredService<WorkspacePathResolver>();
            var projectKey = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);
            var implDir = Path.GetDirectoryName(resolver.GetMockupPath(projectKey));
            if (string.IsNullOrWhiteSpace(implDir))
                return;

            // Template + bản demo seed sẵn (xem PocDemoSeeder) — cùng một đường với biến thể thử model.
            if (!await PocDemoSeeder.SeedAsync(PocDemoSeeder.ShellDirectory(_environment.ContentRootPath), implDir))
                return;

            // POC được dựng LẠI TỪ ĐẦU ⇒ kết quả tự kiểm và các bản chụp của bản cũ không còn để so: giữ
            // lại chỉ khiến vòng audit đầu tiên báo "hồi quy", và trang review liệt kê các vòng thuộc một
            // bản POC không còn tồn tại.
            var workspacePath = resolver.GetProjectWorkspacePath(projectKey);
            PocVerification.Reset(workspacePath);
            PocSnapshots.Reset(workspacePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not copy POC design assets into the workspace.");
        }
    }
}
