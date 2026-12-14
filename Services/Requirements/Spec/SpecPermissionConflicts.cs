using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Services.Requirements.Spec;

/// <summary>
/// Đối chiếu TẤT ĐỊNH bản thiết kế UX với bảng phân quyền trước khi sinh AI Design Spec, tìm những chỗ hai bảng
/// "đã chốt" nói ngược nhau:
/// <list type="bullet">
///   <item>tác vụ mà bản thiết kế giao cho một vai NGƯỜI (không phải "Hệ thống") nhưng bảng phân quyền không cho
///   vai nào làm — nút có trên màn mà không ai bấm được;</item>
///   <item>vai có màn/menu trong bản thiết kế nhưng không có một quyền nào trong bảng phân quyền.</item>
/// </list>
///
/// <para>
/// Ca thật (PTW, 2026-12-06): bản thiết kế có «Approve as Delegate» cho Delegated Approver và «Confirm LOTO» cho
/// Bosch Electrician, cả hai vai có menu riêng, nhưng hai dòng tương ứng của bảng phân quyền để trống. Prompt spec
/// lại bảo "chép đúng bảng phân quyền, không thêm quyền" ở một chỗ và "mỗi hành động của bản thiết kế thành một
/// nút" ở chỗ khác — model tự phân xử, mỗi lần một kiểu, và người dùng không bao giờ biết. Danh sách này đi vào
/// prompt cùng luật phân xử cố định (giữ bảng phân quyền, ghi từng điểm lệch vào mục Assumptions) và hiện ở tiến
/// độ của bước.
/// </para>
/// </summary>
public static class SpecPermissionConflicts
{
    /// <summary>Mỗi điểm lệch một dòng bullet; rỗng khi thiếu một trong hai bảng hoặc hai bảng khớp nhau.</summary>
    public static List<string> Find(string? blueprintJson, string? permissionMatrixJson)
    {
        var result = new List<string>();
        var bp = UxBlueprintBuilder.Parse(blueprintJson);
        var rows = PermissionMatrixBuilder.Parse(permissionMatrixJson);
        if (bp.Screens.Count == 0 || rows.Count == 0)
            return result;

        foreach (var row in rows)
        {
            if ((row.Grants ?? new List<PermissionGrant>()).Any(IsGranted))
                continue;

            var task = bp.Tasks.FirstOrDefault(t => UxBlueprintBuilder.SameId(t.Id, row.TaskId));
            var humans = task?.Actors.Where(a => !UxRoles.IsSystem(a)).Select(a => a.Trim()).ToList() ?? new List<string>();
            if (humans.Count == 0)
                continue;

            var labels = bp.Screens.SelectMany(s => s.Actions)
                .Where(a => UxBlueprintBuilder.SameId(a.Task, row.TaskId))
                .Select(a => $"«{a.Label}»")
                .Distinct()
                .ToList();
            var where = labels.Count > 0 ? $"{row.Screen} · {string.Join(", ", labels)}" : row.Screen;
            result.Add($"- {row.Function} ({where}): bản thiết kế giao cho {string.Join(", ", humans)} nhưng bảng phân quyền chưa cho vai nào làm.");
        }

        var grantedRoles = rows
            .SelectMany(r => r.Grants ?? new List<PermissionGrant>())
            .Where(IsGranted)
            .Select(g => g.Role.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var designRoles = bp.Screens.SelectMany(s => s.Audience)
            .Concat(bp.Navigation.Select(n => n.Role))
            .Where(r => !UxRoles.IsSystem(r))
            .Select(r => r.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var role in designRoles.Where(r => !grantedRoles.Contains(r)))
        {
            var screens = bp.Screens
                .Where(s => s.Audience.Any(a => string.Equals(a.Trim(), role, StringComparison.OrdinalIgnoreCase)))
                .Select(s => s.Name)
                .ToList();
            var where = screens.Count > 0 ? $"có màn trong bản thiết kế ({string.Join(", ", screens)})" : "có menu trong bản thiết kế";
            result.Add($"- Vai «{role}» {where} nhưng bảng phân quyền không cho vai này quyền nào.");
        }

        return result;
    }

    private static bool IsGranted(PermissionGrant? grant)
        => grant != null && PermissionScope.IsGranted(grant.Scope) && !string.IsNullOrWhiteSpace(grant.Role);
}
