using System.ComponentModel;

namespace ICOGenerator.Contracts.Requirements;

/// <summary>
/// Hình dạng JSON của "Bản đồ bao phủ yêu cầu" — format LƯU TRỮ trên <c>Project.RequirementCoverageMap</c>
/// và một nửa schema structured output của lượt distill (<see cref="CoverageDistillDocument"/>).
/// <para>
/// Bản đồ chỉ chở TRẠNG THÁI: nhóm nào đã rõ và đã ghi nhận được những gì. CÂU HỎI còn phải hỏi
/// nằm ở danh sách riêng (<see cref="OpenQuestionDocument"/>, lưu trên <c>Project.OpenQuestions</c>) — xem
/// class đó cho lý do một nhóm cần nhiều hơn một câu hỏi.
/// </para>
/// <para>
/// Tên thuộc tính để ASCII có chủ đích: schema này được gửi thẳng cho model qua
/// <c>response_format: json_schema</c>, và nghĩa của từng trường thì nằm ở <see cref="DescriptionAttribute"/>
/// + prompt, chỗ diễn đạt được đầy đủ hơn một cái tên. Trạng thái vẫn giữ nguyên bốn nhãn tiếng Việt vì
/// chúng là từ vựng nghiệp vụ đã ghim trong prompt, trong DB và trên màn hình.
/// </para>
/// </summary>
public class CoverageMapDocument
{
    [Description("Đúng 11 nhóm thông tin, giữ nguyên thứ tự và tên nhóm của checklist.")]
    public List<CoverageMapEntry> Items { get; set; } = new();
}

/// <summary>
/// Kết quả MỘT lời gọi chắt lọc của <c>RequirementCoverageService</c>: bản đồ trạng thái + danh sách câu
/// hỏi, cùng đọc một hội thoại và cùng ghi ra trong một lượt.
/// <para>
/// <b>Vì sao một lời gọi chứ không hai.</b> Bản đồ và danh sách câu hỏi ràng buộc nhau chặt tới mức chúng
/// chỉ đúng khi được viết cùng nhau: một nhóm còn câu hỏi MỞ thì dòng của nó không được <c>[RÕ]</c>. Khi
/// chúng do hai lời gọi khác nhau chắt ra — bản đồ trong lượt chat, danh sách câu hỏi ở hậu kỳ — thì danh
/// sách luôn cũ hơn bản đồ đúng một lượt, và cổng "Write Requirement" bày ra một câu hỏi người dùng vừa
/// trả lời xong. Ghi chung một lượt thì độ trễ đó biến mất, và cùng với nó là cả tầng hoà giải hai bên.
/// </para>
/// <para>
/// <b>Đây là một BẢN VÁ, không phải ảnh chụp.</b> Model chỉ xuất phần ĐỔI ở lượt này — dòng bản đồ thay đổi
/// (nguyên dòng), câu hỏi mới hoặc câu hỏi cũ đổi trạng thái (trỏ bằng số thứ tự <c>#n</c> của khối echo),
/// số thứ tự các câu phải bỏ — còn <c>CoveragePatch</c> ráp nó lên trạng thái đang lưu. Bản ảnh chụp bắt
/// model chép lại cả 11 dòng lẫn mọi câu hỏi ở MỖI lượt, nên output lớn dần theo độ dài buổi phỏng vấn: ca
/// <i>E2E PTW Contractor Safety</i> (2026-12-05) đi từ 4,4k lên 10,5k token output (26s → 57s) trong 15
/// lượt, rồi vượt mốc ~60s mà gateway <c>aoai-farm</c> cắt kết nối — từ đó MỌI lượt distill đều lỗi, con
/// trỏ không nhích, và đầu vào của lượt sau còn dài hơn.
/// </para>
/// </summary>
public class CoverageDistillDocument
{
    [Description("CHỈ những dòng bản đồ THAY ĐỔI ở lượt này, mỗi dòng xuất NGUYÊN VẸN (key, label, core, status và TOÀN BỘ known). Dòng không đổi thì KHÔNG xuất. Chưa có bản đồ hiện có ⇒ xuất đủ 11 dòng.")]
    public List<CoverageMapEntry> Items { get; set; } = new();

    [Description("CHỈ câu hỏi MỚI (id = 0) và câu hỏi CŨ có thay đổi (id = số thứ tự #n trong danh sách câu hỏi hiện có) — đổi trạng thái sang ĐÃ TRẢ LỜI, mở lại, hoặc viết lại câu chữ. Câu không đổi thì KHÔNG xuất.")]
    public List<CoverageQuestionChange> Questions { get; set; } = new();

    [Description("Số thứ tự #n các câu hỏi cũ phải BỎ HẲN vì không còn đúng nữa. Câu đã được trả lời thì KHÔNG bỏ mà đánh ĐÃ TRẢ LỜI. Không có ⇒ mảng rỗng.")]
    public List<int> Dropped { get; set; } = new();
}

/// <summary>
/// Một mục của bản vá danh sách câu hỏi (<see cref="CoverageDistillDocument.Questions"/>): một câu hỏi MỚI
/// (<see cref="Id"/> = 0) hoặc phần ĐỔI của một câu đang có (<see cref="Id"/> = số thứ tự <c>#n</c> của nó
/// trong khối echo). Ở mục trỏ câu cũ, trường chữ để rỗng nghĩa là giữ nguyên — xem <c>CoveragePatch</c>.
/// </summary>
public class CoverageQuestionChange : OpenQuestionEntry
{
    [Description("Số thứ tự #n của câu hỏi trong danh sách câu hỏi hiện có; 0 nếu là câu hỏi MỚI.")]
    public int Id { get; set; }
}

/// <summary>Một nhóm thông tin trong <see cref="CoverageMapDocument"/>.</summary>
public class CoverageMapEntry
{
    [Description("Khoá của nhóm, chép đúng từ checklist (goal, roles, main-flow...).")]
    public string Key { get; set; } = string.Empty;

    [Description("Tên nhóm, chép đúng từ checklist.")]
    public string Label { get; set; } = string.Empty;

    [Description("Nhóm cốt lõi (★) hay không.")]
    public bool Core { get; set; }

    [Description($"Một trong: {CoverageStatus.Clear} | {CoverageStatus.Partial} | {CoverageStatus.NotAsked} | {CoverageStatus.NotApplicable}")]
    public string Status { get; set; } = string.Empty;

    /// <summary>
    /// Danh sách chứ không phải một ô tóm tắt: xem <see cref="CoverageMapItem.Known"/> cho lý do, và
    /// <c>Prompts/BusinessAnalyst/requirement-coverage.v5.md</c> cho luật viết từng phần tử.
    /// <para>
    /// Đọc được cả bản đồ CŨ (trường này từng là một chuỗi) nhờ <c>CoverageKnownJsonConverter</c> — được
    /// đăng ký ở <c>CoverageMapParser</c> chứ không gắn <c>[JsonConverter]</c> lên đây, vì chính lớp này
    /// còn được đem đi sinh JSON schema cho structured output và một converter tự viết làm bộ sinh schema
    /// mất kiểu của trường.
    /// </para>
    /// </summary>
    [Description("Những điều đã biết về nhóm này, MỖI Ý MỘT PHẦN TỬ, bám sát lời người dùng. Chở TRẠNG THÁI MỚI NHẤT: người dùng đính chính thì sửa/xoá phần tử cũ. Rỗng khi CHƯA HỎI.")]
    public List<string> Known { get; set; } = new();
}
