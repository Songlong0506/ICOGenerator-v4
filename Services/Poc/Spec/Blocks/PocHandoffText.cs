using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Câu dùng chung trong phần đặc tả bàn giao của các khối.</summary>
internal static class PocHandoffText
{
    /// <summary>Một phép đếm/tổng/trung bình viết thành lời: "sum of Days of Leave Request where Status = Approved".</summary>
    public static string Metric(string aggregate, string field, string obj, IReadOnlyDictionary<string, string> where)
    {
        var mode = aggregate.Trim().ToLowerInvariant();
        var what = mode switch
        {
            "sum" => "sum of " + field + " of " + obj,
            "avg" => "average " + field + " of " + obj,
            _ => "number of " + Plural(obj)
        };
        return where.Count == 0 ? what : what + " where " + string.Join(" and ", where.Select(w => w.Key + " = " + w.Value));
    }
}
