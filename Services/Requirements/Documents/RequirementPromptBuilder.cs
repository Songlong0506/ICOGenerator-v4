using ICOGenerator.Domain;

namespace ICOGenerator.Services.Requirements.Documents;

public class RequirementPromptBuilder
{
    // Lượt "Write Requirement" phía user: chỉ sinh Product Brief (dễ hiểu). AI Design Spec được
    // sinh ở bước Approve (xem BuildAiDesignSpec). conversationTranscript là bản ghi Hỏi–Đáp đầy đủ
    // (BA hỏi / Người dùng trả lời) — giữ cả câu hỏi để câu trả lời ngắn kiểu chip không mất ngữ cảnh.
    // organizationContext (có thể rỗng): bối cảnh tổ chức Bosch + đơn vị yêu cầu, render từ dữ liệu HR
    // thật — để tài liệu dùng đúng tên phòng ban/HoD thay vì "TBD". Xem OrganizationContextService.
    // conversationSummary (có thể rỗng) + approvedBrief (có thể null): xem ConversationSummarySection và
    // ApprovedBriefSection — hai khối này gánh phần hội thoại KHÔNG còn gửi nguyên văn khi buổi phỏng vấn
    // dài (BriefContextWindow). Thiếu chúng thì cắt transcript là làm mất thông tin.
    public string BuildProductBrief(
        Project project,
        string conversationTranscript,
        string currentProductBrief,
        string organizationContext = "",
        string distilledState = "",
        string conversationSummary = "",
        ProjectDocumentLookup.ApprovedDocument? approvedBrief = null)
    {
        return $$"""
Project:
{{project.Name}}

Project Description:
{{project.Description}}
{{OrganizationSection(organizationContext)}}{{ApprovedBriefSection(approvedBrief)}}{{ConversationSummarySection(conversationSummary)}}
Hội thoại khai thác yêu cầu (BA hỏi – Người dùng trả lời):
{{conversationTranscript}}
{{DistilledStateSection(distilledState)}}
Current Product Brief preview:
{{currentProductBrief}}

Your task:
- Write/update the Product Brief in plain, non-technical Vietnamese for a normal end user.
- Everything in the approved Product Brief above is already agreed by the user: KEEP it unless the conversation (or its summary) changes it, and add whatever the conversation adds on top.
- Return JSON only.
""";
    }

    // Vòng TỰ SOÁT bản nháp Product Brief: reviewer đối chiếu bản nháp với hội thoại để tìm vấn đề
    // thực chất (bỏ sót/sai lệch/tự thêm/giả định còn sót/thiếu mục). Xem Prompts/BusinessAnalyst/product-brief-review.v2.md.
    // organizationContext phải TRÙNG với khối đã đưa cho lượt soạn: tên phòng ban/HoD lấy từ đó là dữ
    // liệu hợp lệ, reviewer không được tính là "tự thêm ngoài hội thoại".
    public string BuildProductBriefReview(
        Project project,
        string conversationTranscript,
        string draftProductBrief,
        string organizationContext = "",
        string distilledState = "",
        string conversationSummary = "",
        ProjectDocumentLookup.ApprovedDocument? approvedBrief = null)
    {
        return $$"""
Project:
{{project.Name}}

Project Description:
{{project.Description}}
{{OrganizationSection(organizationContext)}}{{ApprovedBriefSection(approvedBrief)}}{{ConversationSummarySection(conversationSummary)}}
Hội thoại khai thác yêu cầu (BA hỏi – Người dùng trả lời):
{{conversationTranscript}}
{{DistilledStateSection(distilledState)}}
Bản nháp Product Brief cần soát:
{{draftProductBrief}}

Your task:
- Review the draft against the conversation and list substantive issues.
- Organization facts (department names, HoD/manager names) taken from the organization context above are legitimate — do NOT flag them as fabricated.
- The approved Product Brief and the conversation summary above are part of the record too: content traced to them is legitimate — do NOT flag it as fabricated or as invented beyond the conversation, and DO flag it when the draft silently drops something they state.
- Return JSON only.
""";
    }

    // Vòng SỬA sau tự soát (chạy đúng một lần): cùng system prompt với lượt soạn, nhưng kèm bản nháp
    // trước + danh sách vấn đề reviewer đã chỉ ra để model sửa đúng chỗ, giữ nguyên phần không bị chê.
    public string BuildProductBriefRevision(
        Project project,
        string conversationTranscript,
        string draftProductBrief,
        IReadOnlyList<string> reviewIssues,
        string organizationContext = "",
        string distilledState = "",
        string conversationSummary = "",
        ProjectDocumentLookup.ApprovedDocument? approvedBrief = null)
    {
        return $$"""
Project:
{{project.Name}}

Project Description:
{{project.Description}}
{{OrganizationSection(organizationContext)}}{{ApprovedBriefSection(approvedBrief)}}{{ConversationSummarySection(conversationSummary)}}
Hội thoại khai thác yêu cầu (BA hỏi – Người dùng trả lời):
{{conversationTranscript}}
{{DistilledStateSection(distilledState)}}
Bản nháp Product Brief trước (cần sửa):
{{draftProductBrief}}

Kết quả tự soát — các vấn đề PHẢI sửa cho hết:
{{string.Join("\n", reviewIssues.Select(i => "- " + i))}}

Your task:
- Rewrite the Product Brief fixing EVERY listed issue; keep the parts that were not criticized.
- Return JSON only.
""";
    }

    // Bước Approve: sinh AI Design Spec (kỹ thuật, có cấu trúc) từ Product Brief ĐÃ DUYỆT để Developer
    // Agent dựng POC. Bám đúng phạm vi của Product Brief, không thêm tính năng ngoài.
    // organizationContext (có thể rỗng): spec là ĐẦU VÀO DUY NHẤT của bước dựng POC, nên tên phòng ban/
    // chức danh/người thật phải vào spec (mục Sample Data) thì dữ liệu mẫu của POC mới "trông như của
    // công ty mình" thay vì "Nguyễn Văn A / Phòng X" chung chung.
    //
    // Prompt này chỉ CHỞ DỮ LIỆU: mỗi khối một dòng tiêu đề nói nó là gì. Luật "khối X thì làm gì ở mục nào của
    // spec" sống MỘT chỗ ở system prompt (ai-design-spec.v1.md, mục "Đầu vào" + định dạng từng mục). Trước đây
    // mỗi khối mang theo một đoạn "Bắt buộc với bảng này…" nhắc lại system prompt, cộng một đoạn "Your task" nhắc
    // lại lần nữa — cùng một luật "không thêm màn/bước/vai" có mặt tới năm lần trong một lời gọi.
    public string BuildAiDesignSpec(
        Project project,
        string approvedProductBrief,
        string currentAiDesignSpec,
        string organizationContext = "",
        string? realSampleData = null,
        string? permissionMatrix = null,
        string? flowMap = null,
        string? uxBlueprint = null,
        string? reportMap = null,
        string? patternGuide = null,
        string? permissionConflicts = null)
    {
        return $$"""
Project:
{{project.Name}}

Project Description:
{{project.Description}}
{{OrganizationSection(organizationContext)}}
Approved Product Brief (source of truth, non-technical):
{{approvedProductBrief}}
{{FlowMapSection(flowMap)}}{{UxBlueprintSection(uxBlueprint)}}{{PatternGuideSection(patternGuide)}}{{ReportMapSection(reportMap)}}{{PermissionMatrixSection(permissionMatrix)}}{{PermissionConflictSection(permissionConflicts)}}{{RealSampleDataSection(realSampleData)}}{{CurrentSpecSection(currentAiDesignSpec)}}
Hãy viết AI Design Spec theo đúng khung và luật ở system prompt. Chỉ trả về JSON.
""";
    }

    // Khối "bảng phân quyền đã chốt": người dùng đã tự chọn từng ô (vai trò × chức năng × màn hình, kèm
    // PHẠM VI DỮ LIỆU) ở cuối buổi phỏng vấn. Rỗng thì biến mất (dự án cũ, hoặc chưa chốt bảng).
    //
    // Đây là đường DUY NHẤT để phân quyền tới được POC ở dạng máy đọc được. Không có nó, phân quyền tan
    // vào văn xuôi của Product Brief và bản demo hiện đúng một bộ màn hình cho mọi vai — người xem demo
    // không có cách nào nghiệm thu "manager chỉ thấy nhân viên thuộc quyền", mà đó thường lại là ràng
    // buộc họ quan tâm nhất.
    private static string PermissionMatrixSection(string? permissionMatrix)
    {
        if (string.IsNullOrWhiteSpace(permissionMatrix))
            return string.Empty;

        return $"""

Bảng phân quyền người dùng ĐÃ CHỐT (họ tự chọn từng ô ở cuối buổi phỏng vấn — đây là YÊU CẦU, không phải giả định):
{permissionMatrix.Trim()}

""";
    }

    // Khối "bảng luồng nghiệp vụ": từng bước của từng luồng (chính + ngoại lệ). Rỗng thì biến mất.
    //
    // Đây là đường DUY NHẤT để chuỗi bước của từng luồng tới được spec ở dạng máy đọc được: mỗi bước thành
    // một chuyển trạng thái ở "## 8. Business Rules", và bộ kịch bản UAT sinh từ spec đi lại đúng các luồng
    // đó. Không có nó, luồng chỉ còn là văn xuôi của Product Brief.
    //
    // Nhãn nói đúng nguồn gốc: BA ráp bảng này từ hội thoại, và người dùng duyệt nó qua mục "Luồng sử dụng
    // điển hình" của Product Brief (mục đó kể lại đúng các luồng này). Brief và bảng nói khác nhau ở đâu thì
    // Brief đã duyệt thắng — nó là thứ người dùng đọc.
    private static string FlowMapSection(string? flowMap)
    {
        if (string.IsNullOrWhiteSpace(flowMap))
            return string.Empty;

        return $"""

Bảng luồng nghiệp vụ (BA ráp từ hội thoại; người dùng đã duyệt qua mục "Luồng sử dụng điển hình" của Product Brief — bám đúng các bước này; chỗ nào nói khác Product Brief thì Product Brief thắng):
{flowMap.Trim()}

""";
    }

    // Khối "bản thiết kế UX": màn hình theo pattern library, từng hành động đặt ở đâu và hành trình của từng
    // luồng. Rỗng thì biến mất.
    //
    // Vì sao nó cần ở đây dù mục "## 6. Screens To Generate" vẫn sinh được từ Product Brief: Brief là văn xuôi,
    // nên số màn hình và chỗ đặt từng nút là thứ model tự nghĩ lại mỗi lần sinh. Bản thiết kế là danh sách có
    // ranh giới, đã qua lint + vòng phản biện (UxDesignService). Mục §5, §6c, §6d của spec còn được hệ thống
    // chèn lại TẤT ĐỊNH sau lượt này (UxSpecSections) — khối này để §6 viết đúng ngay từ đầu.
    private static string UxBlueprintSection(string? uxBlueprint)
    {
        if (string.IsNullOrWhiteSpace(uxBlueprint))
            return string.Empty;

        return $"""

Bản thiết kế UX của ứng dụng (đã kiểm tự động theo pattern library — đây là THIẾT KẾ ĐÃ CHỐT, không phải gợi ý):
{uxBlueprint.Trim()}

""";
    }

    // Khối "bảng báo cáo đã chốt": mỗi báo cáo một dòng, kèm câu hỏi nó trả lời, đối tượng nó lấy số, các
    // chiều gộp/lọc, và CHỖ ĐỨNG của nó (một khối của màn tổng quan, hay một màn hình riêng). Rỗng thì biến mất (dự án cũ, dự án không cần báo cáo, hoặc chưa chốt bảng).
    //
    // Vì sao nó cần ở đây dù các màn hình báo cáo đã có mặt ở phạm vi: bảng màn hình chỉ chở được cái TÊN.
    // Phần quyết định một màn hình báo cáo có dùng được hay không — nó trả lời câu hỏi gì, lấy số từ đối
    // tượng nào, gộp/lọc theo chiều nào — nằm ở đây, và nếu không nạp vào thì bước sinh spec dựng ra một
    // bảng đổ toàn bộ dữ liệu ra màn hình rồi gọi đó là báo cáo.
    private static string ReportMapSection(string? reportMap)
    {
        if (string.IsNullOrWhiteSpace(reportMap))
            return string.Empty;

        return $"""

Bảng báo cáo / thống kê người dùng ĐÃ CHỐT (họ tự rà từng dòng — đây là YÊU CẦU, không phải giả định):
{reportMap.Trim()}

""";
    }

    // Khối "dữ liệu thật của người dùng": trích từ chính file Excel/CSV/Word họ đính kèm khi phỏng vấn.
    // Spec là đầu vào DUY NHẤT của bước dựng POC, nên đây là đường duy nhất để bản demo hiện lên đúng
    // danh mục/tên/con số của đơn vị yêu cầu thay vì "Sản phẩm A / Nguyễn Văn B" — thứ khiến người xem
    // demo mất niềm tin ngay dòng đầu tiên. Rỗng thì biến mất (dự án không đính kèm file nào).
    private static string RealSampleDataSection(string? realSampleData)
    {
        if (string.IsNullOrWhiteSpace(realSampleData))
            return string.Empty;

        return $"""

Dữ liệu THẬT trích từ tài liệu người dùng đính kèm (bảng tính/tài liệu của chính họ — dùng làm dữ liệu mẫu, không phải yêu cầu mới):
{realSampleData.Trim()}

""";
    }

    // Cách đặc tả riêng của các dạng màn CÓ trong bản thiết kế (SpecPatternGuide chọn từ
    // ai-design-spec-patterns.v1.md). Đứng ngay sau bản thiết kế vì nó đọc cùng lúc với danh sách màn.
    private static string PatternGuideSection(string? patternGuide)
    {
        if (string.IsNullOrWhiteSpace(patternGuide))
            return string.Empty;

        return $"""

Cách đặc tả các dạng màn có trong bản thiết kế:
{patternGuide.Trim()}

""";
    }

    // Điểm lệch máy phát hiện giữa bản thiết kế UX và bảng phân quyền (SpecPermissionConflicts). Không có khối
    // này thì model tự phân xử hai bảng "đã chốt" nói ngược nhau — mỗi lần một kiểu, và người dùng không thấy.
    private static string PermissionConflictSection(string? permissionConflicts)
    {
        if (string.IsNullOrWhiteSpace(permissionConflicts))
            return string.Empty;

        return $"""

Điểm lệch giữa bản thiết kế UX và bảng phân quyền (máy phát hiện — người dùng CHƯA quyết):
{permissionConflicts.Trim()}

""";
    }

    // Spec hiện có của phiên bản (chỉ có khi chạy lại bước này). Lần sinh đầu luôn rỗng ⇒ khối biến mất thay vì
    // để lại một tiêu đề trống.
    private static string CurrentSpecSection(string currentAiDesignSpec)
    {
        if (string.IsNullOrWhiteSpace(currentAiDesignSpec))
            return string.Empty;

        return $"""

AI Design Spec hiện có của phiên bản này (bản lần trước — viết lại cho đúng, không chỉ chép lại):
{currentAiDesignSpec.Trim()}

""";
    }

    // Lượt team dev trigger ở Agent Dashboard: soạn bộ tài liệu kỹ thuật nặng từ Product Brief +
    // AI Design Spec đã duyệt, bám theo template công ty.
    public string BuildTechnicalDocs(
        Project project,
        string productBrief,
        string aiDesignSpec,
        string currentBrd,
        string currentSrs,
        string currentFsd,
        string currentStories,
        string brdTemplate,
        string srsTemplate,
        string fsdTemplate,
        string userStoriesTemplate,
        string organizationContext = "",
        string? revisionFeedback = null)
    {
        return $$"""
Project:
{{project.Name}}

Project Description:
{{project.Description}}
{{OrganizationSection(organizationContext)}}
Approved Product Brief (source of truth, non-technical):
{{productBrief}}

Approved AI Design Spec (source of truth, technical):
{{aiDesignSpec}}

Current BRD preview:
{{currentBrd}}

Current SRS preview:
{{currentSrs}}

Current FSD preview:
{{currentFsd}}

Current UserStories preview:
{{currentStories}}

Company BRD Template:
{{brdTemplate}}

Company SRS Template:
{{srsTemplate}}

Company FSD Template:
{{fsdTemplate}}

Company UserStories Template:
{{userStoriesTemplate}}
{{RevisionSection(revisionFeedback)}}
Your task:
- Update BRD.docx structured data based on Company BRD Template.
- Update SRS.docx structured data based on Company SRS Template.
- Update FSD.docx structured data based on Company FSD Template.
- Update UserStories.docx content.
- Keep everything consistent with the approved Product Brief and AI Design Spec.

General rules:
- Keep the same section order as the templates.
- Fill unknown sections with "TBD" or "Cần làm rõ".
- When the organization context above names real departments/HoD/managers relevant to this project, use those REAL names in stakeholder/scope sections instead of "TBD".
- Do NOT write source code or implementation files.
- Do NOT call tools.
- Return JSON only.
""";
    }

    // Khối "yêu cầu chỉnh sửa" khi người duyệt từ cổng duyệt gửi nhận xét về bộ tài liệu kỹ thuật
    // (RequestStageRevisionUseCase): BA cập nhật bộ tài liệu hiện có theo đúng nhận xét thay vì
    // soạn lại như mới. Rỗng thì biến mất, cùng cơ chế với OrganizationSection.
    private static string RevisionSection(string? revisionFeedback)
    {
        if (string.IsNullOrWhiteSpace(revisionFeedback))
            return string.Empty;

        return $"""

Reviewer change request (bản "Current ... preview" ở trên là kết quả lần trước — người duyệt yêu cầu CHỈNH SỬA; xử lý TRỌN VẸN từng ý dưới đây, giữ nguyên những phần không bị nhắc tới):
{revisionFeedback.Trim()}

""";
    }

    // Khối "bối cảnh tổ chức" chèn vào giữa prompt: rỗng thì biến mất không để lại dòng thừa; có nội dung
    // thì tự mang đúng một dòng trống đệm trên/dưới để khớp nhịp các section xung quanh.
    // Trạng thái máy đã chắt từ chính hội thoại này — bản đồ bao phủ và "Điểm cần làm rõ còn tồn đọng"
    // (xem RequirementCoverageService). Transcript thô KHÔNG thay được cho khối này ở bước soạn/soát
    // Brief:
    //
    // - Buổi phỏng vấn dài thì các lượt cũ đã bị nén khỏi phần nguyên văn; bản đồ bao phủ là chỗ duy
    //   nhất còn giữ chi tiết của chúng.
    // - "Điểm cần làm rõ còn tồn đọng" là thứ cổng readiness KHÔNG xét (cổng suy tất định từ bản đồ bao
    //   phủ). Đưa nó vào đây để van "không giả định" của bước soạn (needsClarification) có cơ sở dừng lại
    //   thay vì tự lấp chỗ trống.
    private static string DistilledStateSection(string distilledState)
    {
        if (string.IsNullOrWhiteSpace(distilledState))
            return string.Empty;

        return $"""

Trạng thái đã chắt từ hội thoại trên (đối chiếu MÁY MÓC với tài liệu: mỗi mục ở đây phải tìm được chỗ tương ứng trong tài liệu). Đây là bản ghi chép của chính hội thoại đó, chắt theo nhóm — KHÔNG được suy diễn thêm điều gì ngoài nó, nhưng cũng KHÔNG được bỏ qua: buổi phỏng vấn dài thì các lượt cũ đã bị nén khỏi phần nguyên văn phía trên, và những mục ở đây là thứ duy nhất còn giữ lại chi tiết của chúng:
{distilledState.Trim()}

""";
    }

    // Bản Product Brief ĐÃ DUYỆT gần nhất. Trước đây khối này KHÔNG hề có trong prompt: sau khi duyệt,
    // ApproveRequirementUseCase đổi chính dòng draft thành "V{n}", nên lượt soạn kế tiếp tra "draft" nhận
    // về chuỗi rỗng và transcript trở thành thứ DUY NHẤT chở nội dung V1 sang V2. Nạp vào đây vì đó là
    // bản duy nhất trong dự án có chữ ký người dùng (họ đã bấm Approve) — nó vừa là mỏ neo chống trôi cho
    // các lần soạn sau, vừa là thứ cho phép BriefContextWindow nén phần hội thoại trước mốc duyệt.
    private static string ApprovedBriefSection(ProjectDocumentLookup.ApprovedDocument? approvedBrief)
    {
        if (approvedBrief == null || string.IsNullOrWhiteSpace(approvedBrief.Content))
            return string.Empty;

        return $"""

Bản mô tả sản phẩm ĐÃ DUYỆT ({approvedBrief.VersionName}) — người dùng đã bấm Approve cho bản này, nên mọi điều trong đây là ĐÃ CHỐT (không phải giả định): giữ nguyên, chỉ đổi những chỗ mà hội thoại/tóm tắt bên dưới nói khác, và bổ sung những gì họ nói thêm sau đó:
{approvedBrief.Content.Trim()}

""";
    }

    // Tóm tắt các lượt hội thoại CŨ (Project.ConversationSummary, do ConversationMemoryService gộp dần).
    // Chỉ xuất hiện khi transcript đã bị cắt bớt (BriefContextWindow) — và khi đó nó BẮT BUỘC phải có
    // mặt: nó chính là chỗ chứa những lượt không còn gửi nguyên văn. Nói rõ "đã nén" để model không đọc
    // độ ngắn gọn của khối này như thể người dùng chỉ nói bấy nhiêu.
    private static string ConversationSummarySection(string conversationSummary)
    {
        if (string.IsNullOrWhiteSpace(conversationSummary))
            return string.Empty;

        return $"""

Tóm tắt các lượt hội thoại CŨ (đã nén — phần nguyên văn bên dưới chỉ còn các lượt gần đây; những điều nêu ở đây là điều người dùng ĐÃ nói, có giá trị ngang transcript):
{conversationSummary.Trim()}

""";
    }

    private static string OrganizationSection(string organizationContext)
    {
        if (string.IsNullOrWhiteSpace(organizationContext))
            return string.Empty;

        return $"""

Bối cảnh tổ chức Bosch (dữ liệu thật từ HR — khi nhắc tới phòng ban/chức danh/người phụ trách, dùng ĐÚNG tên trong này; nếu có mục "Đơn vị yêu cầu", ghi nhận nó là đơn vị chủ quản của dự án):
{organizationContext.Trim()}

""";
    }
}
