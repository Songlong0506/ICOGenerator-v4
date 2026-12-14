using System.Text;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Requirements.Spec;

namespace ICOGenerator.Services.Requirements.Ux;

/// <summary>
/// Chèn TẤT ĐỊNH bản thiết kế UX vào AI Design Spec vừa sinh: thay thân mục <c>## 5. Navigation Structure</c>
/// bằng cây menu của bản thiết kế, và đặt hai mục máy đọc được <c>## 6c. UX Blueprint</c> (từng màn: dạng màn,
/// vai, từng hành động kèm vị trí/độ nổi/điều kiện trạng thái) + <c>## 6d. UX Journeys</c> (hành trình của
/// từng luồng) + <c>## 6e. Field Catalog</c> (các trường của từng đối tượng: kiểu, bắt buộc, ràng buộc, câu báo lỗi
/// — hợp đồng dữ liệu mà form của POC và bảng của bước Architecture cùng theo).
///
/// <para>
/// <b>Vì sao chèn bằng code chứ không dặn model chép.</b> Spec là đầu vào DUY NHẤT của bước dựng POC, và mọi
/// cổng phía sau (audit POC, kịch bản nghiệm thu, chấm hình UiUx) chỉ so POC với spec. Thứ model chép lại thì
/// trôi theo cách model diễn đạt; thứ code chèn thì đúng từng chữ với bản thiết kế — và
/// <c>PocSpec</c> đọc được nó để kiểm hành động có thật trên đúng màn (<c>PocAudit.CheckBlueprintActions</c>).
/// </para>
/// </summary>
public static class UxSpecSections
{
    public const string BlueprintHeading = AiDesignSpecFormat.BlueprintHeading;
    public const string JourneysHeading = AiDesignSpecFormat.JourneysHeading;
    public const string FieldCatalogHeading = AiDesignSpecFormat.FieldCatalogHeading;

    /// <summary>
    /// Spec đã chèn bản thiết kế. Không có bản thiết kế ⇒ trả nguyên spec. Có bảng luồng thì §6d tính lại hành
    /// trình từ bảng luồng + bản thiết kế ngay lúc này (<see cref="UxJourneyAnalyzer.Journeys"/>) thay vì dùng bản
    /// lưu từ lúc thiết kế — cách chọn tác vụ cho từng bước đã được sửa sau khi nhiều bản thiết kế được lưu, và
    /// spec sinh lại phải theo cách mới mà không bắt thiết kế lại.
    /// </summary>
    public static string Apply(string? spec, string? blueprintJson, string? flowMapJson = null)
        => Apply(spec, ForSpec(blueprintJson, flowMapJson));

    /// <summary>
    /// Bản thiết kế dùng cho MỘT lần sinh spec: hành trình tính lại từ bảng luồng (không có bảng luồng hoặc tính
    /// ra rỗng ⇒ giữ bản lưu). Bước sinh spec gọi đúng một lần rồi đưa cùng object cho khối prompt
    /// (<see cref="UxBlueprintRenderer.RenderSpecBlock(UxBlueprint)"/>) và cho §6d — hai chỗ tính riêng thì model
    /// viết §6 theo hành trình cũ còn §6d (kịch bản nghiệm thu đi theo) lại là hành trình mới.
    /// </summary>
    public static UxBlueprint ForSpec(string? blueprintJson, string? flowMapJson)
    {
        var bp = UxBlueprintBuilder.Parse(blueprintJson);
        if (bp.Screens.Count > 0 && !string.IsNullOrWhiteSpace(flowMapJson))
        {
            var fresh = UxJourneyAnalyzer.Journeys(bp, flowMapJson);
            if (fresh.Count > 0)
                bp.Journeys = fresh;
        }
        return bp;
    }

    /// <summary>Như <see cref="Apply(string?, string?, string?)"/>, trên bản thiết kế đã dựng sẵn bằng <see cref="ForSpec"/>.</summary>
    public static string Apply(string? spec, UxBlueprint? bp)
    {
        var content = spec ?? string.Empty;
        if (bp == null || bp.Screens.Count == 0 || content.Trim().Length == 0)
            return content;

        var lines = content.Replace("\r\n", "\n").Split('\n').ToList();

        RemoveSection(lines, l => l.StartsWith(BlueprintHeading, StringComparison.Ordinal));
        RemoveSection(lines, l => l.StartsWith(JourneysHeading, StringComparison.Ordinal));
        RemoveSection(lines, l => l.StartsWith(FieldCatalogHeading, StringComparison.Ordinal));
        ReplaceNavigation(lines, bp);

        var appendix = (RenderBlueprintSection(bp) + "\n" + RenderJourneysSection(bp) + "\n" + RenderFieldCatalogSection(bp))
            .TrimEnd().Split('\n');
        var insertAt = IndexOfSection(lines, IsUiDirectionHeading);
        if (insertAt < 0)
            insertAt = lines.Count;
        lines.InsertRange(insertAt, appendix.Append(string.Empty));

        return string.Join("\n", lines).TrimEnd() + "\n";
    }

    /// <summary>Mục <c>## 6c</c>: một <c>### Tên màn</c> mỗi màn, rồi mỗi hành động một dòng khuôn cố định.</summary>
    public static string RenderBlueprintSection(UxBlueprint bp)
    {
        var sb = new StringBuilder();
        sb.AppendLine(BlueprintHeading);
        sb.AppendLine("(Bản thiết kế UX đã chốt — hệ thống chèn tự động. POC dựng ĐÚNG như sau: mỗi hành động là một nút/khối mang ĐÚNG nhãn ghi ở cuối dòng, đặt đúng vị trí; nút có `when` chỉ hiện ở bản ghi đang ở trạng thái đó; `form: modal` là mở modal, `form: page` là sang trang nhập liệu.)");
        foreach (var screen in bp.Screens)
        {
            sb.AppendLine();
            sb.AppendLine($"### {screen.Name}");
            sb.AppendLine($"- Pattern: {screen.Pattern} · Object: {Or(screen.Object)} · Audience: {Or(string.Join(", ", screen.Audience))} · Entry: {screen.Entry}"
                + (screen.Tabs.Count > 0 ? $" · Tabs: {string.Join(", ", screen.Tabs)}" : string.Empty));
            foreach (var action in screen.Actions)
                sb.AppendLine($"- Action {action.Task} | {action.Placement} | {action.Prominence} | when: {Or(action.WhenState)} | form: {action.Form} | {action.Label}");
        }
        return sb.ToString();
    }

    public static string RenderJourneysSection(UxBlueprint bp)
    {
        var journeys = bp.Journeys.Where(j => j.Steps.Count > 0).ToList();
        if (journeys.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(JourneysHeading);
        sb.AppendLine("(Hành trình của từng luồng qua các màn — kịch bản nghiệm thu đi đúng các đường này.)");
        foreach (var journey in journeys)
        {
            sb.AppendLine($"- {journey.Flow}:");
            foreach (var step in journey.Steps)
            {
                // Bước "Hệ thống" không ai bấm: ghi việc hệ thống làm, không ghi "System: bấm «Show Expired
                // Permits»" — kịch bản nghiệm thu đi theo dòng này sẽ đi tìm một người không tồn tại.
                sb.AppendLine(step.Outside
                    ? $"  - {step.Actor}: {step.Step} — ngoài phần mềm"
                    : UxRoles.IsSystem(step.Actor)
                        ? $"  - {Or(step.Actor)}: {step.Step} — hệ thống tự làm"
                        : $"  - {step.Actor}: bấm «{(step.Action.Length > 0 ? step.Action : step.Step)}» ở {Or(step.Screen)}");
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Mục <c>## 6e</c>: một <c>### Đối tượng</c> mỗi đối tượng đã có trường, rồi một bảng — mỗi trường một dòng.
    /// Rỗng khi chưa có mô hình dữ liệu (dự án cũ, hoặc lượt mô hình dữ liệu lỗi): khi đó §6 tự chọn trường như trước.
    /// </summary>
    public static string RenderFieldCatalogSection(UxBlueprint bp)
    {
        var objects = bp.Objects.Where(o => o.Fields.Count > 0).ToList();
        if (objects.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(FieldCatalogHeading);
        sb.AppendLine("(Mô hình dữ liệu đã chốt — hệ thống chèn tự động. Form, cột bảng và trang chi tiết dùng ĐÚNG tên trường; `Required: Yes` là ô bắt buộc (dấu *), `Auto` là hệ thống tự điền (không có ô nhập, chỉ hiện ở chi tiết/danh sách), `Computed` là tính ra theo công thức; `Error Message` là câu báo lỗi hiện dưới ô khi nhập sai.)");
        foreach (var obj in objects)
        {
            sb.AppendLine();
            sb.AppendLine($"### {obj.Name}");
            sb.AppendLine("| Field | Type | Required | Rules | Error Message |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var field in obj.Fields)
                sb.AppendLine($"| {Cell(field.Name)} | {field.Type} | {UxBlueprintRenderer.FieldRequirement(field)} | {Cell(Or(UxBlueprintRenderer.FieldRules(field)))} | {Cell(Or(field.ErrorMessage))} |");
        }
        return sb.ToString();
    }

    // Một ô của bảng Markdown: dấu | trong chữ sẽ cắt ô làm đôi.
    private static string Cell(string value) => value.Replace("|", "\\|");

    private static void ReplaceNavigation(List<string> lines, UxBlueprint bp)
    {
        var tree = UxBlueprintRenderer.RenderNavigationTree(bp).TrimEnd().Split('\n');
        var start = IndexOfSection(lines, AiDesignSpecFormat.IsNavigationHeading);
        if (start < 0)
        {
            var screens = IndexOfSection(lines, IsScreensHeading);
            var at = screens < 0 ? lines.Count : screens;
            lines.InsertRange(at, new[] { AiDesignSpecFormat.NavigationHeading }.Concat(tree).Append(string.Empty));
            return;
        }

        var end = AiDesignSpecFormat.NextLevel2Heading(lines, start + 1);
        lines.RemoveRange(start + 1, end - start - 1);
        lines.InsertRange(start + 1, tree.Append(string.Empty));
    }

    private static void RemoveSection(List<string> lines, Func<string, bool> isHeading)
    {
        var start = lines.FindIndex(l => isHeading(l.Trim()));
        if (start < 0)
            return;
        var end = AiDesignSpecFormat.NextLevel2Heading(lines, start + 1);
        lines.RemoveRange(start, end - start);
    }

    private static int IndexOfSection(List<string> lines, Func<string, bool> isHeading)
        => lines.FindIndex(l => AiDesignSpecFormat.IsLevel2Heading(l) && isHeading(l.Trim().ToLowerInvariant()));

    private static bool IsScreensHeading(string heading) => AiDesignSpecFormat.IsHeading(heading, AiDesignSpecFormat.ScreensHeading);

    private static bool IsUiDirectionHeading(string heading) => AiDesignSpecFormat.IsHeading(heading, AiDesignSpecFormat.UiDirectionHeading);

    private static string Or(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;
}
