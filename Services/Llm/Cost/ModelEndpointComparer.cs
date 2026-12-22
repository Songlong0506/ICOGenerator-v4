namespace ICOGenerator.Services.Llm.Cost;

/// <summary>
/// So khoá (model, endpoint) không phân biệt hoa/thường — cách <see cref="ModelPriceBook"/> tra đơn giá. Trang
/// Usage gom nhóm lời gọi theo đúng luật này để mỗi nhóm khớp đúng một dòng giá; hai bản so khác nhau là
/// một nhóm có thể tách đôi ở Usage trong khi bảng giá coi là một.
/// </summary>
public sealed class ModelEndpointComparer : IEqualityComparer<(string ModelId, string Endpoint)>
{
    public static readonly ModelEndpointComparer Instance = new();

    public bool Equals((string ModelId, string Endpoint) x, (string ModelId, string Endpoint) y)
        => StringComparer.OrdinalIgnoreCase.Equals(x.ModelId, y.ModelId)
           && StringComparer.OrdinalIgnoreCase.Equals(x.Endpoint, y.Endpoint);

    public int GetHashCode((string ModelId, string Endpoint) obj)
        => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ModelId),
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Endpoint));
}
