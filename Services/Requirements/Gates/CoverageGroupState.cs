using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Services.Requirements.Gates;

/// <summary>
/// Đọc trạng thái một nhóm của bản đồ bao phủ cho các cổng phần thiết kế. Nhận ra nhóm bằng KHOÁ
/// (<see cref="CoverageGroupKey"/>) chứ không bằng nhãn: nhãn là chữ người dùng đọc, đổi theo ngôn ngữ.
/// Nhóm không có mặt trong bản đồ ⇒ false (fail-closed): bản đồ thiếu dòng là bản đồ hỏng, không phải một
/// nhóm đã xong.
/// </summary>
internal static class CoverageGroupState
{
    /// <summary>Nhóm đã <c>[RÕ]</c>.</summary>
    public static bool IsClear(IReadOnlyList<CoverageMapItem> items, string key)
        => Find(items, key)?.Status == CoverageStatus.Clear;

    /// <summary>Nhóm đã được CHẠM TỚI: <c>[RÕ]</c> hoặc <c>[KHÔNG ÁP DỤNG]</c>.</summary>
    public static bool IsSettled(IReadOnlyList<CoverageMapItem> items, string key)
    {
        var status = Find(items, key)?.Status;
        return status is CoverageStatus.Clear or CoverageStatus.NotApplicable;
    }

    private static CoverageMapItem? Find(IReadOnlyList<CoverageMapItem> items, string key)
        => items.FirstOrDefault(x => x.Key == key);
}
