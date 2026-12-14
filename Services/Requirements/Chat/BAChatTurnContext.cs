using ICOGenerator.Localization;
using System.Text.Encodings.Web;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Prompts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using ICOGenerator.Services.Learning;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Documents;
using ICOGenerator.Services.Requirements.Gates;
using ICOGenerator.Services.Requirements.Interview;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Sources;
using ICOGenerator.Services.Requirements.Ux;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Llm.Providers;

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
