using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Documents;
using ICOGenerator.Services.Requirements.Sources;

namespace ICOGenerator.Services.Requirements.Chat;

/// <summary>
/// Ngữ cảnh TẤT ĐỊNH của một lượt chat: mọi thứ suy được từ dữ liệu dự án TRƯỚC khi gọi model, chốt
/// đúng MỘT LẦN ở đầu lượt.
///
/// <para>
/// Vì sao nó là một vật chứ không phải mười lăm biến cục bộ: cả khối lắp ngữ cảnh (<see
/// cref="BAChatMessageComposer.BuildMessagesAsync"/>) lẫn các chốt chặn chạy SAU lời gọi model đều đọc đúng bộ dữ kiện này —
/// cổng nào đang mở, bảng nào vừa được BA soạn ngầm. Tính lại ở nhánh thứ hai là mở đường cho hai nhánh xét trên hai bản khác nhau, đúng loại vênh mà cả tầng cổng tất định của
/// luồng này sinh ra để dẹp.
/// </para>
/// </summary>
internal sealed record BAChatTurnContext(
    Project Project,
    ConversationMemoryService.Memory Memory,
    string? UserMemory,
    RequirementCoverageService.CoverageUpdate CoverageUpdate,
    List<ProjectSourceFile> Sources,
    SourceContext SourceContents,
    bool SourceTextInPrefix,
    int LastUserIndex,
    List<AskedQuestionHistory.AskedTurn> AskedBefore,
    int UserTurnCount,
    ProjectDocumentLookup.ApprovedDocument? ApprovedBrief,
    bool ChangeMode)
{
    public Guid ProjectId => Project.Id;

    public List<AgentConversation> Recent => Memory.RecentTurns;
}
