using System.Globalization;
using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Poc.Spec.Blocks;

namespace ICOGenerator.Services.Poc.Handoff;

/// <summary>Đầu vào của <see cref="PocUiSpecWriter"/>: bản thiết kế + đặc tả màn hình + kết quả dựng của cùng bản demo.</summary>
public sealed record PocUiSpecInput(
    PocSpecModel Model,
    PocScreenSpec Spec,
    PocSpecRendering Rendering,
    string ProjectName,
    string DesignSystemVersion,
    DateTime? ApprovedAtUtc,
    DateTime GeneratedAtUtc);

/// <summary>
/// ĐẶC TẢ GIAO DIỆN bàn giao cho dev và BA (Markdown — gói bàn giao còn xuất HTML và .docx từ chính nội dung này).
///
/// Viết TẤT ĐỊNH từ đúng ba nguồn mà bản demo được dựng từ đó: bản thiết kế UX (vai, điều hướng, bảng trường § 6e,
/// hành động § 6c), đặc tả màn hình <c>poc-screens.json</c> và danh sách khối đã dựng của <see cref="PocSpecRenderer"/>
/// (cột/bộ lọc/cỡ trang sau khi áp mặc định). Không có câu nào do model viết — nên tài liệu không thể nói khác bản demo,
/// và mỗi khối mang đúng khoá neo (<c>data-poc-block</c>) mà ghi chú review và code dùng.
/// Ngôn ngữ của tài liệu là ngôn ngữ giao diện của bản demo (tiếng Anh), để nhãn/câu báo lỗi trích nguyên văn.
/// </summary>
public static class PocUiSpecWriter
{
    public static string Write(PocUiSpecInput input)
    {
        var model = input.Model;
        var appName = input.Rendering.AppName.Length > 0 ? input.Rendering.AppName : input.ProjectName;
        var sb = new StringBuilder();

        sb.Append("# ").Append(appName).AppendLine(" — UI specification").AppendLine();
        sb.Append("Project: ").Append(input.ProjectName).Append(". Generated ").Append(Date(input.GeneratedAtUtc)).Append(" from ")
          .Append(input.ApprovedAtUtc is { } approved
              ? "the APPROVED screen spec (poc-screens.approved.json, approved " + Date(approved) + ")"
              : "the CURRENT screen spec (poc-screens.json) — the POC has not been approved yet, so this can still change")
          .AppendLine(".").AppendLine();
        sb.AppendLine("Build the app so that every screen looks and behaves like the POC (poc-demo.html in this package). This document lists what the POC shows, screen by screen: what is on it, which fields and rules it uses, which actions it offers to whom and what they do. Labels, messages and status names are quoted exactly: use them as they are.");
        sb.AppendLine();
        sb.Append("Design system v").Append(input.DesignSystemVersion)
          .AppendLine(": colours, type, spacing, radius, shadows and motion are in design-tokens.css / _design-tokens.scss / design-tokens.json. component-map.json says which component of the app's UI library builds each POC component. Each block below carries its anchor key: the same key as data-poc-block in the POC and in review notes.");
        sb.AppendLine();

        WriteHandBuilt(sb, input.Rendering);
        WriteRolesAndNavigation(sb, model);
        WriteDataModel(sb, model);
        WriteScreens(sb, input);
        WriteConventions(sb);
        return sb.ToString();
    }

    // ---------------------------------------------------------------- phần tự viết

    // Widget và khối custom không phải component của thư viện UI: nêu ngay đầu tài liệu để dev/BA thấy trước khi ước
    // lượng, thay vì gặp chúng lẫn giữa các khối của từng màn.
    private static void WriteHandBuilt(StringBuilder sb, PocSpecRendering rendering)
    {
        var parts = rendering.Blocks.Where(b => b.Type is PocBlockType.Widget or PocBlockType.Custom).ToList();
        if (parts.Count == 0)
            return;
        sb.AppendLine("## Hand-built parts").AppendLine();
        sb.Append(parts.Count == 1 ? "This block is" : "These " + parts.Count.ToString(CultureInfo.InvariantCulture) + " blocks are")
          .AppendLine(" NOT components of the UI library: they were written by hand for this POC. Build each one as a component of its own (a widget's source is quoted under its block in section 3) and review it with the designer before estimating.");
        sb.AppendLine();
        sb.AppendLine("| Screen | Block | Kind | Why it is hand-built |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var part in parts)
            sb.Append("| ").Append(Cell(part.Screen)).Append(" | `").Append(part.Key).Append("` | ")
              .Append(part.Type == PocBlockType.Widget ? "interactive widget (code)" : "static HTML").Append(" | ")
              .Append(Cell(part.Source.Reason)).AppendLine(" |");
        sb.AppendLine();
    }

    // ---------------------------------------------------------------- vai và điều hướng

    private static void WriteRolesAndNavigation(StringBuilder sb, PocSpecModel model)
    {
        sb.AppendLine("## 1. Roles and navigation").AppendLine();
        var navigation = model.Blueprint.Navigation.Where(n => !string.IsNullOrWhiteSpace(n.Role)).ToList();
        if (navigation.Count == 0)
        {
            sb.AppendLine("The design has one audience: every screen below is reachable from the menu for every user.").AppendLine();
            return;
        }
        sb.AppendLine("| Role | Lands on | Menu |");
        sb.AppendLine("|---|---|---|");
        foreach (var nav in navigation)
            sb.Append("| ").Append(Cell(nav.Role)).Append(" | ").Append(Cell(nav.Landing)).Append(" | ")
              .Append(Cell(string.Join(" · ", nav.Items.Select(MenuText)))).AppendLine(" |");
        sb.AppendLine();
        sb.AppendLine("A screen is visible only to the roles in its Audience; a role that opens a screen it may not see gets the No access state.").AppendLine();
    }

    private static string MenuText(UxNavItem item) =>
        item.Children.Count == 0
            ? item.Label
            : item.Label + " (" + string.Join(", ", item.Children.Select(c => c.Label)) + ")";

    // ---------------------------------------------------------------- dữ liệu

    private static void WriteDataModel(StringBuilder sb, PocSpecModel model)
    {
        sb.AppendLine("## 2. Data and validation").AppendLine();
        sb.AppendLine("Every form validates these rules and shows the error message under the field, word for word.").AppendLine();
        foreach (var obj in model.Blueprint.Objects)
        {
            sb.Append("### ").AppendLine(obj.Name).AppendLine();
            if (!string.IsNullOrWhiteSpace(obj.Description))
                sb.AppendLine(obj.Description.Trim()).AppendLine();
            if (obj.Fields.Count > 0)
            {
                sb.AppendLine("| Field | Type | Required | Rules | Error message |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var field in obj.Fields)
                    sb.Append("| ").Append(Cell(field.Name)).Append(" | ").Append(Cell(TypeText(field))).Append(" | ")
                      .Append(field.System ? "set by the system" : field.Required ? "yes" : "no").Append(" | ")
                      .Append(Cell(Rules(field))).Append(" | ")
                      .Append(field.System ? "–" : Cell(PocSpecFields.ErrorMessage(field))).AppendLine(" |");
                sb.AppendLine();
            }
            var status = PocSpecModel.StatusField(obj);
            var states = status != null ? PocSpecNames.OptionsOf(status) : obj.States;
            if (states.Count > 0)
            {
                sb.Append("Status").Append(status != null ? " (" + status.Name + ")" : string.Empty).Append(": ")
                  .Append(string.Join(" → ", states.Select(s => s + " [" + PocStatusTone.Of(s) + "]"))).AppendLine(".");
                sb.AppendLine("The colour in brackets is the badge tone of that status (success, warning, danger, info, secondary).").AppendLine();
            }
        }
    }

    private static string TypeText(UxField field) => field.Type switch
    {
        UxFieldType.Reference when field.Reference.Length > 0 => "reference → " + field.Reference,
        UxFieldType.Enum => "choice",
        UxFieldType.LongText => "long text",
        UxFieldType.DateTime => "date and time",
        UxFieldType.Bool => "yes/no",
        _ => field.Type
    };

    private static string Rules(UxField field)
    {
        var rules = new List<string>();
        if (field.Unique) rules.Add("unique");
        if (field.MaxLength is > 0) rules.Add("max " + field.MaxLength.Value.ToString(CultureInfo.InvariantCulture) + " characters");
        if (field.Min != null) rules.Add("min " + Num(field.Min.Value));
        if (field.Max != null) rules.Add("max " + Num(field.Max.Value));
        if (field.Format.Trim().Length > 0) rules.Add("format: " + field.Format.Trim());
        var options = PocSpecNames.OptionsOf(field);
        if (field.Type == UxFieldType.Enum && options.Count > 0) rules.Add("one of: " + string.Join(", ", options));
        if (field.Formula.Trim().Length > 0) rules.Add("computed: " + field.Formula.Trim());
        return rules.Count == 0 ? "–" : string.Join("; ", rules);
    }

    // ---------------------------------------------------------------- màn hình

    private static void WriteScreens(StringBuilder sb, PocUiSpecInput input)
    {
        var model = input.Model;
        sb.AppendLine("## 3. Screens").AppendLine();
        var n = 0;
        foreach (var screen in model.Blueprint.Screens)
        {
            n++;
            var slug = PocSpecModel.Slug(screen.Name);
            var ir = input.Spec.Screens.FirstOrDefault(s => PocSpecModel.SameName(s.Screen, screen.Name));
            var obj = model.Object(screen.Object);
            sb.Append("### 3.").Append(n.ToString(CultureInfo.InvariantCulture)).Append(' ').AppendLine(screen.Name).AppendLine();

            sb.Append("- Route: `/").Append(slug).Append("` · pattern: ").Append(screen.Pattern)
              .Append(obj != null ? " · object: " + obj.Name : string.Empty).AppendLine();
            sb.Append("- Purpose: ").AppendLine(Text(ir?.Subtitle is { Length: > 0 } sub ? sub : screen.Purpose));
            sb.Append("- Audience: ").AppendLine(screen.Audience.Count > 0 ? string.Join(", ", screen.Audience) : "every role");
            sb.Append("- Opened from: ").AppendLine(screen.Entry == UxEntry.Drilldown ? "a record on another screen (not in the menu)" : "the menu");
            sb.AppendLine();

            WriteStates(sb, screen, obj);

            var blocks = input.Rendering.Blocks.Where(b => PocSpecModel.SameName(b.Screen, screen.Name)).ToList();
            if (blocks.Count > 0)
            {
                sb.AppendLine("**Layout, top to bottom**").AppendLine();
                foreach (var block in blocks)
                    WriteBlock(sb, model, block);
            }

            WriteActions(sb, model, screen);
        }
    }

    private static void WriteStates(StringBuilder sb, UxScreen screen, UxObject? obj)
    {
        var noun = obj != null ? PocSpecNames.Plural(obj.Name).ToLowerInvariant() : "items";
        var primary = screen.Actions.FirstOrDefault(a => a.Prominence == UxProminence.Primary && a.Placement == UxPlacement.Toolbar);
        sb.AppendLine("**States** (the POC previews each one with the Screen state picker in the top bar)").AppendLine();
        sb.AppendLine("| State | What the user sees |");
        sb.AppendLine("|---|---|");
        sb.AppendLine("| Normal | The layout below with live data. |");
        sb.AppendLine("| Loading | Skeleton rows (and skeleton KPI cards on dashboards) under the page header; the header and its actions stay. |");
        sb.Append("| Empty | \"No ").Append(Cell(noun)).Append(" yet\" — \"When there are ").Append(Cell(noun)).Append(", they show up here.\"")
          .Append(primary != null ? " with the \"" + Cell(primary.Label) + "\" button." : ".").AppendLine(" |");
        sb.Append("| Error | \"We couldn’t load ").Append(Cell(screen.Name)).AppendLine("\" — \"Check your connection and try again. If it keeps happening, contact support.\" with a Try again button. |");
        sb.Append("| No access | \"You don’t have access to ").Append(Cell(screen.Name)).AppendLine("\" — \"Ask your administrator for access if you need this page.\" |");
        sb.AppendLine();
    }

    private static void WriteBlock(StringBuilder sb, PocSpecModel model, PocRenderedBlock block)
    {
        var obj = model.Object(block.Object);
        var module = PocBlockCatalog.Find(block.Type);
        sb.Append("- **").Append(module?.Info.Title ?? block.Type).Append("** `").Append(block.Key).Append('`');
        if (block.Source.Title.Length > 0) sb.Append(" — \"").Append(block.Source.Title).Append('"');
        sb.AppendLine();
        // Phần riêng của từng loại khối do module của nó viết — cùng nơi với cách dựng khối đó.
        module?.WriteHandoff(sb, block, obj);
        if (block.Object.Length > 0 && module?.Info.HandoffNamesObject != false)
            sb.Append("  - Object: ").AppendLine(block.Object);
    }

    private static void WriteActions(StringBuilder sb, PocSpecModel model, UxScreen screen)
    {
        var actions = screen.Actions.Where(a => !string.IsNullOrWhiteSpace(a.Label)).ToList();
        if (actions.Count == 0)
        {
            sb.AppendLine();
            return;
        }
        sb.AppendLine().AppendLine("**Actions**").AppendLine();
        sb.AppendLine("| Action | Who | Where | Emphasis | Shown when | What it does |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var action in actions)
        {
            var task = model.Task(action.Task);
            sb.Append("| \"").Append(Cell(action.Label)).Append("\" (").Append(Cell(action.Task)).Append(") | ")
              .Append(Cell(task != null && task.Actors.Count > 0 ? string.Join(", ", task.Actors) : screen.Audience.Count > 0 ? string.Join(", ", screen.Audience) : "everyone")).Append(" | ")
              .Append(Cell(PlacementText(action.Placement))).Append(" | ")
              .Append(Cell(action.Prominence)).Append(" | ")
              .Append(Cell(action.WhenState.Trim().Length > 0 ? "status is " + action.WhenState.Trim() : "always")).Append(" | ")
              .Append(Cell(Effect(model, screen, action, task))).AppendLine(" |");
        }
        sb.AppendLine();
    }

    private static string PlacementText(string placement) => placement switch
    {
        UxPlacement.Toolbar => "page header",
        UxPlacement.Row => "each row",
        UxPlacement.Bulk => "bulk bar (selected rows)",
        UxPlacement.DetailHeader => "detail header",
        UxPlacement.Inline => "inline",
        UxPlacement.Filter => "filter bar",
        UxPlacement.Section => "own section",
        _ => placement
    };

    private static string Effect(PocSpecModel model, UxScreen screen, UxAction action, UxTask? task)
    {
        var obj = model.Object(task?.Object) ?? model.Object(screen.Object);
        var noun = obj?.Name.ToLowerInvariant() ?? "record";
        var form = action.Form == UxFormMode.Page
            ? "the " + (obj != null ? model.FormScreenFor(obj)?.Name ?? noun + " form" : "form") + " page"
            : "a dialog";
        switch (task?.Kind)
        {
            case UxTaskKind.Create:
                return $"Opens the new {noun} form in {form}; Save validates, adds the {noun} and confirms with a toast.";
            case UxTaskKind.Edit:
                return $"Opens the {noun} form filled in, in {form}; Save validates and updates it.";
            case UxTaskKind.Delete:
                return $"Asks for confirmation (\"This cannot be undone.\"), then deletes the {noun}.";
            case UxTaskKind.Transition:
                var to = task.ToState.Trim();
                if (to.Length == 0)
                    return $"Changes the status of the {noun}.";
                var from = task.FromState.Trim().Length > 0 ? task.FromState.Trim() : action.WhenState.Trim();
                var move = from.Length > 0 ? $"Moves the {noun} from {from} to {to}" : $"Moves the {noun} to {to}";
                return PocStatusTone.Of(to) == PocStatusTone.Danger
                    ? move + " after a confirmation dialog with an optional reason; the reason goes into the history."
                    : move + " and records it in the history; a toast confirms it.";
            case UxTaskKind.View:
                var detail = obj != null ? model.DetailScreenFor(obj) : null;
                return detail != null ? $"Opens {detail.Name} for that {noun}." : $"Shows the {noun} details.";
            case UxTaskKind.Export:
                return "Downloads the list as shown (search and filters applied).";
            case UxTaskKind.Import:
                return $"Opens the import of {PocSpecNames.Plural(noun)} from a file.";
            case UxTaskKind.Bulk:
                return "Applies to every selected row; rows that do not qualify are skipped and counted in the toast.";
            default:
                return task != null && task.Name.Trim().Length > 0 ? task.Name.Trim() + "." : "–";
        }
    }

    // ---------------------------------------------------------------- quy ước chung

    private static void WriteConventions(StringBuilder sb)
    {
        sb.AppendLine("## 4. Rules for every screen").AppendLine();
        sb.AppendLine("- Page header: title, one-line context under it, actions on the right with the primary action last.");
        sb.AppendLine("- Buttons follow their Emphasis: primary = filled, secondary = outlined, overflow = in the \"…\" menu.");
        sb.AppendLine("- Status badges use the tone of their status (section 2), never a colour picked per screen.");
        sb.AppendLine("- Numbers and money are right-aligned; dates use one format across the app.");
        sb.AppendLine("- Every control is reachable with the keyboard and shows the focus ring; icons that carry meaning have a text label or aria-label.");
        sb.AppendLine("- Text and background colours come from the design tokens; the token pairs used for text meet WCAG AA contrast.");
        sb.AppendLine("- After an action, a toast confirms what changed; errors say what to do next.");
        sb.AppendLine();
    }

    // ---------------------------------------------------------------- tiện ích

    private static string Cell(string? text) =>
        Text(text).Replace("|", "\\|", StringComparison.Ordinal);

    private static string Text(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim())).Trim();

    private static string Num(decimal value) =>
        value.ToString(value == decimal.Truncate(value) ? "#,0" : "#,0.##", CultureInfo.InvariantCulture);

    private static string Date(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
