using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Localization;
using static ICOGenerator.Services.Requirements.RequirementText;
using ICOGenerator.Services.Requirements.Maps;

namespace ICOGenerator.Services.Requirements.Ux;

/// <summary>
/// Danh sách VAI của ứng dụng cho bản thiết kế UX: người làm các bước của bảng luồng, người làm các tác vụ,
/// và các cột vai của bảng phân quyền (người dùng sửa được ở popup — vai họ thêm tay cũng là vai thật).
///
/// <para>
/// "Hệ thống" không phải một vai: bước do ứng dụng tự làm (tự gửi email, tự đổi trạng thái) không có ai mở
/// menu để làm nó, nên dựng điều hướng cho "Hệ thống" là dựng một bộ menu không có người dùng. Cùng lý do,
/// người chỉ làm bước NGOÀI PHẦN MỀM (ca thật: HR gửi file nghỉ việc qua email) cũng không phải một vai.
/// </para>
/// </summary>
public static class UxRoles
{
    // Tên tiếng Anh cố định ở đây; cách gọi ở ngôn ngữ của người dùng ("Hệ thống", "Ứng dụng"…) nằm ở resource
    // `Cues.SystemActor` — thêm một ngôn ngữ là thêm file resource, không sửa code.
    private static readonly Lazy<HashSet<string>> SystemActors = new(() => new HashSet<string>(
        new[] { "system", "app", "application", "automatic", "auto", "scheduler", "job" }
            .Concat(LocList.All("Cues.SystemActor").Select(c => Normalize(c))),
        StringComparer.Ordinal));

    public static bool IsSystem(string? actor)
    {
        var key = Normalize(actor);
        return key.Length == 0 || SystemActors.Value.Contains(key);
    }

    public static List<string> Collect(string? flowMapJson, IEnumerable<UxTask>? tasks, string? permissionMatrixJson)
    {
        var result = new List<string>();
        void Add(string? raw)
        {
            var value = OneLine(raw);
            if (IsSystem(value) || result.Any(r => Normalize(r) == Normalize(value)))
                return;
            if (result.Count < PermissionMatrixBuilder.MaxRoles)
                result.Add(value);
        }

        foreach (var flow in FlowMapBuilder.Parse(flowMapJson))
        {
            Add(flow.Role);
            // Người làm bước NGOÀI PHẦN MỀM không phải người dùng của ứng dụng (HR gửi file qua email): dựng menu
            // cho họ là dựng một bộ menu rỗng không ai mở.
            foreach (var step in flow.Steps.Where(s => !s.OutsideSoftware))
                Add(step.Actor);
        }
        foreach (var actor in (tasks ?? Enumerable.Empty<UxTask>()).SelectMany(t => t.Actors))
            Add(actor);
        foreach (var role in PermissionMatrixBuilder.Roles(permissionMatrixJson))
            Add(role);

        return result;
    }
}
