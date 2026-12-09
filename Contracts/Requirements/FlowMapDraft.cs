namespace ICOGenerator.Contracts.Requirements;

/// <summary>
/// Kết quả của lượt RÁP BẢNG LUỒNG (<c>FlowMapDraftService</c>): các luồng nghiệp vụ BA ráp từ hội thoại.
///
/// <para>
/// Là contract RIÊNG chứ không dùng thẳng <see cref="FlowMapRow"/>: structured output buộc model điền đủ mọi
/// trường, mà <see cref="FlowMapStep.OutsideSoftware"/> là quyết định của lượt thiết kế UX — để nó trong schema là
/// mời model khai bừa một bước "làm ngoài phần mềm" ở lượt không có căn cứ nào cho việc đó.
/// </para>
/// </summary>
public class FlowMapDraft
{
    public List<FlowDraftRow> Flows { get; set; } = new();
}

/// <summary>Một luồng do model trả — <c>FlowMapBuilder.Build</c> chuẩn hoá thành <see cref="FlowMapRow"/>.</summary>
public class FlowDraftRow
{
    public string Name { get; set; } = "";

    /// <summary>Mã <see cref="FlowKind"/>: <c>main</c> hoặc <c>exception</c>.</summary>
    public string Kind { get; set; } = FlowKind.Happy;

    public string Role { get; set; } = "";

    /// <summary>Điều kiện kích hoạt — chỉ có nghĩa với luồng ngoại lệ.</summary>
    public string Trigger { get; set; } = "";

    public List<FlowDraftStep> Steps { get; set; } = new();
}

/// <summary>Một bước do model trả: ai làm, làm gì, sau đó ở trạng thái nào.</summary>
public class FlowDraftStep
{
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Outcome { get; set; } = "";
}
