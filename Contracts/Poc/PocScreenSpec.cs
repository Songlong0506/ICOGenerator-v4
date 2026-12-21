using System.Text.Json;

namespace ICOGenerator.Contracts.Poc;

/// <summary>
/// ĐẶC TẢ MÀN HÌNH của bản demo (IR — file <c>04_Implementation/poc-screens.json</c>): agent POC không viết HTML
/// nữa mà khai báo màn nào có KHỐI nào (bảng, form, chi tiết, thẻ số, biểu đồ…) trỏ vào đối tượng/trường nào
/// của bản thiết kế UX, cộng dữ liệu mẫu. <c>PocSpecRenderer</c> dựng HTML TẤT ĐỊNH từ đây + bản thiết kế:
/// vị trí/nhãn/độ nổi/điều kiện của mọi nút đến từ § 6c, ô nhập và ràng buộc đến từ bảng trường § 6e, bố cục
/// đến từ dạng màn — nên hai bản demo của cùng một thiết kế trông như cùng một sản phẩm, và dev/BA đọc được
/// đặc tả này thay vì phải đoán ý từ HTML.
///
/// Mọi thuộc tính đều tuỳ chọn: màn hình không khai báo (hoặc khai báo không có khối nào) được dựng theo bố cục
/// mặc định của dạng màn (<c>PocSpecDefaults</c>). Tên đối tượng/trường/màn hình phải khớp ĐÚNG bản thiết kế —
/// <c>PocSpecValidator</c> từ chối thứ nó không biết thay vì đoán.
/// </summary>
public sealed class PocScreenSpec
{
    /// <summary>Phiên bản khuôn của file. Tăng khi đổi nghĩa một thuộc tính (đọc file cũ phải còn hiểu).</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public const int CurrentSchemaVersion = 1;

    /// <summary>Tên ứng dụng ở đầu sidebar + tiêu đề tab. Trống ⇒ giữ tên của shell.</summary>
    public string AppName { get; set; } = "";

    /// <summary>
    /// Dữ liệu mẫu theo đối tượng: tên đối tượng (đúng bản thiết kế) → các bản ghi, mỗi bản ghi là tên trường →
    /// giá trị. Giá trị giữ nguyên kiểu JSON (chuỗi/số/bool) để render định dạng đúng kiểu trường.
    /// </summary>
    public Dictionary<string, List<Dictionary<string, JsonElement>>> Data { get; set; } = new();

    public List<PocScreen> Screens { get; set; } = new();
}

/// <summary>Một màn hình của bản demo — khớp một màn của bản thiết kế qua <see cref="Screen"/>.</summary>
public sealed class PocScreen
{
    /// <summary>Tên màn ĐÚNG bản thiết kế (cũng là <c>data-view</c> của section và nhãn menu).</summary>
    public string Screen { get; set; } = "";

    /// <summary>Dòng ngữ cảnh dưới tiêu đề (<c>.page-sub</c>): phạm vi dữ liệu / vai đang xem. Trống ⇒ mục đích màn.</summary>
    public string Subtitle { get; set; } = "";

    /// <summary>Các khối từ trên xuống. Rỗng ⇒ bố cục mặc định của dạng màn.</summary>
    public List<PocBlock> Blocks { get; set; } = new();
}

/// <summary>
/// Một KHỐI của màn hình — loại khối quyết định thuộc tính nào có nghĩa (xem <see cref="PocBlockType"/>). Một lớp
/// phẳng thay vì cây kế thừa: model sinh JSON phẳng ổn định hơn, và validator nói rõ thuộc tính nào thừa.
/// </summary>
public sealed class PocBlock
{
    /// <summary>
    /// Định danh ỔN ĐỊNH của khối trong màn (chữ thường, số, gạch nối). Trống ⇒ renderer tự đặt theo loại + thứ tự.
    /// Ghi chú review và bản bàn giao neo vào id này, nên đổi bố cục không làm mất neo của khối không đổi.
    /// </summary>
    public string Id { get; set; } = "";

    public string Type { get; set; } = "";

    /// <summary>Đối tượng của bản thiết kế mà khối trình bày (table/form/detail/board/library/wizard/list-detail/calendar).</summary>
    public string Object { get; set; } = "";

    /// <summary>Cột của bảng / thông tin trên thẻ — tên trường. Trống ⇒ mặc định theo bảng trường.</summary>
    public List<string> Columns { get; set; } = new();

    /// <summary>Trường của form / chi tiết. Trống ⇒ mọi trường nhập được (form) hoặc mọi trường (chi tiết).</summary>
    public List<string> Fields { get; set; } = new();

    /// <summary>Trường làm bộ lọc dạng dropdown trên thanh công cụ (enum/reference/user).</summary>
    public List<string> Filters { get; set; } = new();

    /// <summary>Nhóm trường của khối chi tiết (mỗi nhóm một thẻ có tiêu đề).</summary>
    public List<PocFieldGroup> Groups { get; set; } = new();

    /// <summary>Các bước của wizard (bước XEM LẠI cuối do renderer tự thêm).</summary>
    public List<PocFieldGroup> Steps { get; set; } = new();

    /// <summary>Các thẻ số của khối kpis.</summary>
    public List<PocKpi> Items { get; set; } = new();

    /// <summary>Các danh mục (đối tượng) của khối tabs — mỗi danh mục một tab CRUD.</summary>
    public List<string> Objects { get; set; } = new();

    public string Title { get; set; } = "";

    public string Subtitle { get; set; } = "";

    /// <summary>Nội dung chữ của khối alert.</summary>
    public string Text { get; set; } = "";

    /// <summary>Sắc thái: info|success|warning|danger (alert), good|warn|bad (kpi).</summary>
    public string Tone { get; set; } = "";

    /// <summary>Mã tác vụ của bản thiết kế mà khối hiện thực (hành động <c>section</c> của § 6c) — tiêu đề khối = nhãn hành động.</summary>
    public string Task { get; set; } = "";

    /// <summary>Khối chart: line|area|bar|hbar|donut|pareto|waterfall.</summary>
    public string Chart { get; set; } = "";

    /// <summary>Khối table: tô màu ô số theo ngưỡng (xem <see cref="PocHighlight"/>).</summary>
    public List<PocHighlight> Highlights { get; set; } = new();

    /// <summary>Khối chart: trường để gom nhóm (nhãn trục / phần của donut).</summary>
    public string GroupBy { get; set; } = "";

    /// <summary>Khối chart/kpi: count|sum|avg.</summary>
    public string Aggregate { get; set; } = "";

    /// <summary>Khối chart/kpi: trường số được cộng/trung bình.</summary>
    public string Field { get; set; } = "";

    /// <summary>Bề rộng trên lưới 12 cột (chart: 4/6/8/12). 0 ⇒ mặc định của loại khối.</summary>
    public int Width { get; set; }

    /// <summary>
    /// Khối table / list-detail: số dòng mỗi trang của bảng (5–100). 0 ⇒ mặc định (bảng 10, danh sách cạnh chi tiết 8).
    /// Trên 15 dòng thì bảng cuộn trong khung của nó với tiêu đề cột luôn hiện.
    /// </summary>
    public int PageSize { get; set; }

    /// <summary>
    /// VÙNG của màn mà khối đứng (<see cref="PocBlockRegion"/>): <c>top</c> trải hết bề ngang trên cùng, <c>main</c>
    /// (mặc định) cột chính, <c>side</c> cột phụ bên phải. Màn có ít nhất một khối <c>side</c> mới chia hai cột;
    /// không thì mọi khối xếp dọc theo thứ tự như trước.
    /// </summary>
    public string Region { get; set; } = "";

    /// <summary>Khối tree: trường CHA (tham chiếu về chính đối tượng). Trống ⇒ trường cha của bảng trường.</summary>
    public string Parent { get; set; } = "";

    /// <summary>Khối timeline: trường ngày BẮT ĐẦU của thanh. Trống ⇒ trường ngày bắt đầu của bảng trường.</summary>
    public string Start { get; set; } = "";

    /// <summary>Khối timeline: trường ngày KẾT THÚC của thanh. Trống ⇒ trường ngày kết thúc của bảng trường.</summary>
    public string End { get; set; } = "";

    /// <summary>Khối graph: các trường tham chiếu làm ĐƯỜNG NỐI. Rỗng ⇒ mọi trường tham chiếu của đối tượng.</summary>
    public List<string> Links { get; set; } = new();

    /// <summary>Khối custom: HTML tự viết — LỐI THOÁT có kiểm soát, bị đếm và báo trong audit.</summary>
    public string Html { get; set; } = "";

    /// <summary>Khối custom/widget: vì sao danh mục khối không diễn đạt được (bắt buộc — báo cáo và gói bàn giao nêu lại).</summary>
    public string Reason { get; set; } = "";

    /// <summary>
    /// Khối widget: THÂN hàm vẽ <c>function (root, api) { … }</c> (JavaScript). Chạy trong khung cô lập không có mạng,
    /// chỉ thấy <c>root</c> và API hẹp <c>api</c> (dữ liệu mẫu của các đối tượng khai báo, token, chọn/mở bản ghi) —
    /// xem <c>PocWidgetCode</c> cho luật và prompt <c>poc-preview-spec</c> cho API.
    /// </summary>
    public string Script { get; set; } = "";

    /// <summary>Khối widget: CSS riêng của widget (chỉ token qua <c>var(--…)</c>, không giá trị màu/cỡ thô, không <c>url()</c>).</summary>
    public string Style { get; set; } = "";

    /// <summary>Khối widget: chiều cao khung tính bằng px (160–800). 0 ⇒ 360 (hoặc 160 khi <see cref="Fit"/>).</summary>
    public int Height { get; set; }

    /// <summary>
    /// Khối widget: khung cao THEO NỘI DUNG (trang cuộn, khung không cuộn riêng) và không đóng khung thẻ — cho widget là
    /// nội dung chính của màn (lưới thẻ sản phẩm, luồng tin nhắn, bảng chọn). <see cref="Height"/> khi đó là chiều cao
    /// tối thiểu. Mặc định tắt: widget vẽ theo kích thước khung (sơ đồ, bản đồ) cần khung cố định.
    /// </summary>
    public bool Fit { get; set; }
}

/// <summary>Một nhóm trường có tiêu đề (nhóm của trang chi tiết, bước của wizard).</summary>
public sealed class PocFieldGroup
{
    public string Title { get; set; } = "";

    /// <summary>Một câu gợi ý dưới tiêu đề bước wizard.</summary>
    public string Hint { get; set; } = "";

    public List<string> Fields { get; set; } = new();
}

/// <summary>
/// Một thẻ số. Giá trị do renderer TÍNH từ dữ liệu mẫu (đếm/cộng/trung bình các bản ghi của <see cref="Object"/>
/// thoả <see cref="Where"/>), không phải số model tự ghi — số trên dashboard không thể lệch với danh sách.
/// </summary>
public sealed class PocKpi
{
    public string Label { get; set; } = "";

    /// <summary>Tên icon Bootstrap Icons (không cần tiền tố "bi-").</summary>
    public string Icon { get; set; } = "";

    /// <summary>good|warn|bad — màu của icon theo ý nghĩa của chỉ số.</summary>
    public string Tone { get; set; } = "";

    public string Object { get; set; } = "";

    /// <summary>Điều kiện lọc: tên trường → giá trị phải bằng.</summary>
    public Dictionary<string, string> Where { get; set; } = new();

    /// <summary>count (mặc định) | sum | avg.</summary>
    public string Aggregate { get; set; } = "";

    /// <summary>Trường số cho sum/avg.</summary>
    public string Field { get; set; } = "";

    /// <summary>Hậu tố đơn vị khi hiển thị (vd "%", " EUR").</summary>
    public string Suffix { get; set; } = "";

    /// <summary>
    /// MỤC TIÊU của chỉ số (OEE 85, tỷ lệ phế phẩm 2). Có ⇒ thẻ hiện "Target …" + thanh tiến tới mục tiêu, và MÀU
    /// do code tính theo khoảng cách tới mục tiêu (đạt ⇒ good, hụt ≤ 10% ⇒ warn, còn lại ⇒ bad), ghi đè <see cref="Tone"/>
    /// — "liếc là thấy chỗ đỏ" phải đúng với số liệu, không phải màu model chọn trước.
    /// </summary>
    public decimal? Target { get; set; }

    /// <summary>higher (mặc định — càng cao càng tốt: OEE, sản lượng) | lower (càng thấp càng tốt: phế phẩm, phút dừng).</summary>
    public string Better { get; set; } = "";
}

/// <summary>
/// Một luật TÔ MÀU ô số của bảng theo ngưỡng (bảng sản lượng theo giờ: dưới 90% kế hoạch đỏ, 90–99% vàng). Luật đầu
/// tiên khớp thắng; ô không khớp luật nào giữ màu thường. Áp ở bộ dựng và lại sau mỗi lần bảng vẽ lại
/// (<c>table.js</c>), nên số vừa nhập cũng đổi màu ngay.
/// </summary>
public sealed class PocHighlight
{
    /// <summary>Trường số của đối tượng (phải là một cột của bảng).</summary>
    public string Field { get; set; } = "";

    /// <summary>Khớp khi giá trị NHỎ HƠN số này.</summary>
    public decimal? Below { get; set; }

    /// <summary>Khớp khi giá trị LỚN HƠN HOẶC BẰNG số này.</summary>
    public decimal? Above { get; set; }

    /// <summary>good | warn | bad.</summary>
    public string Tone { get; set; } = "";
}

/// <summary>
/// Giá trị <c>type</c> của các khối có sẵn (lưu trong <c>poc-screens.json</c> của dự án — không đổi tên). Danh mục
/// khối ĐẦY ĐỦ (loại nào hợp lệ, khối nào cần đối tượng, cách dựng) là <c>PocBlockCatalog</c> ở tầng Services: mỗi
/// loại khối là một module ở đó, hằng ở đây chỉ để code gọi tên khối không gõ chuỗi.
/// </summary>
public static class PocBlockType
{
    public const string Table = "table";          // bảng danh sách + thanh công cụ + hành động dòng/hàng loạt
    public const string Form = "form";            // form nhập liệu ngay trên màn (màn dạng form)
    public const string Detail = "detail";        // trang chi tiết một bản ghi: nhóm trường + bước trạng thái + lịch sử
    public const string ListDetail = "list-detail"; // danh sách bên trái + khung chi tiết bên phải
    public const string Kpis = "kpis";            // hàng thẻ số
    public const string Chart = "chart";          // một biểu đồ
    public const string Board = "board";          // kanban theo trạng thái
    public const string Calendar = "calendar";    // lịch tháng
    public const string Library = "library";      // thư viện chỉ đọc: tìm + lưới thẻ
    public const string Gallery = "gallery";      // lưới thẻ để duyệt/chọn/mua: ảnh bìa, giá, badge, hành động trên thẻ
    public const string Feed = "feed";            // dòng bài đăng: ô soạn bài, story, thẻ bài, cảm xúc, bình luận lồng, chia sẻ
    public const string Chat = "chat";            // nhắn tin: danh sách hội thoại + luồng bong bóng + ô soạn tin
    public const string Profile = "profile";      // trang cá nhân: ảnh bìa, ảnh đại diện, nút, tab Giới thiệu / bản ghi của người đó
    public const string Notifications = "notifications"; // hộp thông báo: dòng thông báo của tôi, chấm chưa đọc, tab All / Unread
    public const string Wizard = "wizard";        // nhập liệu nhiều bước
    public const string Tabs = "tabs";            // danh mục gom tab (master-data)
    public const string Alert = "alert";          // ghi chú nghiệp vụ trên màn
    public const string Custom = "custom";        // lối thoát: HTML tự viết, có lý do
    public const string Tree = "tree";            // cây phân cấp / sơ đồ tổ chức theo trường cha
    public const string Timeline = "timeline";    // dòng thời gian / Gantt: mỗi bản ghi một thanh từ ngày → đến ngày
    public const string Graph = "graph";          // sơ đồ quan hệ: bản ghi là nút, trường tham chiếu là đường nối
    public const string Compare = "compare";      // so sánh vài bản ghi cạnh nhau theo từng trường
    public const string Widget = "widget";        // widget tương tác tự viết, chạy cô lập: chỉ dữ liệu mẫu + token, không mạng
    public const string Station = "station";      // trạm làm việc tại hiện trường: một bản ghi, trạng thái to màu andon, nút cực to
    public const string Display = "display";      // màn treo tường / TV: ô lớn tô màu andon mỗi bản ghi, chỉ đọc, toàn màn hình
}

/// <summary>Vùng của màn hình mà một khối đứng (<see cref="PocBlock.Region"/>). Lưu trong <c>poc-screens.json</c> — không đổi tên.</summary>
public static class PocBlockRegion
{
    public const string Top = "top";      // trải hết bề ngang, trên hai cột (thẻ số, ghi chú)
    public const string Main = "main";    // cột chính (mặc định)
    public const string Side = "side";    // cột phụ bên phải (thẻ số, biểu đồ nhỏ, ghi chú, chi tiết ngắn)

    public static readonly string[] All = { Top, Main, Side };
}
