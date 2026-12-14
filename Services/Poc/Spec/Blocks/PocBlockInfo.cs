namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Mô tả tĩnh của một loại khối — mọi nơi cần biết "có những khối nào, mỗi khối là gì" đọc từ đây: validator
/// (loại hợp lệ, khối cần đối tượng), prompt của agent POC (danh mục khối), bố cục mặc định của dạng màn, đặc tả
/// bàn giao (tên khối, thành phần UI tương ứng) và test (tài nguyên của shell, bảng ánh xạ thành phần).
/// </summary>
/// <param name="Type">Giá trị <c>type</c> trong <c>poc-screens.json</c>. Lưu trong file của dự án — không đổi tên.</param>
/// <param name="Title">Tên khối trong đặc tả bàn giao (tiếng Anh, như giao diện bản demo).</param>
internal sealed record PocBlockInfo(string Type, string Title)
{
    private readonly string? _idKind;

    /// <summary>Khối trình bày MỘT đối tượng: thiếu <c>object</c> thì lấy đối tượng của màn; không có thì không dựng.</summary>
    public bool ObjectBound { get; init; }

    /// <summary>Hậu tố của id tự đặt (<c>&lt;màn&gt;-&lt;hậu tố&gt;-&lt;n&gt;</c>). Mặc định là <see cref="Type"/>.</summary>
    public string IdKind
    {
        get => _idKind ?? Type;
        init => _idKind = value;
    }

    /// <summary>
    /// Khoá <c>poc</c> của thành phần trong <c>handoff/component-map.json</c> (thư viện UI nào dựng khối này).
    /// <c>null</c> ⇒ khối không có thành phần thư viện tương ứng (khối tự viết).
    /// </summary>
    public string? Component { get; init; }

    /// <summary>Đặc tả bàn giao ghi dòng "Object:" dưới khối (khối gom nhiều đối tượng hoặc tự nói nguồn thì không).</summary>
    public bool HandoffNamesObject { get; init; } = true;

    /// <summary>Dạng màn (<c>UxPattern</c>) mà bố cục mặc định là MỘT khối loại này trên đối tượng của màn.</summary>
    public IReadOnlyList<string> Patterns { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Khối gọn, đặt được ở cột phụ (<c>region: "side"</c>) mà vẫn đọc được: thẻ số, biểu đồ, ghi chú, chi tiết ngắn.
    /// Khối cần bề ngang (bảng, cây, dòng thời gian…) đặt ở cột phụ thì validator cảnh báo.
    /// </summary>
    public bool FitsSide { get; init; }

    /// <summary>File của shell (đường dẫn trong <c>manifest.json</c>) mà runtime của khối cần.</summary>
    public IReadOnlyList<string> Assets { get; init; } = Array.Empty<string>();

    /// <summary>Một dòng hướng dẫn cho agent POC: thuộc tính của khối và khi nào dùng (tiếng Việt, như prompt).</summary>
    public required string Prompt { get; init; }
}
