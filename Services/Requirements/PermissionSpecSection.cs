using System.Text;
using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Dựng TẤT ĐỊNH mục <c>## 6b. Permission Matrix</c> của AI Design Spec từ bảng phân quyền người dùng đã chốt
/// (<c>Project.PermissionMatrix</c>) và đặt nó ngay sau <c>## 6. Screens To Generate</c> — cùng cách
/// <see cref="UxSpecSections"/> chèn §5/§6c/§6d sau lượt gọi model.
///
/// <para>
/// <b>Vì sao không để model chép.</b> Luật của mục này vốn là "chép đúng bảng, không thêm vai, không nới phạm
/// vi" — tức một phép chép, và chép là việc code làm đúng từng chữ còn model thì không: thứ model chép trôi theo
/// cách diễn đạt, và mỗi dòng chép là output trả tiền + thời gian (ca CMMS: ~9,9k ký tự §6b trong một spec mà
/// gateway cắt kết nối ở ~8 phút). Spec là đầu vào duy nhất của POC; <c>PocSpec</c> đọc vai từ mục này cho khối
/// VIEW AS và audit, nên khuôn dòng cố định ở đây là khuôn parser bám theo.
/// </para>
///
/// <para>
/// Khuôn: mỗi TÁC VỤ một bullet cột 0 <c>- PM-n (&lt;màn&gt;): &lt;tác vụ&gt; — &lt;vai&gt; (&lt;phạm vi&gt;), …</c>
/// (<c>PocSpec</c> đọc vai ở đoạn sau gạch dài cuối cùng); bên dưới, các bullet thụt lề nói phạm vi CÓ LỌC
/// («của mình», «của đơn vị») thành ĐIỀU KIỆN LỌC cụ thể, và điều kiện của dòng. Vai bị ẩn không liệt kê từng
/// dòng — câu dẫn đầu mục nói một lần: vai vắng mặt ở dòng là vai bị ẩn. Tác vụ chưa vai nào có quyền ghi
/// vai trong ngoặc (<c>(chưa vai nào có quyền)</c>) để parser không đọc nhầm thành tên vai.
/// Chưa chốt bảng ⇒ đúng một bullet <c>- Không có</c> (như luật cũ của prompt khi thiếu khối bảng phân quyền).
/// </para>
/// </summary>
public static partial class PermissionSpecSection
{
    public const string Heading = "## 6b. Permission Matrix";

    /// <summary>Thân mục §6b (kèm tiêu đề) dựng từ JSON bảng phân quyền đã lưu.</summary>
    public static string Render(string? permissionMatrixJson)
    {
        var rows = PermissionMatrixBuilder.Parse(permissionMatrixJson);
        var sb = new StringBuilder();
        sb.Append(Heading).Append('\n');
        if (rows.Count == 0)
        {
            sb.Append("- Không có").Append('\n');
            return sb.ToString();
        }

        sb.Append("(Bảng phân quyền người dùng đã chốt — hệ thống chèn nguyên văn. Vai KHÔNG có mặt ở một dòng là vai KHÔNG được làm việc đó: POC ẩn nút/khối tương ứng với vai ấy. Phạm vi dữ liệu là ĐIỀU KIỆN LỌC THẬT của danh sách/hành động: «tất cả» = không lọc; «của mình», «của đơn vị» ghi điều kiện lọc ở dòng thụt lề. Dòng «(chưa vai nào có quyền)»: hành động vẫn đặt trên màn như bản thiết kế nhưng ẩn với mọi vai.)").Append('\n');

        var n = 0;
        foreach (var row in rows)
        {
            n++;
            var granted = row.Grants
                .Where(g => PermissionScope.IsGranted(g.Scope) && !string.IsNullOrWhiteSpace(g.Role))
                .ToList();
            var screen = string.IsNullOrWhiteSpace(row.Screen) ? "-" : row.Screen.Trim();
            var who = granted.Count > 0
                ? string.Join(", ", granted.Select(g => $"{g.Role.Trim()} ({PermissionScope.Label(g.Scope)})"))
                : "(chưa vai nào có quyền)";
            sb.Append($"- PM-{n} ({screen}): {row.Function.Trim()} — {who}").Append('\n');

            // Chỉ phạm vi CÓ lọc mới cần dòng điều kiện; «tất cả» đã nói đủ ở dòng chính. Không liệt kê "ẩn với"
            // từng vai: câu dẫn đầu mục đã nói vai vắng mặt là vai bị ẩn — liệt kê lại cho mọi dòng chỉ làm §6b
            // phình gấp đôi (ca PTW: 19k ký tự cho 52 dòng).
            foreach (var grant in granted.Where(g => FilterCondition(g.Scope) != null))
                sb.Append($"  - {grant.Role.Trim()}: {FilterCondition(grant.Scope)}").Append('\n');
            if (!string.IsNullOrWhiteSpace(row.Condition))
                sb.Append($"  - Điều kiện: {row.Condition.Trim()}").Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Spec có §6b dựng từ bảng phân quyền: bỏ mọi §6b đang có (model viết, vòng sửa nối vào, lần chạy trước),
    /// rồi đặt bản tất định ngay sau §6. Chạy lại không nhân đôi.
    /// </summary>
    public static string Apply(string? spec, string? permissionMatrixJson)
    {
        var content = spec ?? string.Empty;
        if (content.Trim().Length == 0)
            return content;

        var lines = content.Replace("\r\n", "\n").Split('\n').ToList();

        int existing;
        while ((existing = lines.FindIndex(IsPermissionHeading)) >= 0)
            lines.RemoveRange(existing, NextLevel2(lines, existing + 1) - existing);

        var block = Render(permissionMatrixJson).TrimEnd().Split('\n');
        lines.InsertRange(InsertionIndex(lines), block.Append(string.Empty));

        return string.Join("\n", lines).TrimEnd() + "\n";
    }

    // Ngay sau §6; không có §6 thì trước mục đầu tiên đứng sau nó trong khung (6c, 6d, 7, 8…), không nữa thì cuối file.
    private static int InsertionIndex(List<string> lines)
    {
        var screens = lines.FindIndex(l => SectionNumber(l) == "6");
        if (screens >= 0)
            return NextLevel2(lines, screens + 1);

        var after = lines.FindIndex(l => SectionNumber(l) is { } number && IsAfterSix(number));
        return after >= 0 ? after : lines.Count;
    }

    private static bool IsAfterSix(string number)
    {
        var digits = new string(number.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var major) && (major > 6 || (major == 6 && number.Length > 1));
    }

    private static bool IsPermissionHeading(string line)
        => Level2Regex().IsMatch(line)
           && (SectionNumber(line) == "6b" || line.Contains("permission matrix", StringComparison.OrdinalIgnoreCase));

    // Phạm vi → điều kiện lọc cụ thể mà màn hình POC áp cho vai đó; null với «tất cả» (không lọc gì).
    private static string? FilterCondition(string scope) => scope.Trim() switch
    {
        PermissionScope.Own => $"{PermissionScope.Label(PermissionScope.Own)} — lọc: chỉ bản ghi do chính người đang xem tạo/đứng tên",
        PermissionScope.Unit => $"{PermissionScope.Label(PermissionScope.Unit)} — lọc: bản ghi của nhân sự/đơn vị mà người đang xem phụ trách",
        PermissionScope.All => null,
        var other => other
    };

    private static int NextLevel2(List<string> lines, int from)
    {
        for (var i = from; i < lines.Count; i++)
        {
            if (Level2Regex().IsMatch(lines[i]))
                return i;
        }
        return lines.Count;
    }

    // "## 6. Screens To Generate" → "6"; "## 6b. Permission Matrix" → "6b"; dòng khác → null.
    internal static string? SectionNumber(string? line)
    {
        var m = SectionNumberRegex().Match(line ?? string.Empty);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    [GeneratedRegex(@"^##\s+(\d+[a-zA-Z]?)\b\.?")]
    private static partial Regex SectionNumberRegex();

    [GeneratedRegex(@"^##\s+\S")]
    private static partial Regex Level2Regex();
}
