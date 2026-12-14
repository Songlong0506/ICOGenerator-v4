using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Requirements.Ux;

/// <summary>
/// Đọc HÌNH DẠNG dữ liệu của một đối tượng (<see cref="UxDataShape"/>) và các trường mà hình dạng đó đứng trên.
///
/// Hình dạng có hai nguồn: lượt kiểm kê NÊU nó (<see cref="UxObjectDraft.Shape"/>), hoặc nó SUY RA được từ các
/// trường — một trường tham chiếu tới chính đối tượng là quan hệ cha–con, tức một cây, dù lượt kiểm kê có nêu hay
/// không. Mọi tầng sau (thiết kế, POC, bàn giao) hỏi qua <see cref="Of"/> nên cùng một đối tượng không bao giờ là
/// cây ở tầng này mà là danh sách ở tầng kia.
/// </summary>
public static class UxDataShapes
{
    /// <summary>Giá trị hình dạng sạch: một giá trị của <see cref="UxDataShape.All"/>, hoặc rỗng (danh sách thường).</summary>
    public static string Normalize(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
        value = value switch
        {
            "hierarchy" or "org-chart" or "orgchart" or "parent-child" => UxDataShape.Tree,
            "graph" or "relations" or "relationships" => UxDataShape.Network,
            "gantt" or "period" or "roadmap" => UxDataShape.Timeline,
            _ => value
        };
        return UxDataShape.All.Contains(value) ? value : string.Empty;
    }

    /// <summary>Hình dạng của đối tượng: giá trị lượt kiểm kê nêu, không thì suy từ trường (cha cùng loại ⇒ cây).</summary>
    public static string Of(UxObject obj)
    {
        var stated = Normalize(obj.Shape);
        if (stated.Length > 0)
            return stated;
        return ParentField(obj) != null ? UxDataShape.Tree : string.Empty;
    }

    /// <summary>Trường CHA: trường tham chiếu (không phải trường hệ thống) trỏ về chính đối tượng.</summary>
    public static UxField? ParentField(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Reference && !f.System
            && RequirementText.Normalize(f.Reference) == RequirementText.Normalize(obj.Name));

    /// <summary>
    /// Hai trường ngày của một KHOẢNG thời gian: trường bắt đầu (tên có start/from/begin…, không thì trường ngày đầu
    /// tiên) và trường kết thúc (tên có end/to/due/finish…, không thì trường ngày kế tiếp). Trường hệ thống (ngày
    /// tạo, ngày sửa) không bao giờ là một đầu của khoảng.
    /// </summary>
    public static (UxField? Start, UxField? End) Period(UxObject obj)
    {
        var dates = obj.Fields.Where(f => f.Type is UxFieldType.Date or UxFieldType.DateTime && !f.System).ToList();
        var start = dates.FirstOrDefault(f => HasWord(f.Name, StartWords)) ?? dates.FirstOrDefault(f => !HasWord(f.Name, EndWords));
        var end = dates.FirstOrDefault(f => f != start && HasWord(f.Name, EndWords)) ?? dates.FirstOrDefault(f => f != start);
        return (start, end);
    }

    /// <summary>Các trường NỐI bản ghi với bản ghi khác (tham chiếu, không phải trường hệ thống) — cạnh của sơ đồ quan hệ.</summary>
    public static IReadOnlyList<UxField> Links(UxObject obj) =>
        obj.Fields.Where(f => f.Type == UxFieldType.Reference && !f.System && f.Reference.Trim().Length > 0).ToList();

    /// <summary>Dấu hình dạng trong các khối đầu vào của prompt (" [cây]"…), rỗng với danh sách thường.</summary>
    public static string Tag(string? shape) => Normalize(shape) switch
    {
        UxDataShape.Tree => " [cây]",
        UxDataShape.Network => " [mạng quan hệ]",
        UxDataShape.Timeline => " [dòng thời gian]",
        _ => string.Empty
    };

    private static readonly string[] StartWords = { "start", "from", "begin", "open", "kick" };
    private static readonly string[] EndWords = { "end", "to", "due", "finish", "until", "close", "deadline" };

    private static bool HasWord(string name, IEnumerable<string> words)
    {
        var parts = name.ToLowerInvariant().Split(new[] { ' ', '-', '_', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(p => words.Contains(p));
    }
}
