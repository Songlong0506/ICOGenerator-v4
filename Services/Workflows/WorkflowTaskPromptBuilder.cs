using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Poc.Spec.Blocks;
using ICOGenerator.Services.Prompts;

namespace ICOGenerator.Services.Workflows;

/// <summary>
/// Dựng user-prompt cho một bước pipeline theo <see cref="AgentTaskType"/>.
/// Prompt nằm ở file template trong thư mục theo vai <c>Prompts/{TechLead,Developer,Tester}/</c> (nạp qua
/// <see cref="PromptTemplateService"/>); chỗ <c>{{input}}</c> được thay bằng nội
/// dung hand-off (output của bước trước, hoặc AI Design Spec cho bước đầu tiên).
///
/// Hành vi sâu theo vai (Tech Lead/Dev/Tester) đến từ system-prompt của agent
/// (instruction theo RoleKey); template ở đây chỉ mô tả *việc cần làm* cho bước.
///
/// Khi project bật "Bosch template" (<c>useBoschTemplate</c>), hai bước
/// thiết kế và hiện thực dùng biến thể "-bosch" để ép code theo khung chuẩn Bosch
/// (.NET + Angular) đã được đổ vào repo của dự án; các bước còn lại dùng chung template.
///
/// Bước Pull Request nhận thêm khối liệt kê REPO PHẢI BÀN GIAO (đường dẫn tương đối + remote của dự
/// án) — nguồn duy nhất để agent biết truyền <c>repoPath</c> nào cho các tool git, và biết dự án này có
/// một hay hai repo (khung Bosch tách backend/frontend). Xem
/// <see cref="Repositories.ProjectRepositoryLayout"/>.
///
/// Bước POC còn nhận thêm hai khối nối SAU phần input: bộ kịch bản nghiệm thu (UAT) và bộ quy ước trình
/// bày đã chốt của dự án. Khối quy ước là thứ DUY NHẤT chở các góp ý giao diện đã được chấp nhận qua một
/// vòng dựng lại POC — bản demo mang chúng bị ghi đè về template, xem
/// <see cref="Poc.PocUiConventionService"/>. Vòng DỰNG MỚI còn có thể nhận khối thứ ba: các ghi
/// chú chỉnh trình bày bị hoãn ở lượt gửi trước vì bản demo cũ sắp bị thay — xem
/// <see cref="Poc.PocDeferredFeedbackService"/>.
///
/// Với task CHỈNH SỬA (có <c>revisionFeedback</c> — người duyệt yêu cầu sửa lại bước tại cổng
/// duyệt), prompt gốc được nối thêm khối <c>Shared/revision.v1.md</c>: nhắc agent rằng sản
/// phẩm lần trước còn nguyên trong workspace, kèm bàn giao cũ + nhận xét, và yêu cầu SỬA trên
/// cái đã có thay vì làm lại từ đầu.
/// </summary>
public class WorkflowTaskPromptBuilder
{
    private readonly PromptTemplateService _promptTemplateService;

    public WorkflowTaskPromptBuilder(PromptTemplateService promptTemplateService)
    {
        _promptTemplateService = promptTemplateService;
    }

    /// <param name="acceptanceBlock">
    /// Khối kịch bản nghiệm thu (UAT) nối sau phần input — chỉ bước POC dùng, xem
    /// <see cref="Requirements.UatScenarioService.BuildPromptBlock"/>. Rỗng ⇒ prompt y như trước.
    /// </param>
    /// <param name="conventionsBlock">
    /// Khối quy ước trình bày đã chốt của dự án — chỉ bước POC dùng, xem
    /// <see cref="Poc.PocUiConventionService.BuildPromptBlock"/>. Rỗng ⇒ prompt y như trước.
    /// </param>
    /// <param name="repositoriesBlock">
    /// Khối liệt kê các repo phải bàn giao (đường dẫn + remote) — chỉ bước Pull Request dùng, xem
    /// <see cref="Repositories.ProjectRepositoryLayout.BuildPromptBlock"/>. Đây là chỗ agent lấy giá trị
    /// <c>repoPath</c> để truyền cho các tool git; rỗng ⇒ prompt y như trước.
    /// </param>
    /// <param name="deferredFeedbackBlock">
    /// Khối ghi chú chỉnh trình bày đã hoãn — chỉ vòng dựng MỚI bản demo dùng, xem
    /// <see cref="Poc.PocDeferredFeedbackService.BuildPromptBlock"/>. Rỗng ⇒ prompt y như trước.
    /// </param>
    /// <param name="pocScreenSpec">
    /// Bước POC dựng theo ĐẶC TẢ MÀN HÌNH (định dạng <c>spec</c>, xem <see cref="Configuration.PocSettings"/>):
    /// dùng <c>Developer/poc-preview-spec.v1.md</c> thay cho prompt viết HTML. Các bước khác bỏ qua cờ này.
    /// </param>
    /// <param name="handoffBlock">
    /// Khối gói bàn giao của bản demo đã duyệt — chỉ bước Architecture/Implementation dùng, xem
    /// <see cref="Poc.Handoff.PocHandoffService.BuildPromptBlock"/>. Rỗng ⇒ prompt y như trước.
    /// </param>
    public string Build(AgentTaskType taskType, string input, bool useBoschTemplate,
        string? revisionFeedback = null, string? previousOutput = null, string? acceptanceBlock = null,
        string? conventionsBlock = null, string? repositoriesBlock = null, string? deferredFeedbackBlock = null,
        bool pocScreenSpec = false, string? handoffBlock = null)
    {
        var prompt = _promptTemplateService.Get(TemplatePath(taskType, useBoschTemplate, pocScreenSpec))
            .Replace("{{input}}", input ?? string.Empty)
            // Danh mục khối của bản demo sinh từ chính các module khối — prompt không bao giờ lệch khỏi code.
            .Replace("{{block_catalog}}", PocBlockCatalog.PromptReference());

        if (!string.IsNullOrWhiteSpace(acceptanceBlock))
            prompt += Environment.NewLine + acceptanceBlock;

        if (!string.IsNullOrWhiteSpace(conventionsBlock))
            prompt += Environment.NewLine + conventionsBlock;

        if (!string.IsNullOrWhiteSpace(deferredFeedbackBlock))
            prompt += Environment.NewLine + deferredFeedbackBlock;

        if (!string.IsNullOrWhiteSpace(repositoriesBlock))
            prompt += Environment.NewLine + repositoriesBlock;

        if (!string.IsNullOrWhiteSpace(handoffBlock))
            prompt += Environment.NewLine + handoffBlock;

        if (string.IsNullOrWhiteSpace(revisionFeedback))
            return prompt;

        return prompt + _promptTemplateService.Get("Shared/revision.v1.md")
            .Replace("{{previous_output}}", string.IsNullOrWhiteSpace(previousOutput) ? "(không có bàn giao lần trước — đọc trực tiếp sản phẩm trong workspace)" : previousOutput)
            .Replace("{{feedback}}", revisionFeedback);
    }

    /// <summary>
    /// Prompt cho MỘT vòng tự sửa của cổng kịch bản nghiệm thu (<see cref="PocUatGate"/>): prompt POC gốc
    /// (spec + bộ UAT + quy ước trình bày — agent cần lại đúng các luật dựng bản demo để sửa không lệch) nối
    /// khối <c>Developer/poc-uat-fix.v1.md</c>. KHÔNG đi qua khối revision: đó là lời của người duyệt, còn
    /// đây là máy báo — gọi nó là "nhận xét của người duyệt" làm agent viết bàn giao trả lời một người không
    /// tồn tại.
    /// </summary>
    public string BuildPocUatFix(string input, string? acceptanceBlock, string? conventionsBlock,
        string? previousOutput, string failures, bool pocScreenSpec = false)
    {
        return Build(AgentTaskType.PocPreview, input, useBoschTemplate: false,
                   acceptanceBlock: acceptanceBlock, conventionsBlock: conventionsBlock, pocScreenSpec: pocScreenSpec)
               + _promptTemplateService.Get("Developer/poc-uat-fix.v1.md")
                   .Replace("{{previous_output}}", string.IsNullOrWhiteSpace(previousOutput) ? "(không có bàn giao lần trước — đọc trực tiếp sản phẩm trong workspace)" : previousOutput)
                   .Replace("{{failures}}", failures);
    }

    private static string TemplatePath(AgentTaskType taskType, bool useBoschTemplate, bool pocScreenSpec) => taskType switch
    {
        AgentTaskType.PocPreview         => pocScreenSpec ? "Developer/poc-preview-spec.v1.md" : "Developer/poc-preview.v1.md",
        AgentTaskType.ArchitectureDesign => useBoschTemplate ? "TechLead/architecture-design-bosch.v1.md" : "TechLead/architecture-design.v1.md",
        AgentTaskType.Implementation     => useBoschTemplate ? "Developer/implementation-bosch.v1.md" : "Developer/implementation.v1.md",
        AgentTaskType.CodeReview         => "TechLead/code-review.v1.md",
        AgentTaskType.Testing            => "Tester/testing.v1.md",
        AgentTaskType.BugFix             => "Developer/bugfix.v1.md",
        AgentTaskType.BuildFix           => "Developer/build-fix.v1.md",
        AgentTaskType.PullRequest        => "Developer/pull-request.v1.md",
        _ => throw new InvalidOperationException($"Không có prompt template cho task type '{taskType}'.")
    };
}
