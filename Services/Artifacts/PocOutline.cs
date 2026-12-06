using System.Text;
using System.Text.RegularExpressions;

namespace ICOGenerator.Services.Artifacts;

/// <summary>
/// Bản đồ của <c>poc-demo.html</c> theo SỐ DÒNG THẬT: mỗi màn hình (<c>section.page-view[data-view]</c>), mỗi
/// modal và mỗi khai báo cấp cao của vùng POC_SCRIPT (hàm, mảng/đối tượng dữ liệu). Hàm thuần, không đọc file.
/// <para>
/// Vì sao có: ở vòng sửa POC model không nhớ bản demo, và đường duy nhất trước đây là <c>ReadFile</c> lật từng
/// trang 16k ký tự. Ca CMMS (12 màn, ~4.800 dòng script): 10 lượt đọc liền nhau, context phình 94k → 168k token,
/// rồi lượt viết bản vá vượt trần ~300s của gateway. Có bản đồ thì model đọc đúng khoảng dòng của màn cần sửa
/// (<c>ReadFile(offset, limit)</c>) — vài lượt nhỏ thay vì đọc cả file.
/// </para>
/// </summary>
public static partial class PocOutline
{
    private const int MaxScriptEntries = 160;

    public static string Build(string html, string relativePath)
    {
        var lines = (html ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var contentStart = IndexOf(lines, PocTemplate.StartMarker);
        var contentEnd = IndexOf(lines, PocTemplate.EndMarker);
        var scriptStart = IndexOf(lines, PocTemplate.ScriptStartMarker);
        var scriptEnd = IndexOf(lines, PocTemplate.ScriptEndMarker);

        var sb = new StringBuilder();
        sb.AppendLine($"POC outline of {relativePath} ({lines.Length} lines). Line numbers are the real ones.");
        sb.AppendLine("Read ONE block with ReadFile(relativePath, offset = startLine - 1, limit = lineCount) instead of paging through the whole file.");

        if (contentStart < 0 || contentEnd < contentStart)
        {
            sb.AppendLine("POC_CONTENT region not found.");
        }
        else
        {
            var blocks = new List<(int Line, string Label)>();
            for (var i = contentStart + 1; i < contentEnd; i++)
            {
                var screen = ScreenRegex().Match(lines[i]);
                if (screen.Success)
                {
                    blocks.Add((i, "screen \"" + screen.Groups[1].Value + "\""));
                    continue;
                }
                var modal = ModalRegex().Match(lines[i]);
                if (modal.Success)
                    blocks.Add((i, "modal #" + modal.Groups[1].Value));
            }

            sb.AppendLine();
            sb.AppendLine($"CONTENT (POC_CONTENT, lines {contentStart + 2}-{contentEnd}):");
            if (blocks.Count == 0)
                sb.AppendLine("- (no page-view section or modal found)");
            for (var b = 0; b < blocks.Count; b++)
            {
                var start = blocks[b].Line + 1;
                var end = b + 1 < blocks.Count ? blocks[b + 1].Line : contentEnd;
                sb.AppendLine($"- {blocks[b].Label}: lines {start}-{end} ({end - start + 1} lines)");
            }
        }

        if (scriptStart < 0 || scriptEnd < scriptStart)
        {
            sb.AppendLine();
            sb.AppendLine("POC_SCRIPT region not found.");
            return sb.ToString().TrimEnd();
        }

        var decls = new List<(int Line, string Label)>();
        for (var i = scriptStart + 1; i < scriptEnd; i++)
        {
            var fn = FunctionRegex().Match(lines[i]);
            if (fn.Success)
            {
                decls.Add((i, "function " + fn.Groups[1].Value));
                continue;
            }
            var arrow = ArrowRegex().Match(lines[i]);
            if (arrow.Success)
            {
                decls.Add((i, "function " + arrow.Groups[1].Value));
                continue;
            }
            var data = DataRegex().Match(lines[i]);
            if (data.Success)
                decls.Add((i, "data " + data.Groups[1].Value));
        }

        sb.AppendLine();
        sb.AppendLine($"SCRIPT (POC_SCRIPT, lines {scriptStart + 2}-{scriptEnd}) — top-level declarations:");
        if (decls.Count == 0)
            sb.AppendLine("- (no top-level declaration found — the script may be minified; use SearchInFiles)");
        for (var d = 0; d < Math.Min(decls.Count, MaxScriptEntries); d++)
        {
            var start = decls[d].Line + 1;
            var end = d + 1 < decls.Count ? decls[d + 1].Line : scriptEnd;
            sb.AppendLine($"- {decls[d].Label}: lines {start}-{end}");
        }
        if (decls.Count > MaxScriptEntries)
            sb.AppendLine($"- … {decls.Count - MaxScriptEntries} more declarations (use SearchInFiles for a name)");

        return sb.ToString().TrimEnd();
    }

    private static int IndexOf(string[] lines, string marker) =>
        Array.FindIndex(lines, l => l.Contains(marker, StringComparison.Ordinal));

    // section.page-view[data-view] — lookahead cho class nên thứ tự thuộc tính không quan trọng.
    [GeneratedRegex(@"<section\b(?=[^>]*\bclass=""[^""]*\bpage-view\b)[^>]*\bdata-view=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex ScreenRegex();

    [GeneratedRegex(@"<div\b(?=[^>]*\bclass=""[^""]*\bmodal\b)[^>]*\bid=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex ModalRegex();

    // Khai báo CẤP CAO: thụt lề tối đa 4 khoảng trắng (script POC thường bọc trong một IIFE thụt 4).
    [GeneratedRegex(@"^\s{0,4}(?:async\s+)?function\s*\*?\s*([\w$]+)\s*\(")]
    private static partial Regex FunctionRegex();

    [GeneratedRegex(@"^\s{0,4}(?:const|let|var)\s+([\w$]+)\s*=\s*(?:async\s*)?(?:function\b|\([^)]*\)\s*=>|[\w$]+\s*=>)")]
    private static partial Regex ArrowRegex();

    [GeneratedRegex(@"^\s{0,4}(?:const|let|var)\s+([\w$]+)\s*=\s*[\[{]")]
    private static partial Regex DataRegex();
}
