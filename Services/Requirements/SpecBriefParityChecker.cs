using ICOGenerator.Localization;
using System.Text;
using System.Text.RegularExpressions;
using ICOGenerator.Services.Artifacts;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Đối chiếu deterministic giữa Product Brief đã duyệt và AI Design Spec vừa sinh. Prompt yêu cầu spec
/// "mô tả CÙNG MỘT sản phẩm" với Brief nhưng không gì kiểm chứng, trong khi spec là ĐẦU VÀO DUY NHẤT của
/// bước dựng POC: thứ gì rơi rụng ở biên này thì POC thiếu luôn, và mọi cổng phía sau đều mù vì chúng chỉ
/// so POC với spec. Hai tầng được soát, theo đúng thứ tự "mất mát đắt dần":
/// <list type="number">
///   <item><b>Màn hình</b> — "## Các màn hình chính" của Brief ↔ "§ 6. Screens To Generate".</item>
///   <item><b>Quy tắc nghiệp vụ</b> — "## Quy tắc cần nhớ" của Brief ↔ "§ 8. Business Rules". Rule mới
///   là thứ POC phải CHẠY được; một rule rơi rụng cho ra bản demo bấm được nhưng sai nghiệp vụ.</item>
/// </list>
/// Phát hiện lệch thì caller cho BA sửa lại MỘT vòng (xem <see cref="RequirementDocsService"/>).
/// Fail-open từng tầng: mục nào Brief/spec không có thì tầng đó im lặng, không chặn pipeline.
/// </summary>
public static partial class SpecBriefParityChecker
{
    private const int MaxScreens = 30;
    private const int MaxRules = 40;

    /// <summary>
    /// Trả về báo cáo lệch (để nối vào prompt vòng sửa) hoặc <c>null</c> khi không phát hiện lệch /
    /// không đủ dữ liệu để so (Brief thiếu mục tương ứng, spec không parse được).
    /// </summary>
    /// <param name="screens">
    /// <c>false</c> khi dự án có bản thiết kế UX: mục "Các màn hình chính" của Brief khi đó LÀ các màn của bản
    /// thiết kế, nên tầng màn hình trùng việc với <see cref="CheckBlueprint"/> — tệ hơn, Brief kể tên lệch một chút
    /// là tầng này dặn "thêm heading `### 6.n`", tức thêm một màn ngoài bản thiết kế mà CheckBlueprint cấm.
    /// </param>
    public static string? Check(string? productBrief, string? aiDesignSpec, bool screens = true)
    {
        var spec = PocSpec.Parse(aiDesignSpec);

        // Spec không parse được MỤC NÀO (bản viết trước khi prompt pin định dạng, hoặc lượt sinh hỏng):
        // không có gì để so, và nếu cứ so thì mọi tầng đều báo "rơi rụng hết" — một báo cáo vô dụng đẩy
        // BA vào vòng sửa mù. Fail-open như trước.
        if (spec.Screens.Count == 0 && spec.Rules.Count == 0)
            return null;

        var sb = new StringBuilder();
        if (screens)
            AppendScreenGap(sb, productBrief, spec);
        AppendRuleGap(sb, productBrief, RuleBlocks(aiDesignSpec));

        return sb.Length == 0 ? null : sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Mỗi rule của <c>## 8. Business Rules</c> là MỘT khối: dòng <c>- BR-n: …</c> cột 0 cộng mọi dòng thụt lề
    /// bên dưới, nối thành một chuỗi. So Brief với cả khối chứ không chỉ dòng đầu: spec hay viết luật ở dòng chính
    /// rồi tách chi tiết xuống dòng thụt lề ("thiếu chữ ký bắt buộc thì không Active" nằm dưới BR-10), và so mỗi
    /// dòng đầu thì quy tắc Brief bị báo "rơi rụng" oan — vòng sửa sau đó viết lại nó thành một BR trùng ở cuối mục
    /// (ca PTW: BR-32…BR-45 chép lại BR-3…BR-28).
    /// </summary>
    internal static IReadOnlyList<string> RuleBlocks(string? aiDesignSpec)
    {
        var blocks = new List<string>();
        if (string.IsNullOrWhiteSpace(aiDesignSpec))
            return blocks;

        StringBuilder? current = null;
        var inRules = false;
        foreach (var raw in aiDesignSpec.Replace("\r\n", "\n").Split('\n'))
        {
            var heading = Level2HeadingRegex().Match(raw.Trim());
            if (heading.Success && !raw.TrimStart().StartsWith("###", StringComparison.Ordinal))
            {
                Flush();
                inRules = IsRulesHeading(heading.Groups[1].Value);
                continue;
            }
            if (!inRules || raw.Trim().Length == 0)
                continue;

            var top = BulletRegex().Match(raw);
            if (top.Success)
            {
                Flush();
                current = new StringBuilder(top.Groups[1].Value.Replace("**", string.Empty).Trim());
            }
            else if (current != null && char.IsWhiteSpace(raw[0]))
            {
                current.Append(' ').Append(raw.Trim().TrimStart('-', '*', '+').Trim());
            }
        }
        Flush();
        return blocks;

        void Flush()
        {
            if (current != null && current.Length > 0)
                blocks.Add(current.ToString());
            current = null;
        }
    }

    // "## 8. Business Rules" — theo số mục do khung spec ghim, hoặc theo chữ (spec cũ / đánh số lệch).
    private static bool IsRulesHeading(string heading)
    {
        var text = heading.Trim();
        return SectionEightRegex().IsMatch(text)
               || text.Contains("business rule", StringComparison.OrdinalIgnoreCase)
               || HasCue(text, "Cues.Heading.Rules");
    }

    /// <summary>
    /// Đối chiếu Spec với BẢN THIẾT KẾ UX: mọi màn hình của bản thiết kế phải có heading ở
    /// <c>## 6. Screens To Generate</c>, và spec không được thêm màn ngoài bản thiết kế (mỗi màn thừa là một
    /// trang POC không ai thiết kế, không có dòng phân quyền nào). Null khi khớp, chưa có bản thiết kế, hoặc spec
    /// không parse được mục màn hình nào.
    /// </summary>
    public static string? CheckBlueprint(string? blueprintJson, string? aiDesignSpec)
    {
        var designed = UxBlueprintBuilder.ScreenNames(blueprintJson);
        var spec = PocSpec.Parse(aiDesignSpec);
        if (designed.Count == 0 || spec.Screens.Count == 0)
            return null;

        var missing = designed.Where(d => !spec.Screens.Any(s => PocSpec.Matches(d, s))).ToList();
        var extra = spec.Screens.Where(s => !designed.Any(d => PocSpec.Matches(d, s))).ToList();
        if (missing.Count == 0 && extra.Count == 0)
            return null;

        var sb = new StringBuilder();
        if (missing.Count > 0)
        {
            sb.AppendLine("MÀN HÌNH CỦA BẢN THIẾT KẾ UX bị thiếu ở \"## 6. Screens To Generate\":");
            foreach (var screen in missing)
                sb.AppendLine($"- {screen}");
            sb.AppendLine("Bổ sung cho MỖI màn trên một heading `### 6.n. <Tên màn hình>` (chép đúng tên), mô tả theo đúng dạng màn và các hành động của bản thiết kế.");
        }
        if (extra.Count > 0)
        {
            sb.AppendLine("MÀN HÌNH NGOÀI BẢN THIẾT KẾ UX có ở \"## 6. Screens To Generate\":");
            foreach (var screen in extra)
                sb.AppendLine($"- {screen}");
            sb.AppendLine("Bỏ các heading này: nội dung của chúng (nếu có) thuộc về màn hình của bản thiết kế đang đặt tác vụ tương ứng — thường là một modal hoặc một khối trên màn đó.");
        }
        return sb.ToString().TrimEnd();
    }

    // Tầng 1 — màn hình. So khớp fuzzy dùng chung PocSpec.Matches với audit POC, để "màn hình đã có" ở
    // đây và "màn hình đã phủ" lúc audit không bao giờ hiểu khác nhau.
    private static void AppendScreenGap(StringBuilder sb, string? productBrief, PocSpec spec)
    {
        var briefScreens = ParseBriefScreens(productBrief);
        if (briefScreens.Count == 0 || spec.Screens.Count == 0)
            return;

        var missing = briefScreens
            .Where(b => !spec.Screens.Any(s => PocSpec.Matches(b, s)))
            .ToList();
        if (missing.Count == 0)
            return;

        sb.AppendLine("MÀN HÌNH RƠI RỤNG — các màn hình sau có trong mục \"Các màn hình chính\" của Product Brief nhưng KHÔNG có heading tương ứng trong \"## 6. Screens To Generate\" của AI Design Spec:");
        foreach (var screen in missing)
            sb.AppendLine($"- {screen}");
        sb.AppendLine("Bổ sung cho MỖI màn hình trên một heading `### 6.n. <Tên màn hình>` kèm đầy đủ chi tiết (route, mục đích, thành phần, field, nút, validation).");
        sb.AppendLine();
    }

    // Tầng 2 — quy tắc nghiệp vụ. Rule là CÂU chứ không phải nhãn ngắn nên không so bằng nhau được:
    // spec diễn đạt lại cùng một quy tắc bằng từ ngữ kỹ thuật hơn là chuyện bình thường và không phải
    // lỗi. Dùng TextSimilarity (đủ tỷ lệ từ chung là coi như đã có) để chỉ báo thứ THẬT SỰ biến mất.
    private static void AppendRuleGap(StringBuilder sb, string? productBrief, IReadOnlyList<string> specRules)
    {
        var briefRules = ParseBriefRules(productBrief);
        if (briefRules.Count == 0 || specRules.Count == 0)
            return;

        var missing = briefRules
            .Where(b => !specRules.Any(s => TextSimilarity.Matches(b, s)))
            .ToList();
        if (missing.Count == 0)
            return;

        sb.AppendLine("QUY TẮC NGHIỆP VỤ RƠI RỤNG — máy không tìm thấy BR nào trong \"## 8. Business Rules\" của AI Design Spec dùng cùng từ ngữ với các quy tắc sau của mục \"Quy tắc cần nhớ\" (Product Brief). Đây là thứ POC phải demo được thành hành vi thật (tính toán, chặn khi không hợp lệ, đổi trạng thái):");
        foreach (var rule in missing)
            sb.AppendLine($"- {rule}");
        sb.AppendLine("Máy so theo TỪ NGỮ nên hay báo oan quy tắc đã có nhưng viết bằng tên tiếng Anh/kỹ thuật. Với MỖI quy tắc trên: nếu một BR đã nói cùng nội dung (kể cả chỉ một phần) thì KHÔNG viết BR mới — gắn phần còn thiếu vào ĐÚNG BR đó (section = `BR-n`), một dòng nhắc lại ý của Brief bằng từ ngữ của Brief; CHỈ khi không BR nào nói tới mới thêm một bullet `- BR-n: <phát biểu rule>` ở mục \"## 8. Business Rules\". Hai BR nói cùng một luật là hai nguồn sự thật — Developer không biết theo bản nào khi chúng lệch nhau.");
        sb.AppendLine();
    }

    /// <summary>
    /// Tên các màn hình trong mục "## Các màn hình chính" của Product Brief: mỗi bullet một màn hình,
    /// tên là phần trước dấu ':' / '—' / '–' (phần sau là mô tả).
    /// </summary>
    public static IReadOnlyList<string> ParseBriefScreens(string? productBrief) =>
        ParseBriefSection(
            productBrief,
            heading => heading.Contains("screen", StringComparison.OrdinalIgnoreCase)
                       || HasCue(heading, "Cues.Heading.Screens"),
            TakeNameBeforeSeparator,
            MaxScreens);

    /// <summary>
    /// Các quy tắc trong mục "## Quy tắc cần nhớ" của Product Brief — giữ NGUYÊN cả câu (khác màn hình:
    /// một quy tắc là phát biểu, cắt ở dấu ':' sẽ mất đúng phần mang nội dung).
    /// </summary>
    public static IReadOnlyList<string> ParseBriefRules(string? productBrief) =>
        ParseBriefSection(
            productBrief,
            heading => heading.Contains("rule", StringComparison.OrdinalIgnoreCase)
                       || HasCue(heading, "Cues.Heading.Rules"),
            text => text,
            MaxRules);

    // Tiêu đề tiếng Anh do prompt ghim; cụm của từng ngôn ngữ nằm ở resource `Cues.Heading.*` — cùng bộ
    // PocSpec dùng để đọc AI Design Spec.
    private static bool HasCue(string heading, string key)
        => LocList.All(key).Any(cue => heading.Contains(cue, StringComparison.OrdinalIgnoreCase));

    // Bullet cấp 0 của MỘT mục "## …" chọn theo vị từ tiêu đề, đã bỏ nhấn mạnh markdown và trùng lặp.
    private static IReadOnlyList<string> ParseBriefSection(
        string? productBrief,
        Func<string, bool> isWantedHeading,
        Func<string, string> transform,
        int cap)
    {
        if (string.IsNullOrWhiteSpace(productBrief))
            return Array.Empty<string>();

        var items = new List<string>();
        var inSection = false;

        foreach (var raw in productBrief.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();

            var heading = Level2HeadingRegex().Match(line);
            if (heading.Success)
            {
                inSection = isWantedHeading(heading.Groups[1].Value);
                continue;
            }

            if (!inSection)
                continue;

            var bullet = BulletRegex().Match(line);
            if (!bullet.Success)
                continue;

            var value = transform(bullet.Groups[1].Value.Replace("**", string.Empty).Trim()).Trim();
            if (value.Length > 0 && !items.Any(x => PocSpec.Key(x) == PocSpec.Key(value)))
                items.Add(value);

            if (items.Count >= cap)
                break;
        }

        return items;
    }

    private static string TakeNameBeforeSeparator(string text)
    {
        var sep = text.IndexOfAny([':', '—', '–']);
        return sep > 0 ? text[..sep].Trim() : text;
    }

    [GeneratedRegex(@"^##(?!#)\s*(.+)$")]
    private static partial Regex Level2HeadingRegex();

    [GeneratedRegex(@"^[-*+]\s+(.+)$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^8\b\.?")]
    private static partial Regex SectionEightRegex();
}
