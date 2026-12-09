using ICOGenerator.Localization;

namespace ICOGenerator.Contracts.Requirements;

/// <summary>
/// Loại của một luồng trong bảng luồng nghiệp vụ. Giá trị là MÃ không phụ thuộc ngôn ngữ — đi vào JSON
/// của <c>Project.FlowMap</c> và là thứ model phải trả về ở lượt ráp luồng (<c>flow-map-draft.v1.md</c>).
/// Chữ người đọc thấy lấy qua <see cref="Label"/>.
/// </summary>
public static class FlowKind
{
    /// <summary>Đường đi thuận — việc chạy đúng như mong đợi.</summary>
    public const string Happy = "main";

    /// <summary>Một tình huống hỏng cụ thể và cách xử lý nó (từ chối, quá hạn, trùng, thiếu điều kiện…).</summary>
    public const string Exception = "exception";

    /// <summary>Hai loại hợp lệ, theo thứ tự bày trên bảng.</summary>
    public static readonly string[] All = { Happy, Exception };

    /// <summary>Nhãn của loại luồng theo ngôn ngữ đang dùng.</summary>
    public static string Label(string? kind) => Loc.T("FlowKind.Label." + Normalize(kind));

    /// <summary>
    /// Kéo mọi cách viết của model về đúng hai mã. Prompt đòi đúng mã, nên đường chính là so nguyên văn;
    /// phần còn lại đỡ cho model viết NHÃN thay cho mã ("ngoại lệ", "Exception flow") — so với nhãn và
    /// các cụm gợi ý của loại ngoại lệ ở mọi ngôn ngữ (resource <c>FlowKind.ExceptionCues</c>). Không nhận
    /// ra ⇒ coi là luồng chính.
    /// </summary>
    public static string Normalize(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (value.Length == 0 || value == Happy)
            return Happy;

        return value.Contains(Exception, StringComparison.Ordinal) || ExceptionCues().Any(cue => value.Contains(cue, StringComparison.Ordinal))
            ? Exception
            : Happy;
    }

    private static IEnumerable<string> ExceptionCues()
        => Loc.InAllLanguages("FlowKind.ExceptionCues").SelectMany(LocList.Split)
            .Concat(Loc.InAllLanguages("FlowKind.Label." + Exception).Select(x => x.ToLowerInvariant()));
}

/// <summary>
/// MỘT bước của một luồng: ai làm, làm gì, sau đó hệ thống ở trạng thái nào.
///
/// <para>
/// Bước là chữ tự do, không phải khóa nối sang bảng nào: bản thiết kế UX nối với bước bằng CHỮ (ô "phục vụ
/// bước" của tác vụ — <c>UxInventoryBuilder.UncoveredSteps</c>), nên lượt ráp lại luồng phải giữ nguyên chữ của
/// bước không đổi (xem <c>FlowMapDraftService</c>).
/// </para>
/// </summary>
public class FlowMapStep
{
    /// <summary>Vai trò thực hiện bước, tiếng Anh như bảng phân quyền gọi ("Employee", "HoD", "Hệ thống").</summary>
    public string Actor { get; set; } = "";

    /// <summary>Hành động ở bước này ("Gửi đơn đăng ký").</summary>
    public string Action { get; set; } = "";

    /// <summary>Trạng thái/kết quả sau bước ("Đơn ở trạng thái Chờ duyệt"). Rỗng nếu bước không đổi trạng thái.</summary>
    public string Outcome { get; set; } = "";

    /// <summary>
    /// Bước này được làm NGOÀI PHẦN MỀM (gọi điện, xuống kiểm tra tận nơi, một bộ phận khác gửi file qua
    /// email…) — ứng dụng không có màn hình hay chức năng nào cho nó, và đó là chủ ý chứ không phải lỗ hổng.
    ///
    /// <para>
    /// Cờ do BA đặt ở lượt DANH MỤC TÁC VỤ của bản thiết kế UX (<c>UxDesignService</c>), SAU lượt ráp
    /// luồng: bước vẫn là một phần của câu chuyện nghiệp vụ nên không bị bỏ khỏi luồng, nhưng
    /// phép kiểm mối nối luồng ⇄ tác vụ (<c>UxInventoryBuilder.UncoveredSteps</c>) thôi đòi một tác vụ phụ
    /// trách nó. Trước khi có cờ này, đúng loại bước ấy là thứ bị hỏi ngược người dùng "bước này làm ngoài
    /// phần mềm hay còn thiếu màn hình?" — một quyết định thiết kế mà họ đi thuê BA để ra.
    /// </para>
    ///
    /// <para>
    /// Không phải chữ ký của người dùng: đó là quyết định thiết kế của BA, giống mọi phần khác của bản thiết
    /// kế UX. Model của lượt ráp luồng không trả cờ này (<see cref="FlowMapDraft"/> không có trường đó); lượt
    /// ráp lại chép nó sang bước giữ nguyên chữ (<c>FlowMapBuilder.CarryOver</c>).
    /// </para>
    /// </summary>
    public bool OutsideSoftware { get; set; }

    /// <summary>Một câu của BA nói vì sao bước làm ngoài phần mềm. Chỉ có nghĩa khi <see cref="OutsideSoftware"/> bật.</summary>
    public string OutsideReason { get; set; } = "";
}

/// <summary>
/// MỘT luồng nghiệp vụ của ứng dụng: một chuỗi bước có tên, gắn với vai trò khởi xướng và loại
/// (<see cref="FlowKind"/>).
///
/// <para>
/// <b>BA ráp, người dùng không rà.</b> Định nghĩa ứng dụng có bao nhiêu luồng chính, bao nhiêu luồng ngoại lệ là
/// việc của BA: người dùng cung cấp yêu cầu trong hội thoại (BA hỏi, đào ngoại lệ, đề xuất quy trình tối ưu cho
/// họ gật), còn chuỗi bước là bản BA ráp lại từ đó ở bước "Write Requirement" (<c>FlowMapDraftService</c>). Chỗ
/// người dùng đọc và đính chính luồng là mục «Luồng sử dụng điển hình» của Product Brief (dựng từ chính bảng này)
/// và bản demo ở POC Review — xem <c>docs/requirement-flow.md</c>, mục "Bảng luồng: BA ráp ở Write Requirement".
/// </para>
///
/// <para>
/// Vì sao bảng phải chở NGOẠI LỆ: chuẩn <c>[RÕ]</c> của nhóm «Luồng ngoại lệ» đòi một tình huống hỏng cụ
/// thể kèm cách xử lý, và mỗi tình huống ấy thành một luồng ngoại lệ ở đây — tức một nhánh chuyển trạng thái của
/// spec và một kịch bản của bản demo, thay vì một câu nằm lại trong transcript.
/// </para>
///
/// <para>
/// Đây là đường để luồng đi tới POC: mỗi bước thành một chuyển trạng thái ở mục <c>## 8. Business Rules</c> của
/// AI Design Spec và một nút/hành động ở đúng màn của <c>## 6</c>.
/// </para>
/// </summary>
public class FlowMapRow
{
    /// <summary>Tên luồng theo ngôn ngữ nghiệp vụ ("Đăng ký khóa học", "Duyệt kế hoạch quý").</summary>
    public string Name { get; set; } = "";

    /// <summary>Một trong các hằng số <see cref="FlowKind"/>.</summary>
    public string Kind { get; set; } = FlowKind.Happy;

    /// <summary>Vai trò khởi xướng luồng. Rỗng nếu luồng do hệ thống tự chạy.</summary>
    public string Role { get; set; } = "";

    /// <summary>
    /// Điều kiện kích hoạt của một luồng NGOẠI LỆ ("người duyệt từ chối", "quá hạn đăng ký"). Rỗng với
    /// luồng chính — luồng chính không có điều kiện kích hoạt nào ngoài chính việc người dùng bắt đầu nó.
    /// </summary>
    public string Trigger { get; set; } = "";

    /// <summary>
    /// Các bước theo đúng THỨ TỰ XẢY RA — thứ tự là dữ liệu, không phải cách bày: nó đi thẳng vào các chuyển
    /// trạng thái ở <c>## 8. Business Rules</c> của spec, tức POC dựng theo đúng thứ tự này.
    /// </summary>
    public List<FlowMapStep> Steps { get; set; } = new();
}
