using System.Text.RegularExpressions;
using ICOGenerator.Services.Artifacts;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Phần tất định của việc sinh §6 "Screens To Generate" theo NHIỀU lượt (xem
/// <see cref="RequirementDocsService.GenerateAiDesignSpecAsync"/>): chia màn của bản thiết kế UX thành nhóm,
/// đọc các khối <c>### &lt;Tên màn&gt;</c> mà mỗi lượt trả về, rồi đánh số <c>### 6.n.</c> và ghép vào §6 của bản
/// khung. Hàm thuần, không gọi model.
///
/// <para>
/// <b>Vì sao tách §6.</b> Endpoint model là một gateway ĐỆM toàn bộ câu trả lời (không byte nào về trước khi
/// xong, kể cả <c>ping</c> của SSE) và cắt kết nối ở ~8 phút. Thời gian nằm ở OUTPUT chứ không ở input: ca CMMS
/// thành công với prompt 158k token trong 501 s, còn hai dự án PTW prompt 16k–26k token đều chết ở ~490–515 s.
/// Trong spec CMMS (~75k ký tự), §6 một mình là 38,4k ký tự cho 12 màn — nên §6 được viết theo nhóm vài màn một
/// lượt, chạy song song, mỗi lượt xong trong vài phút.
/// </para>
///
/// <para>
/// Số thứ tự và tên trong heading là của CODE (theo thứ tự + đúng tên của bản thiết kế), không phải của model:
/// các lượt chạy song song không biết số của nhau, và <c>SpecBriefParityChecker.CheckBlueprint</c> so §6 với
/// đúng tên màn của bản thiết kế.
/// </para>
/// </summary>
public static partial class SpecScreenAssembler
{
    /// <summary>Số màn tối đa mỗi lượt — đủ nhỏ để một lượt xong xa dưới ngưỡng cắt của gateway.</summary>
    public const int MaxScreensPerBatch = 3;

    public const string ScreensHeading = "## 6. Screens To Generate";

    /// <summary>
    /// Chia <paramref name="screens"/> (đúng thứ tự) thành ít nhóm nhất có thể với mỗi nhóm ≤ <paramref name="maxPerBatch"/>,
    /// các nhóm đều nhau (10 màn ⇒ 3, 3, 2, 2 — không để một nhóm cuối lẻ loi một màn chờ cùng thời gian).
    /// </summary>
    public static List<List<string>> PlanBatches(IReadOnlyList<string> screens, int maxPerBatch = MaxScreensPerBatch)
    {
        var result = new List<List<string>>();
        if (screens.Count == 0)
            return result;

        var count = (screens.Count + maxPerBatch - 1) / maxPerBatch;
        var size = screens.Count / count;
        var extra = screens.Count % count;
        var index = 0;
        for (var b = 0; b < count; b++)
        {
            var take = size + (b < extra ? 1 : 0);
            result.Add(screens.Skip(index).Take(take).ToList());
            index += take;
        }
        return result;
    }

    /// <summary>
    /// Đọc các khối màn trong Markdown của một lượt: mỗi heading cấp 3 mở một khối, khớp với một màn của
    /// <paramref name="expected"/> (bỏ số thứ tự model lỡ ghi, so mờ như audit POC). Trả về tên ĐÚNG NHƯ bản thiết
    /// kế → thân khối (không kèm heading). Khối không khớp màn nào được giao bị bỏ — màn ngoài nhóm không được lọt
    /// vào spec qua đường này.
    /// </summary>
    public static Dictionary<string, string> ParseScreenBlocks(string? markdown, IReadOnlyList<string> expected)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Split('\n');

        string? current = null;
        var body = new List<string>();

        void Flush()
        {
            if (current != null && !found.ContainsKey(current))
                found[current] = string.Join("\n", body).Trim('\n', ' ');
            current = null;
            body.Clear();
        }

        foreach (var line in lines)
        {
            var heading = Level3Regex().Match(line);
            if (heading.Success)
            {
                Flush();
                var name = CleanName(heading.Groups[1].Value);
                current = expected.FirstOrDefault(e => !found.ContainsKey(e) && PocSpec.Key(e) == PocSpec.Key(name))
                          ?? expected.FirstOrDefault(e => !found.ContainsKey(e) && PocSpec.Matches(e, name));
                continue;
            }

            if (current == null || Level2Regex().IsMatch(line))
            {
                // Một heading mức 2 (model lỡ viết lại mục khác) kết thúc khối đang đọc.
                if (Level2Regex().IsMatch(line))
                    Flush();
                continue;
            }

            // Heading sâu hơn trong thân màn thành dòng in đậm: parser spec (PocSpec) đếm MỌI dòng "###…" ở §6
            // là một màn, nên "#### Bộ lọc" sẽ thành một màn ma.
            var deeper = DeeperHeadingRegex().Match(line);
            body.Add(deeper.Success ? $"**{deeper.Groups[1].Value.Trim()}**" : line.TrimEnd());
        }
        Flush();

        return found;
    }

    /// <summary>
    /// Thay trọn thân §6 của bản khung bằng các màn đã viết, đánh số <c>### 6.n.</c> theo thứ tự truyền vào. Bản
    /// khung không có §6 ⇒ chèn mục mới trước mục đầu tiên đứng sau nó (6b, 6c, 7…), không nữa thì cuối file.
    /// </summary>
    public static string Assemble(string? skeleton, IReadOnlyList<(string Name, string Body)> screens)
    {
        var lines = (skeleton ?? string.Empty).Replace("\r\n", "\n").TrimEnd().Split('\n').ToList();

        var section = new List<string>();
        var n = 0;
        foreach (var (name, body) in screens)
        {
            n++;
            section.Add($"### 6.{n}. {name}");
            if (!string.IsNullOrWhiteSpace(body))
                section.AddRange(body.Split('\n'));
            section.Add(string.Empty);
        }

        var start = lines.FindIndex(l => PermissionSpecSection.SectionNumber(l) == "6");
        if (start >= 0)
        {
            var end = NextLevel2(lines, start + 1);
            lines.RemoveRange(start + 1, end - start - 1);
            lines.InsertRange(start + 1, section);
        }
        else
        {
            var at = lines.FindIndex(l => PermissionSpecSection.SectionNumber(l) is { } number && IsAfterSix(number));
            if (at < 0) at = lines.Count;
            lines.InsertRange(at, new[] { ScreensHeading }.Concat(section));
        }

        return string.Join("\n", lines).TrimEnd() + "\n";
    }

    public const string AssumptionsHeading = "## 10. Assumptions";

    /// <summary>
    /// Nối các giả định mà lượt nhóm màn tự đưa vào cuối §10 — mỗi điều một bullet cột 0, bỏ điều đã có (so mờ như
    /// đối chiếu quy tắc: lượt nhóm màn hay nói lại một giả định của bản khung bằng chữ khác) và bỏ dòng
    /// <c>- Không có</c> khi có ít nhất một điều mới. Bản khung không có §10 ⇒ thêm mục ở cuối.
    /// </summary>
    public static string AppendAssumptions(string? spec, IEnumerable<string>? assumptions)
    {
        var content = spec ?? string.Empty;
        var lines = content.Replace("\r\n", "\n").TrimEnd().Split('\n').ToList();

        var start = lines.FindIndex(l => PermissionSpecSection.SectionNumber(l) == "10");
        var end = start >= 0 ? NextLevel2(lines, start + 1) : lines.Count;
        var known = start >= 0
            // "- Không có" không phải một giả định: để nó trong tập so trùng thì mọi câu có chữ "không" đều khớp.
            ? lines.Skip(start + 1).Take(end - start - 1).Where(IsTopBullet).Select(BulletText).Where(t => !IsNone(t)).ToList()
            : new List<string>();

        var added = new List<string>();
        foreach (var raw in assumptions ?? Enumerable.Empty<string>())
        {
            var text = BulletText(raw ?? string.Empty);
            if (text.Length == 0 || IsNone(text) || known.Concat(added).Any(k => TextSimilarity.Matches(k, text)))
                continue;
            added.Add(text);
        }
        if (added.Count == 0)
            return content;

        var bullets = added.Select(a => "- " + a).ToList();
        if (start < 0)
        {
            lines.Add(string.Empty);
            lines.Add(AssumptionsHeading);
            lines.AddRange(bullets);
            return string.Join("\n", lines).TrimEnd() + "\n";
        }

        // Dòng "- Không có" của bản khung không còn đúng khi đã có giả định.
        for (var i = end - 1; i > start; i--)
        {
            if (IsTopBullet(lines[i]) && IsNone(BulletText(lines[i])))
            {
                lines.RemoveAt(i);
                end--;
            }
        }

        var at = end;
        while (at > start + 1 && lines[at - 1].Trim().Length == 0)
            at--;
        lines.InsertRange(at, bullets);
        return string.Join("\n", lines).TrimEnd() + "\n";
    }

    private static bool IsTopBullet(string line) => line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal);

    private static string BulletText(string line) => line.Trim().TrimStart('-', '*', '+').Trim();

    private static bool IsNone(string text) => text.TrimEnd('.').Equals("Không có", StringComparison.OrdinalIgnoreCase);

    private static bool IsAfterSix(string number)
    {
        var digits = new string(number.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var major) && (major > 6 || (major == 6 && number.Length > 1));
    }

    private static int NextLevel2(List<string> lines, int from)
    {
        for (var i = from; i < lines.Count; i++)
        {
            if (Level2Regex().IsMatch(lines[i]))
                return i;
        }
        return lines.Count;
    }

    // "6.3. Permit List" → "Permit List"; bỏ nhấn mạnh Markdown.
    private static string CleanName(string raw)
        => NumberingRegex().Replace(raw.Replace("*", string.Empty).Replace("`", string.Empty).Trim(), string.Empty).Trim();

    [GeneratedRegex(@"^\s{0,3}###\s+(?!#)(.+?)\s*$")]
    private static partial Regex Level3Regex();

    [GeneratedRegex(@"^\s{0,3}#{4,}\s*(.+)$")]
    private static partial Regex DeeperHeadingRegex();

    [GeneratedRegex(@"^##\s+\S")]
    private static partial Regex Level2Regex();

    [GeneratedRegex(@"^\d+(?:\.\d+)*\.?\s*")]
    private static partial Regex NumberingRegex();
}
