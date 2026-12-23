using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Gates;

namespace ICOGenerator.Application.Requirements;

/// <summary>
/// Model của màn Requirements (Views/Requirements/Index.cshtml). Mọi thứ view cần mà phải gọi tới luật ở
/// Services (cổng tạo tài liệu, lời mời cần giấu, tiến độ bản đồ bao phủ, câu hỏi gộp, bảng cột) đều tính sẵn
/// ở <see cref="GetRequirementWorkspaceQuery"/> — view chỉ còn vẽ, không gọi thẳng Services và không đọc ViewBag.
/// </summary>
public sealed record RequirementWorkspaceVm
{
    public required Project Project { get; init; }

    public required string SelectedVersion { get; init; }

    /// <summary>Model BA đang cấu hình đọc được ảnh — để cảnh báo trên UI khi KHÔNG đọc được.</summary>
    public required bool BaModelSupportsVision { get; init; }

    /// <summary>
    /// Người đang xem là chủ project (chỉ chủ được chat với BA). Query không biết người dùng nên để false;
    /// controller gán bằng <c>with</c> — xem RequirementsController.IsChatOwnerAsync.
    /// </summary>
    public bool CanChat { get; init; }

    // ĐỪNG TÌM "Điều đã chốt": nhật ký quyết định (Project.DecisionLog) và cổng soát mâu thuẫn dựng trên
    // nó đã gỡ hẳn.
    // Không có danh sách chắt lọc nào ở đây: OpenQuestions ra đời cùng bản đồ bao phủ ở mỗi lượt chat
    // nhưng không có panel nào trên trang render nó — nó làm ngữ cảnh chat của BA (BAChatService). Phạm
    // vi màn hình là bản thiết kế UX (Project.UxBlueprint), xem ở tab «Thiết kế màn hình» của hộp thoại "Chi tiết kỹ thuật" trang POC Review (GetPocReviewQuery).
    // Cũng KHÔNG có danh sách giả định của AI Design Spec: cổng rà giả định giữa spec và POC đã gỡ —
    // duyệt Product Brief là chạy thẳng một mạch tới bản demo.
    public required IReadOnlyList<CoverageMapItem> Coverage { get; init; }

    /// <summary>Tiến độ thanh "Đã rõ x/y nhóm" — cùng công thức với bản JS renderCoverage.</summary>
    public required CoverageProgress CoverageProgress { get; init; }

    // Id các bản Product Brief có ảnh chụp bảng luồng/bản thiết kế ⇒ popup dựng tab "Trực quan" cho chúng. Chỉ
    // là một cờ: hai cột JSON nặng không được kéo về trang, partial của tab nạp riêng (GetBriefVisualQuery).
    public required IReadOnlySet<Guid> BriefsWithVisual { get; init; }

    /// <summary>Ghi chú đã gửi chưa vào bản nháp — nút Approve phải hỏi lại, xem <see cref="BriefNoteFreshness"/>.</summary>
    public bool BriefNotesPending { get; init; }

    /// <summary>Cổng tạo tài liệu (nút "Write Requirement") — luật ở <see cref="WriteRequirementGate.Resolve"/>.</summary>
    public required WriteRequirementGate.State WriteGate { get; init; }

    /// <summary>Lượt BA mời tạo tài liệu không được vẽ bong bóng — xem <see cref="RequirementReadinessGate.InviteTurnToHide"/>.</summary>
    public Guid? HiddenInviteTurnId { get; init; }

    /// <summary>Bảng cột ĐÃ LƯU của từng file bảng tính, theo tên file (không phân biệt hoa thường).</summary>
    public required IReadOnlyDictionary<string, List<SourceColumnNote>> SavedColumnMaps { get; init; }

    public required IReadOnlyDictionary<Guid, List<BAChatQuestion>> QuestionsByTurn { get; init; }

    public required IReadOnlyDictionary<Guid, List<SourceColumnNote>> ColumnMapByTurn { get; init; }

    /// <summary>Các câu hỏi gộp của một lượt (cột AgentConversation.Questions đã giải mã). Rỗng nếu không có.</summary>
    public List<BAChatQuestion> QuestionsFor(Guid turnId) =>
        QuestionsByTurn.TryGetValue(turnId, out var questions) ? questions : new List<BAChatQuestion>();

    /// <summary>Bảng cột BA đề xuất ghi trên một lượt (cột AgentConversation.ColumnMap đã giải mã). Rỗng nếu không có.</summary>
    public List<SourceColumnNote> ColumnMapFor(Guid turnId) =>
        ColumnMapByTurn.TryGetValue(turnId, out var columns) ? columns : new List<SourceColumnNote>();
}
