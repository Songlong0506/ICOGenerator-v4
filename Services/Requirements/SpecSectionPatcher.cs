using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Ghép các phần bổ sung của vòng sửa spec (<see cref="BAAiDesignSpecPatch"/>) vào đúng mục của AI Design Spec —
/// hàm thuần, không gọi model. Mỗi phần nối vào CUỐI mục mức 2 có cùng SỐ mục (<c>## 6.</c>, <c>## 8.</c>,
/// <c>## 6b.</c>), tức ngay trước tiêu đề mức 2 kế tiếp. Khớp theo số chứ không theo chữ: model hay dịch/diễn
/// đạt lại tiêu đề, còn số mục là thứ khuôn spec giữ cố định. Đích <c>BR-n</c> thì phần thêm thành dòng thụt lề
/// cuối khối của rule đó (xem <see cref="AttachToRule"/>).
/// <para>
/// Phần không tìm được mục đích bị BỎ (không nối bừa vào cuối file): nối sai mục thì parser spec
/// (<c>PocSpec</c>, <c>SpecBriefParityChecker</c>) không thấy nó, và lần đối chiếu lại vẫn báo thiếu — đúng
/// hành vi cần có, thay vì một spec trông như đã sửa.
/// </para>
/// </summary>
public static partial class SpecSectionPatcher
{
    public sealed record Result(string Spec, int Applied, int Skipped);

    public static Result Apply(string spec, IEnumerable<SpecSectionAddition>? additions)
    {
        var lines = (spec ?? string.Empty).Replace("\r\n", "\n").Split('\n').ToList();
        var applied = 0;
        var skipped = 0;

        foreach (var addition in additions ?? Enumerable.Empty<SpecSectionAddition>())
        {
            var markdown = (addition.Markdown ?? string.Empty).Replace("\r\n", "\n").Trim('\n');

            var rule = RuleTarget().Match(addition.Section ?? string.Empty);
            if (rule.Success)
            {
                if (markdown.Trim().Length > 0 && AttachToRule(lines, rule.Groups[1].Value, markdown))
                    applied++;
                else
                    skipped++;
                continue;
            }

            var number = SectionNumber(addition.Section);
            if (markdown.Trim().Length == 0 || number == null)
            {
                skipped++;
                continue;
            }

            var start = lines.FindIndex(l => SectionNumber(l) == number);
            if (start < 0)
            {
                skipped++;
                continue;
            }

            var end = lines.FindIndex(start + 1, l => Level2Heading().IsMatch(l));
            if (end < 0) end = lines.Count;

            // Lùi qua các dòng trống cuối mục để phần thêm dính liền nội dung, rồi chừa đúng một dòng trống.
            var insertAt = end;
            while (insertAt > start + 1 && string.IsNullOrWhiteSpace(lines[insertAt - 1]))
                insertAt--;

            var block = new List<string> { string.Empty };
            block.AddRange(markdown.Split('\n'));
            if (insertAt == end || !string.IsNullOrWhiteSpace(lines[insertAt]))
                block.Add(string.Empty);
            lines.InsertRange(insertAt, block);
            applied++;
        }

        return new Result(string.Join("\n", lines), applied, skipped);
    }

    /// <summary>
    /// Gắn phần thêm vào CUỐI khối của rule <c>BR-n</c> đã có (dòng <c>- BR-n:</c> cột 0 + các dòng thụt lề bên
    /// dưới), mỗi dòng thành một bullet thụt lề. Đây là đường để vòng sửa bổ sung một quy tắc Brief vào rule ĐÃ
    /// nói về nó thay vì viết một BR mới chép lại — hai BR cùng một luật là hai nguồn sự thật. Không tìm thấy
    /// BR-n ⇒ false (bỏ, như phần thêm sai mục).
    /// </summary>
    private static bool AttachToRule(List<string> lines, string ruleNumber, string markdown)
    {
        var start = lines.FindIndex(l => RuleLine().Match(l) is { Success: true } m && m.Groups[1].Value == ruleNumber);
        if (start < 0)
            return false;

        var end = start + 1;
        while (end < lines.Count && (lines[end].Length > 0 && char.IsWhiteSpace(lines[end][0])))
            end++;

        var block = markdown.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Select(l => "  - " + l.TrimStart('-', '*', '+').Trim());
        lines.InsertRange(end, block);
        return true;
    }

    // "## 6. Screens To Generate" → "6"; "## 6b. Permission Matrix" → "6b"; dòng khác → null.
    private static string? SectionNumber(string? heading)
    {
        var m = SectionNumberRegex().Match(heading ?? string.Empty);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    [GeneratedRegex(@"^\s*##\s+(\d+[a-zA-Z]?)\b\.?")]
    private static partial Regex SectionNumberRegex();

    [GeneratedRegex(@"^##\s")]
    private static partial Regex Level2Heading();

    // Đích là một rule: "BR-12" (model đôi khi viết "- BR-12" hay "BR-12:").
    [GeneratedRegex(@"^\s*[-*]?\s*\**BR-(\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RuleTarget();

    // Dòng mở một rule ở cột 0: "- BR-12: …" / "- **BR-12**: …".
    [GeneratedRegex(@"^[-*+]\s+\**BR-(\d+)\b")]
    private static partial Regex RuleLine();
}
