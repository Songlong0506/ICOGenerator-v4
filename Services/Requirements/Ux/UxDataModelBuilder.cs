using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Common.TextClip;
using static ICOGenerator.Services.Requirements.RequirementText;

namespace ICOGenerator.Services.Requirements.Ux;

/// <summary>
/// Chốt chặn TẤT ĐỊNH của các trường dữ liệu (<see cref="UxObject.Fields"/>) — mọi đường ghi trường đi qua đây:
/// lượt mô hình dữ liệu (<see cref="Merge"/>) và bảng dữ liệu người dùng sửa (<see cref="Sanitize"/>).
///
/// <para><b>Ba luật, mỗi luật chặn một kiểu hỏng:</b></para>
/// <list type="bullet">
///   <item><b>Kiểu chuẩn hoá về một bộ cố định</b> (<see cref="UxFieldType"/>), ràng buộc không hợp kiểu bị bỏ: độ
///   dài chỉ cho chữ, khoảng giá trị chỉ cho số, lựa chọn chỉ cho enum. Spec và POC đọc thẳng các ô này — một
///   "maxLength" trên ô ngày là một dòng spec sai.</item>
///   <item><b>Trường người dùng đã sửa không bao giờ bị viết đè</b>, và một trường chỉ mất đi khi model KHAI là bỏ
///   (<see cref="UxObjectFieldsDraft.Removed"/>) hoặc người dùng xoá — "model quên nêu" không phải "đã bỏ".</item>
///   <item><b>Số ô nhập là con số tính ra</b> (<see cref="InputCount"/>), không phải ước lượng: luật modal-hay-trang
///   của <see cref="UxBlueprintLint"/> đứng trên nó.</item>
/// </list>
/// </summary>
public static partial class UxDataModelBuilder
{
    public const int MaxFields = 40;
    public const int MaxOptions = 30;
    public const int MaxNameChars = 60;
    public const int MaxFormatChars = 80;
    public const int MaxFormulaChars = 200;
    public const int MaxErrorChars = 160;
    public const int MaxTextLength = 100_000;

    /// <summary>Tên kiểu model hay viết lệch → kiểu chuẩn. Không nhận ra ⇒ <see cref="UxFieldType.Text"/>.</summary>
    private static readonly Dictionary<string, string> TypeAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["string"] = UxFieldType.Text, ["short text"] = UxFieldType.Text, ["email"] = UxFieldType.Text,
        ["phone"] = UxFieldType.Text, ["code"] = UxFieldType.Text,
        ["textarea"] = UxFieldType.LongText, ["long text"] = UxFieldType.LongText, ["long_text"] = UxFieldType.LongText,
        ["multiline"] = UxFieldType.LongText, ["richtext"] = UxFieldType.LongText, ["rich text"] = UxFieldType.LongText,
        ["int"] = UxFieldType.Number, ["integer"] = UxFieldType.Number, ["decimal"] = UxFieldType.Number,
        ["float"] = UxFieldType.Number, ["double"] = UxFieldType.Number, ["percent"] = UxFieldType.Number,
        ["percentage"] = UxFieldType.Number, ["quantity"] = UxFieldType.Number,
        ["currency"] = UxFieldType.Money, ["amount"] = UxFieldType.Money, ["price"] = UxFieldType.Money,
        ["timestamp"] = UxFieldType.DateTime, ["date time"] = UxFieldType.DateTime, ["date_time"] = UxFieldType.DateTime,
        ["select"] = UxFieldType.Enum, ["dropdown"] = UxFieldType.Enum, ["choice"] = UxFieldType.Enum,
        ["radio"] = UxFieldType.Enum, ["status"] = UxFieldType.Enum, ["option"] = UxFieldType.Enum,
        ["lookup"] = UxFieldType.Reference, ["relation"] = UxFieldType.Reference, ["foreign key"] = UxFieldType.Reference,
        ["ref"] = UxFieldType.Reference,
        ["person"] = UxFieldType.User, ["employee"] = UxFieldType.User, ["people"] = UxFieldType.User,
        ["attachment"] = UxFieldType.File, ["image"] = UxFieldType.File, ["upload"] = UxFieldType.File,
        ["document"] = UxFieldType.File, ["photo"] = UxFieldType.File,
        ["boolean"] = UxFieldType.Bool, ["checkbox"] = UxFieldType.Bool, ["yes/no"] = UxFieldType.Bool,
        ["toggle"] = UxFieldType.Bool, ["switch"] = UxFieldType.Bool
    };

    public static string NormalizeType(string? raw)
    {
        var key = (raw ?? string.Empty).Trim();
        if (UxFieldType.All.Contains(key.ToLowerInvariant()))
            return key.ToLowerInvariant();
        return TypeAliases.TryGetValue(key, out var mapped) ? mapped : UxFieldType.Text;
    }

    public static bool IsComputed(UxFieldDraft field) => !string.IsNullOrWhiteSpace(field.Formula);

    /// <summary>Ô người dùng NHẬP TAY trên form: không phải trường hệ thống, không phải trường tính ra.</summary>
    public static bool IsInput(UxFieldDraft field) => !field.System && !IsComputed(field);

    public static int InputCount(UxObject obj) => obj.Fields.Count(IsInput);

    /// <summary>Đặt lại <see cref="UxObject.FieldCount"/> cho mọi đối tượng ĐÃ có trường.</summary>
    public static void ApplyCounts(IEnumerable<UxObject> objects)
    {
        foreach (var obj in objects.Where(o => o.Fields.Count > 0))
            obj.FieldCount = InputCount(obj);
    }

    /// <summary>
    /// Hai số ô nhập nằm hai bên một ngưỡng của pattern library (modal ↔ trang riêng, danh mục đơn giản ↔ màn
    /// riêng) ⇒ cùng một đối tượng mà dạng form/màn phải khác.
    /// </summary>
    public static bool CrossesLayoutLimit(int from, int to)
        => from > UxBlueprintLint.ModalFieldLimit != to > UxBlueprintLint.ModalFieldLimit
           || from > UxBlueprintLint.SimpleCatalogFieldLimit != to > UxBlueprintLint.SimpleCatalogFieldLimit;

    /// <summary>
    /// Số ô nhập hiện tại đã vượt một ngưỡng so với lúc màn được xếp (<see cref="UxObject.DesignedFieldCount"/>) —
    /// thường do người dùng sửa bảng dữ liệu. Chưa biết lúc xếp (<c>0</c>) thì không kết luận.
    /// </summary>
    public static bool LayoutShifted(UxObject obj)
        => obj.DesignedFieldCount > 0 && CrossesLayoutLimit(obj.DesignedFieldCount, obj.FieldCount);

    /// <summary>Ghi lại số ô nhập mà màn vừa được xếp theo — gọi khi lượt thiết kế ghi bản thiết kế.</summary>
    public static void MarkLaidOut(IEnumerable<UxObject> objects)
    {
        foreach (var obj in objects)
            obj.DesignedFieldCount = obj.FieldCount;
    }

    public static List<UxField> Clone(IEnumerable<UxField>? fields)
        => (fields ?? Enumerable.Empty<UxField>()).Select(f => new UxField
        {
            Name = f.Name,
            Type = f.Type,
            Required = f.Required,
            Unique = f.Unique,
            MaxLength = f.MaxLength,
            Min = f.Min,
            Max = f.Max,
            Format = f.Format,
            Options = f.Options.ToList(),
            Reference = f.Reference,
            Formula = f.Formula,
            ErrorMessage = f.ErrorMessage,
            System = f.System,
            EditedByUser = f.EditedByUser
        }).ToList();

    /// <summary>
    /// Chuẩn hoá MỘT trường. Null khi không có tên. <paramref name="objects"/> để chép đúng tên đối tượng mà
    /// một trường tham chiếu trỏ tới (chữ của bản thiết kế, không chữ model gõ lại).
    /// </summary>
    public static UxField? Clean(UxFieldDraft? raw, IReadOnlyList<UxObjectDraft> objects)
    {
        var name = CleanName(raw?.Name, MaxNameChars);
        if (name.Length == 0)
            return null;

        var type = NormalizeType(raw!.Type);
        var field = new UxField
        {
            Name = name,
            Type = type,
            Unique = raw.Unique,
            Format = Clip(OneLine(raw.Format), MaxFormatChars).Trim(),
            Formula = Clip(OneLine(raw.Formula), MaxFormulaChars).Trim(),
            ErrorMessage = Clip(OneLine(raw.ErrorMessage), MaxErrorChars).Trim(),
            System = raw.System
        };
        field.Required = raw.Required && IsInput(field);

        if (UxFieldType.Textual.Contains(type) && raw.MaxLength is > 0)
            field.MaxLength = Math.Min(raw.MaxLength.Value, MaxTextLength);

        if (UxFieldType.Numeric.Contains(type))
        {
            field.Min = raw.Min;
            field.Max = raw.Max;
        }

        if (type == UxFieldType.Enum)
            field.Options = CleanList(raw.Options, MaxOptions, MaxNameChars);

        if (type == UxFieldType.Reference)
        {
            var target = CleanName(raw.Reference, MaxNameChars);
            var known = objects.FirstOrDefault(o => Normalize(o.Name) == Normalize(target));
            field.Reference = known?.Name ?? target;
        }

        return field;
    }

    /// <summary>
    /// Danh sách trường người dùng gửi từ bảng dữ liệu: chuẩn hoá từng trường, bỏ trường trùng tên (giữ cái đầu),
    /// cắt ở <see cref="MaxFields"/>. Không đặt <see cref="UxField.EditedByUser"/> — caller quyết trường nào là sửa.
    /// </summary>
    public static List<UxField> Sanitize(IEnumerable<UxFieldDraft>? fields, IReadOnlyList<UxObjectDraft> objects)
    {
        var result = new List<UxField>();
        foreach (var raw in fields ?? Enumerable.Empty<UxFieldDraft>())
        {
            var field = Clean(raw, objects);
            if (field == null || result.Any(f => Normalize(f.Name) == Normalize(field.Name)))
                continue;
            if (result.Count >= MaxFields)
                break;
            result.Add(field);
        }
        return result;
    }

    /// <summary>
    /// Gộp đề xuất của lượt mô hình dữ liệu vào <paramref name="objects"/> (sửa tại chỗ):
    /// <list type="bullet">
    ///   <item>Trường đề xuất cùng tên với trường đang có ⇒ thay tại CHỖ CŨ (giữ thứ tự form ổn định) — trừ trường
    ///   người dùng đã sửa, giữ nguyên.</item>
    ///   <item>Trường mới ⇒ nối vào cuối.</item>
    ///   <item>Trường đang có mà đề xuất không nêu ⇒ giữ; chỉ bỏ khi nằm trong <c>removed</c> và người dùng chưa sửa.</item>
    ///   <item>Trường người dùng đã xoá (<see cref="UxObject.RemovedFields"/>) ⇒ không thêm lại.</item>
    /// </list>
    /// Đề xuất cho một đối tượng không có thật bị bỏ qua.
    /// </summary>
    public static void Merge(List<UxObject> objects, UxDataModelDraft? draft)
    {
        foreach (var obj in objects)
        {
            var entries = (draft?.Objects ?? new List<UxObjectFieldsDraft>())
                .Where(e => Normalize(e?.Object) == Normalize(obj.Name))
                .ToList();
            if (entries.Count == 0)
                continue;

            var removed = entries.SelectMany(e => e.Removed ?? new List<string>()).Select(Normalize).ToHashSet();
            var fields = obj.Fields
                .Where(f => f.EditedByUser || !removed.Contains(Normalize(f.Name)))
                .ToList();

            foreach (var raw in entries.SelectMany(e => e.Fields ?? new List<UxFieldDraft>()))
            {
                var field = Clean(raw, objects);
                if (field == null)
                    continue;
                var at = fields.FindIndex(f => Normalize(f.Name) == Normalize(field.Name));
                if (at >= 0)
                {
                    if (!fields[at].EditedByUser)
                        fields[at] = field;
                    continue;
                }
                // Người dùng đã xoá trường này ở bảng dữ liệu ⇒ không thêm lại.
                if (obj.RemovedFields.Any(r => Normalize(r) == Normalize(field.Name)))
                    continue;
                if (fields.Count < MaxFields)
                    fields.Add(field);
            }

            obj.Fields = fields;
        }
        ApplyCounts(objects);
    }

    /// <summary>
    /// Áp danh sách trường người dùng vừa lưu ở bảng dữ liệu (đã qua <see cref="Sanitize"/>) lên một đối tượng:
    /// <list type="bullet">
    ///   <item>Trường mới hoặc khác bản đang có ở bất kỳ ô nào ⇒ <see cref="UxField.EditedByUser"/>; trường giữ y
    ///   nguyên ⇒ giữ cờ cũ — mở bảng rồi lưu không biến mọi trường thành "người dùng sửa".</item>
    ///   <item>Trường đang có mà danh sách không còn ⇒ ghi vào <see cref="UxObject.RemovedFields"/>; tên được thêm
    ///   lại ⇒ rời danh sách đó.</item>
    ///   <item>Thứ tự trường = thứ tự người dùng gửi; số ô nhập tính lại.</item>
    /// </list>
    /// </summary>
    public static void ApplyUserEdit(UxObject obj, List<UxField> submitted)
    {
        foreach (var field in submitted)
        {
            var old = obj.Fields.FirstOrDefault(f => Normalize(f.Name) == Normalize(field.Name));
            field.EditedByUser = old == null || old.EditedByUser || !SameContent(old, field);
        }

        var kept = submitted.Select(f => Normalize(f.Name)).ToHashSet();
        var removed = obj.RemovedFields
            .Concat(obj.Fields.Where(f => !kept.Contains(Normalize(f.Name))).Select(f => f.Name))
            .Where(name => !kept.Contains(Normalize(name)))
            .DistinctBy(Normalize)
            .Take(MaxFields)
            .ToList();

        obj.Fields = submitted;
        obj.RemovedFields = removed;
        obj.FieldCount = InputCount(obj);
    }

    /// <summary>Hai trường giống nhau ở mọi ô người dùng nhìn thấy trên bảng dữ liệu.</summary>
    public static bool SameContent(UxFieldDraft a, UxFieldDraft b)
        => a.Name == b.Name
           && a.Type == b.Type
           && a.Required == b.Required
           && a.Unique == b.Unique
           && a.MaxLength == b.MaxLength
           && a.Min == b.Min
           && a.Max == b.Max
           && a.Format == b.Format
           && a.Options.SequenceEqual(b.Options)
           && a.Reference == b.Reference
           && a.Formula == b.Formula
           && a.ErrorMessage == b.ErrorMessage
           && a.System == b.System;

    /// <summary>
    /// Lưới an toàn sau vòng phản biện: vá TẤT ĐỊNH những lỗi <see cref="UxDataModelLint"/> còn sót để spec không
    /// bao giờ chở một trường hỏng — enum không đủ lựa chọn và tham chiếu tới đối tượng không có thật lùi về ô
    /// chữ, khoảng giá trị ngược được đảo, trường trùng tên bỏ bản sau. Trường người dùng đã sửa cũng được vá:
    /// bảng dữ liệu đã chặn lỗi khi lưu, nên tới đây chỉ có thể là một đối tượng bị đổi tên/bỏ sau đó.
    /// </summary>
    public static void Repair(List<UxObject> objects)
    {
        foreach (var obj in objects)
        {
            var seen = new HashSet<string>();
            var fields = new List<UxField>();
            foreach (var field in obj.Fields)
            {
                if (!seen.Add(Normalize(field.Name)))
                    continue;
                if (field.Type == UxFieldType.Enum && field.Options.Count < UxDataModelLint.MinEnumOptions)
                {
                    field.Type = UxFieldType.Text;
                    field.Options = new List<string>();
                }
                if (field.Type == UxFieldType.Reference && !UxDataModelLint.KnownObject(objects, field.Reference))
                {
                    field.Type = UxFieldType.Text;
                    field.Reference = string.Empty;
                }
                if (field.Min is { } min && field.Max is { } max && min > max)
                    (field.Min, field.Max) = (max, min);
                fields.Add(field);
            }
            obj.Fields = fields;
        }
        foreach (var obj in objects)
            EnsureIdentity(obj, objects);
        ApplyCounts(objects);
    }

    /// <summary>
    /// Đối tượng được đối tượng khác THAM CHIẾU tới mà không có trường nào định danh được một bản ghi (mã hệ thống có
    /// mẫu, trường tên kết thúc ID/Code/No, hay trường chữ một dòng đứng đầu như "Name") ⇒ thêm trường hệ thống
    /// "<c>&lt;Object&gt; No</c>" (duy nhất, mẫu mã tự sinh) ở đầu. Người dùng đã xoá trường đó thì thôi.
    ///
    /// <para>
    /// Ca gốc: E2E "Bosch Connect" — Post và Conversation không có mã, khoá của bản ghi rơi về trường đầu tiên là một
    /// lựa chọn ("Post Type" = Personal / Company News, "Conversation Type" = One-to-One). Bình luận, cảm xúc, tin nhắn
    /// trỏ tới "Company News" — bài nào? Agent POC còn thêm dấu cách vào cuối giá trị để né luật khoá không trùng, nên
    /// Messenger ra mỗi hội thoại một tin, cùng tên "One-to-One".
    /// </para>
    /// </summary>
    internal static void EnsureIdentity(UxObject obj, IReadOnlyList<UxObject> objects)
    {
        if (obj.Fields.Count == 0 || obj.Fields.Count >= MaxFields)
            return;
        var referenced = objects.Any(o => o != obj && o.Fields.Any(f => f.Type == UxFieldType.Reference && Normalize(f.Reference) == Normalize(obj.Name)));
        if (!referenced || Identified(obj))
            return;
        var name = obj.Name.Trim() + " No";
        if (obj.RemovedFields.Any(r => Normalize(r) == Normalize(name)) || obj.Fields.Any(f => Normalize(f.Name) == Normalize(name)))
            return;
        obj.Fields.Insert(0, new UxField { Name = name, Type = UxFieldType.Text, System = true, Unique = true, Format = CodePrefix(obj.Name) + "-####" });
    }

    private static bool Identified(UxObject obj) =>
        obj.Fields.Any(f => f.System && !string.IsNullOrWhiteSpace(f.Format) && f.Type == UxFieldType.Text
                            && !f.Name.Trim().Equals("Status", StringComparison.OrdinalIgnoreCase))
        || obj.Fields.Any(f => IdName().IsMatch(f.Name.Trim()))
        || obj.Fields[0].Type == UxFieldType.Text;

    [System.Text.RegularExpressions.GeneratedRegex(@"(\bID|\bCode|\bNo\.?|\bNumber|\bMã)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex IdName();

    /// <summary>Tiền tố mã: chữ đầu của từng từ ("Friend Request" ⇒ FR), một từ thì bốn chữ đầu ("Conversation" ⇒ CONV).</summary>
    internal static string CodePrefix(string objectName)
    {
        var words = objectName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray())).Where(w => w.Length > 0).ToList();
        if (words.Count == 0)
            return "REC";
        var prefix = words.Count == 1 ? words[0][..Math.Min(4, words[0].Length)] : string.Concat(words.Select(w => w[0]));
        return prefix.ToUpperInvariant();
    }

    private static string CleanName(string? raw, int max)
        => Clip(string.Join(' ', OneLine(raw).Split(' ', StringSplitOptions.RemoveEmptyEntries)), max).Trim();

    private static List<string> CleanList(IEnumerable<string>? values, int cap, int max)
    {
        var result = new List<string>();
        foreach (var raw in values ?? Enumerable.Empty<string>())
        {
            var value = CleanName(raw, max);
            if (value.Length == 0 || result.Any(x => Normalize(x) == Normalize(value)))
                continue;
            result.Add(value);
            if (result.Count >= cap)
                break;
        }
        return result;
    }
}
