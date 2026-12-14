namespace ICOGenerator.Contracts.Requirements;

/// <summary>
/// VAI NỀN của ứng dụng nhà máy: <b>Employee</b>. Ai cũng là nhân viên — Manager, HOD, HR, bảo vệ… đều là
/// Employee trước khi là vai riêng của họ — nên điều gì vai Employee được làm thì MỌI vai khác cũng được làm
/// (xem/sửa dữ liệu "của mình" của chính họ, mở các màn của nhân viên). Vai riêng chỉ CỘNG THÊM quyền.
///
/// <para>
/// Luật này tất định chứ không để model tự suy: bảng phân quyền BA soạn suy quyền theo "ai làm bước nào của
/// luồng", nên bước "Employee khai giờ" chỉ gán cho Employee và Manager/HR mất luôn màn của chính họ; bản demo
/// chép nguyên bảng đó vào <c>data-roles</c> và người xem đổi sang vai HR thì không thấy màn nhân viên nào.
/// Áp ở ba chỗ, cùng một danh sách tên:
/// </para>
/// <list type="bullet">
///   <item>bảng phân quyền — <c>PermissionMatrixBuilder</c> nâng phạm vi của mọi vai lên ít nhất bằng vai nền
///   trên từng dòng, nên spec § 6b đã đúng từ nguồn;</item>
///   <item>shell POC — <c>roleAllows</c> trong <c>Prompts/Design/poc-shell/scripts/roles.js</c>: mục menu / màn hình
///   khai báo vai nền trong <c>data-roles</c> thì mọi vai đều mở được;</item>
///   <item>tầng tự kiểm POC — <c>PocAudit</c> và lượt đổi vai của <c>PocRuntimeChecker</c> hiểu cùng luật đó.</item>
/// </list>
/// Đổi danh sách ở đây thì đổi luôn mảng <c>BASE_ROLES</c> của shell và của <c>PocRuntimeChecker</c>
/// (<c>BaseRoleTests</c> canh hai chỗ đó).
/// </summary>
public static class BaseRole
{
    /// <summary>Tên vai nền đã chuẩn hoá (chữ thường, gộp khoảng trắng) — cả tiếng Anh lẫn tiếng Việt.</summary>
    public static readonly string[] Keys = { "employee", "employees", "nhân viên" };

    /// <summary>Nhãn vai có phải vai nền không (không phân biệt hoa thường / khoảng trắng thừa).</summary>
    public static bool Is(string? role) => Keys.Contains(Normalize(role));

    private static string Normalize(string? role) =>
        string.Join(' ', (role ?? string.Empty).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
