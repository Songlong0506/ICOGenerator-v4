using System.Text.RegularExpressions;
using ICOGenerator.Localization;

namespace ICOGenerator.Services.Requirements.Spec;

/// <summary>
/// Khuôn chữ của AI Design Spec mà CODE vừa viết vừa đọc: tiêu đề các mục do hệ thống chèn, số mục, dòng giữ chỗ
/// "Không có", và cách nhận một tiêu đề viết bằng ngôn ngữ của người dùng. Đây là chỗ DUY NHẤT giữ các chuỗi đó.
///
/// <para>
/// <b>Vì sao phải một chỗ.</b> Spec đi qua nhiều tay: <c>PermissionSpecSection</c> và <c>UxSpecSections</c> chèn
/// mục, <c>SpecScreenAssembler</c> và <c>SpecSectionPatcher</c> ghép thân mục theo số, <c>PocSpec</c> đọc lại để
/// audit POC. Khi mỗi nơi tự viết chữ của mình ("Không có" ở chỗ ghi, "không có" trong resource ở chỗ đọc;
/// "điều hướng" viết cứng ở hai file), đổi câu chữ ở một nơi là nơi kia đọc trượt mà không lỗi build nào báo.
/// </para>
///
/// <para>
/// <b>Chữ theo ngôn ngữ nằm ở resource.</b> Tiêu đề tiếng Anh do prompt ghim nên nằm ở đây; cụm tương đương ở
/// ngôn ngữ của người dùng (model đôi khi vẫn viết tiêu đề tiếng Việt) nằm ở resource <c>Cues.*</c>
/// (<see cref="LocList"/>) — thêm một ngôn ngữ là thêm một file resource, không sửa code.
/// </para>
/// </summary>
public static partial class AiDesignSpecFormat
{
    public const string NavigationHeading = "## 5. Navigation Structure";
    public const string ScreensHeading = "## 6. Screens To Generate";
    public const string PermissionsHeading = "## 6b. Permission Matrix";
    public const string BlueprintHeading = "## 6c. UX Blueprint";
    public const string JourneysHeading = "## 6d. UX Journeys";
    public const string FieldCatalogHeading = "## 6e. Field Catalog";
    public const string UiDirectionHeading = "## 7. UI/UX Direction";
    public const string AssumptionsHeading = "## 10. Assumptions";

    /// <summary>Số mục của mục Screens To Generate — các mục ghép theo số đều so với nó.</summary>
    public const string ScreensNumber = "6";

    /// <summary>Thân của một mục rỗng: hệ thống ghi đúng dòng này, và <see cref="IsEmptyBullet"/> nhận lại nó.</summary>
    public const string EmptyBullet = "- Không có";

    /// <summary>"## 6. Screens To Generate" → "6"; "## 6b. Permission Matrix" → "6b"; dòng khác → null.</summary>
    public static string? SectionNumber(string? line)
    {
        var m = SectionNumberRegex().Match(line ?? string.Empty);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>Số mục đứng SAU mục 6 (6b, 6c, 7, 8…) — chỗ chèn mục 6 khi spec chưa có nó.</summary>
    public static bool IsAfterScreens(string number)
    {
        var digits = new string(number.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var major)
               && (major > 6 || (major == 6 && number.Length > digits.Length));
    }

    /// <summary>
    /// Dòng <paramref name="line"/> có phải mục mà hệ thống ghi bằng tiêu đề <paramref name="pinnedHeading"/> không:
    /// cùng số mục, hoặc có tên mục (vd "Permission Matrix") — spec đánh số lệch vẫn nhận ra. Chỉ gọi trên dòng
    /// tiêu đề <c>## …</c>: một dòng thân mục nhắc tới tên mục cũng "khớp".
    /// </summary>
    public static bool IsHeading(string? line, string pinnedHeading)
    {
        var text = line ?? string.Empty;
        var number = SectionNumber(pinnedHeading);
        var title = SectionNumberRegex().Replace(pinnedHeading, string.Empty).Trim();
        return (number != null && SectionNumber(text) == number)
               || (title.Length > 0 && text.Contains(title, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Tiêu đề mục điều hướng ("Navigation Structure", hoặc tiêu đề model viết bằng ngôn ngữ của người dùng —
    /// <c>UxSpecSections</c> giữ nguyên tiêu đề đó khi thay thân mục). Nhận cả dòng "## …" lẫn chữ tiêu đề trần.
    /// </summary>
    public static bool IsNavigationHeading(string? heading)
    {
        var text = (heading ?? string.Empty).ToLowerInvariant();
        return text.Contains("navigation", StringComparison.Ordinal) || HasCue(text, "Cues.Heading.Navigation");
    }

    /// <summary>Chữ tiêu đề có chứa một cụm của resource <paramref name="key"/> ở BẤT KỲ ngôn ngữ nào không.</summary>
    public static bool HasCue(string? text, string key)
        => LocList.All(key).Any(cue => (text ?? string.Empty).Contains(cue, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Bullet giữ chỗ — "Không có" (<see cref="EmptyBullet"/>), "N/A", "none", hay cụm tương đương ở ngôn ngữ khác
    /// (resource <c>Cues.EmptyBullet</c>) — không phải nội dung thật. Nhận chữ của bullet, đã bỏ dấu đầu dòng.
    /// </summary>
    public static bool IsEmptyBullet(string? text) => EmptyBulletText.Value.IsMatch((text ?? string.Empty).Trim());

    private static readonly Lazy<Regex> EmptyBulletText = new(() => new Regex(
        $"^(?:n/?a|none|{Regex.Escape(EmptyBullet[2..])}|{LocList.Alternation("Cues.EmptyBullet")})\\.?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled));

    /// <summary>
    /// Dòng tiêu đề mục cấp 2 (<c>## …</c>, không phải <c>###</c>) — luật DUY NHẤT để mọi parser cắt spec/Brief thành
    /// mục. Trước đây mỗi file giữ một regex riêng (có bản cho thụt lề, có bản đòi dấu cách sau <c>##</c>), nên cùng
    /// một dòng <c>"  ## 7. …"</c> hay <c>"##Màn hình"</c> là ranh giới mục ở parser này mà là dòng thân ở parser kia.
    /// Lấy bản rộng nhất: thụt tối đa 3 dấu cách (như Markdown), dấu cách sau <c>##</c> không bắt buộc, phải có chữ.
    /// </summary>
    public static bool IsLevel2Heading(string? line) => Level2HeadingRegex().IsMatch(line ?? string.Empty);

    /// <summary>Chữ của tiêu đề mục cấp 2 (đã trim, giữ nguyên số mục); dòng không phải tiêu đề cấp 2 → null.</summary>
    public static string? Level2HeadingText(string? line)
    {
        var m = Level2HeadingRegex().Match(line ?? string.Empty);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    /// <summary>Chỉ số dòng tiêu đề cấp 2 đầu tiên từ <paramref name="from"/> trở đi — hết mục; không còn thì <c>lines.Count</c>.</summary>
    public static int NextLevel2Heading(IReadOnlyList<string> lines, int from)
    {
        for (var i = from; i < lines.Count; i++)
        {
            if (IsLevel2Heading(lines[i]))
                return i;
        }
        return lines.Count;
    }

    [GeneratedRegex(@"^\s{0,3}##(?!#)\s*(\S.*)$")]
    private static partial Regex Level2HeadingRegex();

    [GeneratedRegex(@"^\s*##\s+(\d+[a-zA-Z]?)\b\.?")]
    private static partial Regex SectionNumberRegex();
}
