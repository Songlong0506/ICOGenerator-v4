using System.Globalization;
using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>Kết quả kiểm một đặc tả màn hình: lỗi chặn ghi, cảnh báo thì ghi nhưng báo lại cho model sửa.</summary>
public sealed record PocSpecValidation(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool Ok => Errors.Count == 0;

    public string ToText()
    {
        var sb = new StringBuilder();
        if (Errors.Count > 0)
        {
            sb.AppendLine($"ERRORS ({Errors.Count}) — nothing was written; fix and send again:");
            foreach (var e in Errors) sb.AppendLine("- " + e);
        }
        if (Warnings.Count > 0)
        {
            sb.AppendLine($"WARNINGS ({Warnings.Count}):");
            foreach (var w in Warnings) sb.AppendLine("- " + w);
        }
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Kiểm đặc tả màn hình (<see cref="PocScreenSpec"/>) với bản thiết kế UX TRƯỚC khi dựng: mọi màn, đối tượng,
/// trường mà đặc tả nhắc tới phải có thật trong thiết kế, và dữ liệu mẫu phải hợp kiểu, hợp lựa chọn, hợp ràng
/// buộc của bảng trường. Đây là chỗ "POC đúng thiết kế" trở thành một phép kiểm máy làm được, thay vì một lời
/// dặn trong prompt — lỗi bị chặn ngay ở công cụ, model nhận đúng câu cần sửa.
/// </summary>
public static class PocSpecValidator
{
    /// <summary>Id do khung vỏ demo giữ — nội dung không được dùng lại.</summary>
    public static readonly HashSet<string> ShellIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "userModal", "imprintModal", "appShell", "toastHost", "sbToggle", "navUser", "navUserRole", "navImprint", "viewAs", "viewAsList"
    };

    public static PocSpecValidation Validate(PocSpecModel model, PocScreenSpec spec)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (spec.SchemaVersion != PocScreenSpec.CurrentSchemaVersion)
            errors.Add($"schemaVersion must be {PocScreenSpec.CurrentSchemaVersion}.");

        ValidateData(model, spec, errors, warnings);

        var seenScreens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var screenSpec in spec.Screens)
        {
            var screen = model.Screen(screenSpec.Screen);
            if (screen == null)
            {
                errors.Add($"Screen '{screenSpec.Screen}' is not in the design. Screens: {string.Join(", ", model.Blueprint.Screens.Select(s => s.Name))}.");
                continue;
            }
            if (!seenScreens.Add(screen.Name))
                errors.Add($"Screen '{screen.Name}' is listed twice.");
            ValidateBlocks(model, spec, screen, screenSpec.Blocks, errors, warnings);
        }

        ValidateCoverage(model, spec, warnings);
        return new PocSpecValidation(errors, warnings);
    }

    // ---------------------------------------------------------------- dữ liệu mẫu

    private static void ValidateData(PocSpecModel model, PocScreenSpec spec, List<string> errors, List<string> warnings)
    {
        foreach (var (objectName, records) in spec.Data)
        {
            var obj = model.Object(objectName);
            if (obj == null)
            {
                errors.Add($"data: object '{objectName}' is not in the design. Objects: {string.Join(", ", model.Blueprint.Objects.Select(o => o.Name))}.");
                continue;
            }
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var key = PocSpecModel.KeyField(obj);
            for (var i = 0; i < records.Count; i++)
            {
                var where = $"data.{obj.Name}[{i}]";
                var record = records[i];
                foreach (var name in record.Keys)
                    if (PocSpecModel.Field(obj, name) == null)
                        errors.Add($"{where}: field '{name}' is not a field of {obj.Name}. Fields: {string.Join(", ", obj.Fields.Select(f => f.Name))}.");

                foreach (var field in obj.Fields)
                {
                    var raw = PocSpecModel.Raw(record, field.Name);
                    if (raw.Length == 0)
                    {
                        if (field.Required && !field.System && field.Formula.Trim().Length == 0)
                            warnings.Add($"{where}: required field '{field.Name}' has no value.");
                        continue;
                    }
                    CheckValue(model, spec, obj, field, raw, where, errors, warnings);
                }

                if (key != null)
                {
                    var keyValue = PocSpecModel.Raw(record, key.Name);
                    if (keyValue.Length > 0 && !keys.Add(keyValue))
                        errors.Add($"{where}: {key.Name} '{keyValue}' is used by two records.");
                }
            }
        }
    }

    private static void CheckValue(
        PocSpecModel model, PocScreenSpec spec, UxObject obj, UxField field, string raw, string where,
        List<string> errors, List<string> warnings)
    {
        switch (field.Type)
        {
            case UxFieldType.Number:
            case UxFieldType.Money:
                var number = PocSpecModel.Number(raw);
                if (number == null)
                    errors.Add($"{where}: '{field.Name}' must be a number, got '{raw}'.");
                else if ((field.Min != null && number < field.Min) || (field.Max != null && number > field.Max))
                    warnings.Add($"{where}: '{field.Name}' = {raw} is outside the allowed range.");
                break;
            case UxFieldType.Date:
                if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    errors.Add($"{where}: '{field.Name}' must be a date written yyyy-MM-dd, got '{raw}'.");
                break;
            case UxFieldType.DateTime:
                if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    errors.Add($"{where}: '{field.Name}' must be a date-time written yyyy-MM-ddTHH:mm, got '{raw}'.");
                break;
            case UxFieldType.Enum:
                var options = field.Options.Count > 0 ? field.Options : (PocSpecModel.StatusField(obj) == field ? obj.States : field.Options);
                if (options.Count > 0 && !options.Any(o => PocSpecModel.SameName(o, raw)))
                    errors.Add($"{where}: '{field.Name}' = '{raw}' is not one of: {string.Join(", ", options)}.");
                break;
            case UxFieldType.Bool:
                if (!bool.TryParse(raw, out _) && raw is not ("Yes" or "No"))
                    errors.Add($"{where}: '{field.Name}' must be true or false, got '{raw}'.");
                break;
            case UxFieldType.Reference:
                var target = model.Object(field.Reference);
                if (target == null) break;
                var label = PocSpecModel.TitleField(target);
                var key = PocSpecModel.KeyField(target);
                var known = spec.Data.Where(d => PocSpecModel.SameName(d.Key, target.Name)).SelectMany(d => d.Value)
                    .SelectMany(r => new[] { label != null ? PocSpecModel.Raw(r, label.Name) : "", key != null ? PocSpecModel.Raw(r, key.Name) : "" })
                    .Where(v => v.Length > 0).ToList();
                if (known.Count > 0 && !known.Any(v => PocSpecModel.SameName(v, raw)))
                    warnings.Add($"{where}: '{field.Name}' = '{raw}' matches no {target.Name} in data.");
                break;
            case UxFieldType.Text:
            case UxFieldType.LongText:
                if (field.MaxLength is > 0 && raw.Length > field.MaxLength)
                    warnings.Add($"{where}: '{field.Name}' is longer than {field.MaxLength} characters.");
                break;
        }
    }

    // ---------------------------------------------------------------- khối

    private static void ValidateBlocks(
        PocSpecModel model, PocScreenSpec spec, UxScreen screen, List<PocBlock> blocks,
        List<string> errors, List<string> warnings)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Khối không id vẫn dựng được (renderer đặt id theo loại + thứ tự) nhưng id đó trôi khi thêm/bớt khối —
        // ghi chú review và đặc tả bàn giao neo vào id, nên nhắc đặt id cố định.
        var unnamed = blocks.Count(b => PocBlockType.All.Contains(b.Type) && b.Id.Trim().Length == 0);
        if (unnamed > 0)
            warnings.Add($"Screen '{screen.Name}': {unnamed} block(s) have no 'id'. Give every block a short stable id (e.g. \"requests\", \"summary\"): review notes and the hand-off spec anchor to it.");
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var where = $"screen '{screen.Name}' block {i + 1}{(block.Id.Length > 0 ? $" ('{block.Id}')" : string.Empty)}";
            if (!PocBlockType.All.Contains(block.Type))
            {
                errors.Add($"{where}: type '{block.Type}' is unknown. Types: {string.Join(", ", PocBlockType.All)}.");
                continue;
            }
            if (block.Id.Trim().Length > 0 && !ids.Add(PocSpecModel.Slug(block.Id)))
                errors.Add($"{where}: id '{block.Id}' is used twice on this screen.");

            UxObject? obj = null;
            if (block.Object.Trim().Length > 0)
            {
                obj = model.Object(block.Object);
                if (obj == null)
                    errors.Add($"{where}: object '{block.Object}' is not in the design.");
            }
            else if (PocBlockType.ObjectBound.Contains(block.Type))
            {
                obj = model.Object(screen.Object);
                if (obj == null)
                    errors.Add($"{where}: a {block.Type} block needs an 'object' (this screen has none).");
            }

            if (obj != null)
            {
                CheckFields(obj, block.Columns, where, "columns", errors);
                CheckFields(obj, block.Fields, where, "fields", errors);
                CheckFields(obj, block.Filters, where, "filters", errors);
                foreach (var group in block.Groups.Concat(block.Steps))
                    CheckFields(obj, group.Fields, where, $"group '{group.Title}'", errors);
                if (PocBlockType.ObjectBound.Contains(block.Type) && !HasData(spec, obj))
                    warnings.Add($"{where}: {obj.Name} has no records in data, so the block shows an empty state.");
            }

            switch (block.Type)
            {
                case PocBlockType.Kpis:
                    if (block.Items.Count == 0)
                        errors.Add($"{where}: a kpis block needs 'items'.");
                    foreach (var kpi in block.Items)
                        CheckMetric(model, kpi.Object, kpi.Where.Keys, kpi.Aggregate, kpi.Field, $"{where} kpi '{kpi.Label}'", errors);
                    break;
                case PocBlockType.Chart:
                    var chartObj = obj ?? model.Object(screen.Object);
                    if (chartObj == null)
                        errors.Add($"{where}: a chart needs an 'object'.");
                    else
                    {
                        if (PocSpecModel.Field(chartObj, block.GroupBy) == null)
                            errors.Add($"{where}: groupBy '{block.GroupBy}' is not a field of {chartObj.Name}.");
                        CheckMetric(model, chartObj.Name, Array.Empty<string>(), block.Aggregate, block.Field, where, errors);
                    }
                    break;
                case PocBlockType.Tabs:
                    foreach (var name in block.Objects.Where(n => model.Object(n) == null))
                        errors.Add($"{where}: tab object '{name}' is not in the design.");
                    break;
                case PocBlockType.Alert:
                    if (block.Text.Trim().Length == 0)
                        errors.Add($"{where}: an alert needs 'text'.");
                    break;
                case PocBlockType.Custom:
                    if (block.Reason.Trim().Length == 0)
                        errors.Add($"{where}: a custom block needs a 'reason' — why no standard block fits.");
                    if (block.Html.Trim().Length == 0)
                        errors.Add($"{where}: a custom block needs 'html'.");
                    break;
            }

            if (block.Task.Trim().Length > 0
                && !screen.Actions.Any(a => PocSpecModel.SameName(a.Task, block.Task) && a.Placement == UxPlacement.Section))
                warnings.Add($"{where}: task '{block.Task}' is not a section action of this screen.");
        }
    }

    private static void CheckFields(UxObject obj, IEnumerable<string> names, string where, string what, List<string> errors)
    {
        foreach (var name in names.Where(n => PocSpecModel.Field(obj, n) == null))
            errors.Add($"{where}: {what} '{name}' is not a field of {obj.Name}. Fields: {string.Join(", ", obj.Fields.Select(f => f.Name))}.");
    }

    private static void CheckMetric(
        PocSpecModel model, string objectName, IEnumerable<string> whereFields, string aggregate, string field, string where, List<string> errors)
    {
        var obj = model.Object(objectName);
        if (obj == null)
        {
            errors.Add($"{where}: object '{objectName}' is not in the design.");
            return;
        }
        foreach (var name in whereFields.Where(n => PocSpecModel.Field(obj, n) == null))
            errors.Add($"{where}: filter field '{name}' is not a field of {obj.Name}.");
        var mode = aggregate.Trim().ToLowerInvariant();
        if (mode.Length > 0 && mode is not ("count" or "sum" or "avg"))
            errors.Add($"{where}: aggregate must be count, sum or avg.");
        if (mode is "sum" or "avg" && PocSpecModel.Field(obj, field) is not { Type: UxFieldType.Number or UxFieldType.Money })
            errors.Add($"{where}: {mode} needs a number or money 'field' of {obj.Name}.");
    }

    // ---------------------------------------------------------------- phủ thiết kế

    private static void ValidateCoverage(PocSpecModel model, PocScreenSpec spec, List<string> warnings)
    {
        foreach (var screen in model.Blueprint.Screens)
        {
            foreach (var action in screen.Actions.Where(a => !string.IsNullOrWhiteSpace(a.WhenState)))
            {
                var task = model.Task(action.Task);
                var obj = model.Object(task?.Object) ?? model.Object(screen.Object);
                if (obj == null) continue;
                var status = PocSpecModel.StatusField(obj);
                if (status == null || !HasData(spec, obj)) continue;
                var any = spec.Data.Where(d => PocSpecModel.SameName(d.Key, obj.Name)).SelectMany(d => d.Value)
                    .Any(r => PocSpecModel.SameName(PocSpecModel.Raw(r, status.Name), action.WhenState));
                if (!any)
                    warnings.Add($"No {obj.Name} in data is '{action.WhenState}', so '{action.Label}' on '{screen.Name}' never shows. Add a record in that status.");
            }
        }
        foreach (var obj in model.Blueprint.Objects.Where(o => !HasData(spec, o)
                     && model.Blueprint.Screens.Any(s => PocSpecModel.SameName(s.Object, o.Name))))
            warnings.Add($"{obj.Name} has no records in data. Give it 5–8 realistic records.");
    }

    private static bool HasData(PocScreenSpec spec, UxObject obj) =>
        spec.Data.Any(d => PocSpecModel.SameName(d.Key, obj.Name) && d.Value.Count > 0);
}
