namespace ICOGenerator.Services.Requirements.Spec;

/// <summary>
/// Các giả định ĐỔI KẾT QUẢ nghiệp vụ mà agent tự quyết — dòng bullet mang nhãn <see cref="Tag"/> trong AI Design Spec
/// (§10 Assumptions) và trong bản kiến trúc (<c>### Assumptions To Confirm</c>).
/// <para>
/// Vì sao phải đưa ra cổng duyệt: spec dài hàng trăm dòng và mục giả định nằm cuối cùng, nên một dòng kiểu "ca đêm
/// vắt qua ngày lễ hưởng hệ số nào" chỉ được đọc khi con số đã sai ở bản chạy thật. Prompt gắn nhãn, chỗ này lọc ra;
/// tài liệu cũ không có nhãn thì trả rỗng và cổng duyệt hiện như trước.
/// </para>
/// </summary>
public static class BusinessAssumptions
{
    public const string Tag = "[Business]";

    private const int MaxItems = 20;

    public static IReadOnlyList<string> Extract(string? markdown) =>
        (markdown ?? string.Empty).Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 2 && line[0] is '-' or '*' or '|' && line.Contains(Tag, StringComparison.OrdinalIgnoreCase))
            .Select(line => line.TrimStart('-', '*', '|', ' ').Replace("`", string.Empty).Replace("**", string.Empty))
            .Where(line => line.StartsWith(Tag, StringComparison.OrdinalIgnoreCase))
            .Select(line => line[Tag.Length..].Trim(' ', ':', '|'))
            .Where(line => line.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxItems)
            .ToList();
}
