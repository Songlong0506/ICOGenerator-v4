using ICOGenerator.Localization;
using ICOGenerator.Domain.Enums;

namespace ICOGenerator.Services.Workflows;

/// <summary>
/// Nguồn dữ liệu đầu vào cho một bước pipeline.
/// </summary>
public enum PipelineInputSource
{
    /// <summary>Dùng nội dung AI Design Spec đã duyệt của project.</summary>
    DesignSpec,

    /// <summary>Dùng output của bước ngay trước (hand-off).</summary>
    PreviousOutput
}

/// <summary>
/// Một bước trong quy trình giao hàng: gắn một <see cref="WorkflowStageKey"/> với
/// vai trò agent, loại việc, nguồn input và số vòng tool tối đa cho phép.
/// </summary>
public record PipelineStep(
    WorkflowStageKey Stage,
    AgentRoleKey Role,
    AgentTaskType TaskType,
    PipelineInputSource InputSource,
    int MaxSteps)
{
    /// <summary>
    /// Tiêu đề bước như người dùng đọc trên Agent Dashboard — resource <c>PipelineStep.Title.&lt;TaskType&gt;</c>,
    /// theo ngôn ngữ đang dùng lúc task được tạo (tiêu đề được chép vào <c>AgentTask.Title</c>).
    /// </summary>
    public string Title => Loc.T("PipelineStep.Title." + TaskType);
}

/// <summary>
/// Định nghĩa khai báo của pipeline giao hàng. Thứ tự phần tử = thứ tự bước.
///
/// Quy trình có CỔNG DUYỆT giữa mọi bước: mỗi bước chạy xong thì workflow dừng ở
/// <see cref="Domain.Enums.WorkflowRunStatus.WaitingForHuman"/>; người dùng bấm duyệt
/// (ApproveStageUseCase) mới enqueue bước kế. Mục tiêu: xem trước rẻ (POC) và chốt
/// từng cổng trước khi đầu tư bước đắt (full code) — tránh build cả team rồi mới biết sai.
///
/// Đây là điểm mở rộng duy nhất: thêm/đổi/chèn vai chỉ là thêm một dòng vào <see cref="Steps"/>.
/// </summary>
public static class DeliveryPipeline
{
    public static readonly IReadOnlyList<PipelineStep> Steps = new[]
    {
        // Đường agent của POC (vòng chỉnh sửa, hoặc khi dựng một lượt không được): SetPocContent (nhóm màn
        // đầu) + AppendPocContent (mỗi call GOM 2–3 màn/modal, dưới ~12k token để không chạm ngưỡng ~5 phút
        // của gateway) + SetPocScript(audit: true) + FixPocAndAudit cho mỗi vòng sửa — prompt nhắm ~8–10 bước. 18 là TRẦN, giữ rộng làm
        // dư địa cho model vẫn chia nhỏ hơn hướng dẫn, chứ không phải mức tiêu.
        new PipelineStep(WorkflowStageKey.PocPreview,         AgentRoleKey.Developer,       AgentTaskType.PocPreview,        PipelineInputSource.DesignSpec,     18),
        // TẠM TẮT bước tài liệu kỹ thuật (BRD/SRS/FSD/UserStories) để đi thẳng từ POC sang kiến trúc và sinh code:
        // không bước nào phía sau đọc bộ tài liệu này (Architecture nhận AI Design Spec, Implementation nhận
        // output của Architecture). Handler, prompt và giá trị enum vẫn giữ — bật lại = bỏ comment dòng dưới.
        // BA chạy qua RequirementDocsService (đọc context project), không qua agent+prompt chung — vì vậy
        // MaxSteps ở đây không được tiêu thụ (worker xử lý nhánh riêng); InputSource giữ DesignSpec cho nhất quán.
        // new PipelineStep(WorkflowStageKey.TechnicalDocs,      AgentRoleKey.BusinessAnalyst, AgentTaskType.TechnicalDocs, PipelineInputSource.DesignSpec, 8),
        // 12 bước: với khung Bosch, Tech Lead phải đọc skeleton thật trước khi viết bản thiết kế.
        new PipelineStep(WorkflowStageKey.ArchitectureDesign, AgentRoleKey.TechLead,        AgentTaskType.ArchitectureDesign, PipelineInputSource.DesignSpec, 12),
        // Implementation sinh dự án thật nhiều file. Mỗi bước = 1 lần gọi LLM = 1 action, nên budget phải đủ rộng;
        // agent nên dùng WriteFiles (ghi nhiều file/lần) để khỏi tiêu hết bước cho từng file lẻ. Nếu vẫn cạn,
        // AgentRunService còn một lượt "chốt kết quả" cuối để giữ phần đã làm thay vì fail trắng.
        new PipelineStep(WorkflowStageKey.Implementation,     AgentRoleKey.Developer, AgentTaskType.Implementation,    PipelineInputSource.PreviousOutput, 40),
        // Tech Lead soát code Developer vừa hiện thực TRƯỚC khi giao Tester — bắt sớm lệch kiến trúc/thiếu
        // tính năng/lỗi rõ ở cổng rẻ này, thay vì để Tester tốn lượt phát hiện. Review chỉ đọc file + ghi 1
        // báo cáo nên budget vừa phải; output (tóm tắt + phát hiện) thành input cho bước Testing.
        new PipelineStep(WorkflowStageKey.CodeReview,         AgentRoleKey.TechLead,  AgentTaskType.CodeReview,         PipelineInputSource.PreviousOutput, 12),
        new PipelineStep(WorkflowStageKey.Testing,            AgentRoleKey.Tester,    AgentTaskType.Testing,        PipelineInputSource.PreviousOutput, 8),
        // Bước cuối — "đóng vòng" giao hàng: sau khi test PASS và người dùng duyệt, Developer đẩy code
        // lên một nhánh feature và trả link tạo Pull Request (push + suy ra URL theo nhà cung cấp Git).
        // Budget nhỏ: chỉ vài lệnh git (tạo nhánh, commit, push) + link.
        new PipelineStep(WorkflowStageKey.PullRequest,        AgentRoleKey.Developer, AgentTaskType.PullRequest,       PipelineInputSource.PreviousOutput, 6),
    };

    /// <summary>
    /// Trần trên cho ngân sách bước của POC khi suy theo số màn hình (xem <see cref="PocStepBudget"/>) —
    /// spec khổng lồ cũng không được đốt token vô hạn ở một bước.
    /// </summary>
    public const int PocMaxStepsCeiling = 30;

    /// <summary>
    /// Ngân sách bước THỰC TẾ cho bước dựng POC, suy từ số màn hình mà AI Design Spec yêu cầu.
    ///
    /// Vì sao không để một con số cứng: số call nối nội dung vẫn tăng theo số màn hình (prompt gom vài màn
    /// mỗi AppendPocContent, nhưng model không phải lúc nào cũng gom), cộng script + các vòng audit-sửa. Con số 18 khai báo ở
    /// <see cref="Steps"/> vừa đủ cho spec ~10 màn hình; spec 15 màn thì agent cạn bước GIỮA CHỪNG và
    /// audit báo thiếu màn hình mà không còn lượt nào để sửa — hỏng đúng ở những dự án lớn nhất.
    ///
    /// Chỉ NỚI, không bao giờ siết xuống dưới con số khai báo: MaxSteps là trần chứ không phải mức tiêu,
    /// nên spec nhỏ giữ nguyên hành vi cũ (agent xong sớm thì dừng sớm, không tốn gì).
    /// </summary>
    public static int PocStepBudget(int specScreenCount)
    {
        var declared = Find(WorkflowStageKey.PocPreview)?.MaxSteps ?? 18;
        if (specScreenCount <= 0)
            return declared; // spec không parse được ⇒ giữ nguyên trần khai báo.

        // 10 bước nền (shell + script + 2 vòng audit/sửa) + ~1.5 bước mỗi màn hình (section + modal/sửa vặt).
        var needed = 10 + (int)Math.Ceiling(specScreenCount * 1.5);
        return Math.Clamp(Math.Max(declared, needed), declared, PocMaxStepsCeiling);
    }

    /// <summary>
    /// Số lần tự sửa lỗi tối đa cho một workflow run. Khi Tester báo FAIL, worker tự giao
    /// Developer sửa rồi chạy lại Testing — lặp tới khi PASS hoặc chạm trần này (tránh đốt
    /// token vô hạn nếu lỗi không hội tụ; hết trần thì dừng và để người xem lại báo cáo test).
    /// </summary>
    public const int MaxBugFixAttempts = 3;

    /// <summary>
    /// Số vòng "Yêu cầu chỉnh sửa" tối đa cho MỖI bước tại cổng duyệt (RequestStageRevisionUseCase).
    /// Người duyệt gửi nhận xét → agent sửa lại đúng bước đó → quay về chờ duyệt; trần này chặn
    /// đốt token vô hạn khi kết quả không hội tụ — chạm trần thì chỉ còn Duyệt hoặc Từ chối
    /// (quay về sửa requirement), cùng tinh thần với <see cref="MaxBugFixAttempts"/>.
    /// </summary>
    public const int MaxRevisionRounds = 3;

    /// <summary>
    /// Bước sửa lỗi — KHÔNG nằm trong <see cref="Steps"/> vì nó là một CHU TRÌNH quanh Testing
    /// (Testing↔BugFix), không phải hand-off tuyến tính. Worker dùng định nghĩa này khi Tester
    /// báo FAIL; <see cref="Next"/> cố tình không trả về nó để pipeline tuyến tính vẫn đọc thẳng.
    /// </summary>
    public static readonly PipelineStep BugFixStep = new(
        WorkflowStageKey.BugFix, AgentRoleKey.Developer, AgentTaskType.BugFix, PipelineInputSource.PreviousOutput, 30);

    /// <summary>
    /// Số vòng tự sửa lỗi BIÊN DỊCH tối đa cho một run. Cổng build chấm code ngay sau bước
    /// Implementation; đỏ thì worker giao Developer sửa rồi chấm lại, lặp tới khi xanh hoặc chạm trần
    /// này. Trần RIÊNG chứ không dùng chung <see cref="MaxBugFixAttempts"/>: gộp chung thì một dự án
    /// tốn hai vòng sửa build sẽ chỉ còn một vòng tự sửa cho cả chặng kiểm thử phía sau.
    /// </summary>
    public const int MaxBuildFixAttempts = 3;

    /// <summary>
    /// Bước sửa lỗi biên dịch — KHÔNG nằm trong <see cref="Steps"/> vì nó là CHU TRÌNH quanh
    /// Implementation (Implementation ⇄ cổng build), giống <see cref="BugFixStep"/> quanh Testing.
    /// Ngân sách bước rộng hơn BugFix một chút: lỗi biên dịch thường rải khắp nhiều file cùng lúc
    /// (thiếu using, sai chữ ký, lệch tên DTO) nên một vòng phải đọc và sửa nhiều chỗ.
    /// </summary>
    public static readonly PipelineStep BuildFixStep = new(
        WorkflowStageKey.BuildFix, AgentRoleKey.Developer, AgentTaskType.BuildFix, PipelineInputSource.PreviousOutput, 30);

    /// <summary>
    /// Số vòng tự sửa tối đa của cổng kịch bản nghiệm thu (<see cref="PocUatGate"/>) cho MỖI lượt dựng/sửa
    /// POC: còn kịch bản UAT gãy thì worker tự giao Developer sửa rồi kiểm lại, lặp tới khi sạch hoặc chạm trần
    /// này. Trần riêng, KHÔNG đếm vào <see cref="MaxRevisionRounds"/>: đó là số lượt người duyệt được yêu cầu
    /// chỉnh, máy tự sửa lỗi của chính nó mà tiêu mất lượt của người là phạt người vì lỗi của máy. Thấp hơn
    /// trần sửa build vì mỗi vòng phải đọc lại cả bản demo (vài chục nghìn token) và agent dựng POC đã tự
    /// audit-sửa tới 3 vòng trước khi tới cổng.
    /// </summary>
    public const int MaxPocUatFixRounds = 2;

    /// <summary>
    /// Ngân sách bước của MỘT vòng tự sửa ở cổng kịch bản nghiệm thu: đọc đúng chỗ (SearchInFiles/ReadFile)
    /// + một hai lượt FixPocAndAudit + trả lời cuối. Không dùng ngân sách dựng POC (suy theo số màn hình):
    /// vòng này chỉ vá kịch bản gãy, không dựng màn hình mới.
    /// </summary>
    public const int PocUatFixMaxSteps = 12;

    /// <summary>Bước Implementation (tra từ <see cref="Steps"/>) — chu trình sửa lỗi biên dịch quay về đây.</summary>
    public static readonly PipelineStep ImplementationStep =
        Steps.First(s => s.Stage == WorkflowStageKey.Implementation);

    /// <summary>Bước Testing (tra từ <see cref="Steps"/>) — dùng để enqueue lại sau khi sửa lỗi.</summary>
    public static readonly PipelineStep TestingStep =
        Steps.First(s => s.Stage == WorkflowStageKey.Testing);

    /// <summary>Bước đầu tiên của pipeline (POC preview).</summary>
    public static PipelineStep First => Steps[0];

    /// <summary>
    /// Trả về bước kế tiếp sau <paramref name="current"/>, hoặc <c>null</c> nếu
    /// <paramref name="current"/> là bước cuối (đã hoàn tất pipeline).
    /// </summary>
    public static PipelineStep? Next(WorkflowStageKey current)
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            if (Steps[i].Stage == current)
                return i + 1 < Steps.Count ? Steps[i + 1] : null;
        }

        return null;
    }

    /// <summary>
    /// Tra cứu bước theo stage (gồm cả hai bước sửa lỗi ngoài chuỗi tuyến tính); <c>null</c> nếu
    /// stage không thuộc pipeline. Dùng cho việc tra MaxSteps theo stage hiện tại của run.
    /// </summary>
    public static PipelineStep? Find(WorkflowStageKey stage)
    {
        if (stage == WorkflowStageKey.BugFix)
            return BugFixStep;

        if (stage == WorkflowStageKey.BuildFix)
            return BuildFixStep;

        foreach (var step in Steps)
            if (step.Stage == stage)
                return step;

        return null;
    }
}
