using System.Text;
using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Poc;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// LUẬT của khối <c>widget</c> — phần tự viết DUY NHẤT của bản demo có chạy code. Rào thật là trình duyệt: widget chạy
/// trong một khung cô lập (iframe <c>sandbox="allow-scripts"</c>, gốc ẩn danh, CSP chặn mọi kết nối mạng — xem
/// <c>kit-widget.js</c>), nên dù code viết gì cũng không gọi mạng, không đọc trang chủ, không đụng dữ liệu ngoài phần
/// được trao. Lớp này là phản hồi SỚM và RÕ cho agent lúc ghi đặc tả: code dùng thứ khung sẽ chặn (mạng, lưu trữ, cửa
/// sổ/tài liệu toàn cục, chèn HTML, dựng code từ chuỗi) hoặc phá hệ thiết kế (màu thô, CSS không qua token) bị từ chối
/// với câu nói cần dùng gì thay — thay vì một widget im lặng không vẽ gì trong bản demo.
///
/// Không phải bộ phân tích JavaScript đầy đủ: nó tách chú thích và chuỗi ra khỏi code (đủ để không bắt nhầm chữ
/// "window" trong một câu nhãn) rồi so tên. Lỗi cú pháp và widget không vẽ gì do runtime checker bắt trên Chromium.
/// </summary>
public static class PocWidgetCode
{
    public const int MaxScriptLength = 20000;
    public const int MaxStyleLength = 6000;
    public const int DefaultHeight = 360;
    public const int MinHeight = 160;
    public const int MaxHeight = 800;

    /// <summary>
    /// Quá số widget này trong một bản demo thì validator nhắc. Widget là cách để màn mang đúng ý nghĩa nghiệp vụ khi
    /// danh mục khối không có hình dạng đó (lưới sản phẩm, chat, sơ đồ…), nên ngưỡng đủ cho mỗi màn chính một widget;
    /// vượt nữa gần như luôn là widget vẽ lại thứ một khối có sẵn đã làm (bảng, biểu đồ, form).
    /// </summary>
    public const int MaxPerPoc = 6;

    /// <summary>Chiều cao khung của widget (px) sau khi áp mặc định và giới hạn — với <c>fit</c> là chiều cao tối thiểu.</summary>
    public static int HeightOf(PocBlock block) =>
        block.Height <= 0 ? (block.Fit ? MinHeight : DefaultHeight) : Math.Clamp(block.Height, MinHeight, MaxHeight);

    // Tên TOÀN CỤC mà widget không được gọi trực tiếp (bắt khi đứng một mình, không bắt khi là thuộc tính:
    // rec.location là trường dữ liệu, location thì không). Mỗi nhóm một câu báo nói dùng gì thay.
    private static readonly (string Why, string[] Names)[] BannedGlobals =
    {
        ("talks to the network — a widget has sample data only (api.records)",
            new[] { "fetch", "XMLHttpRequest", "WebSocket", "EventSource", "importScripts", "Worker", "SharedWorker", "RTCPeerConnection", "import", "navigator" }),
        ("builds code from text", new[] { "eval", "Function" }),
        ("reaches outside the widget — draw into root with api.el / api.svg, keep state in api.state",
            new[] { "window", "document", "globalThis", "location", "opener", "postMessage", "localStorage", "sessionStorage", "indexedDB", "DOMParser" })
    };

    // Thuộc tính bị cấm ở mọi chỗ (chèn HTML thô, đi ngược ra tài liệu, lưu cookie).
    private static readonly (string Why, string[] Names)[] BannedMembers =
    {
        ("writes raw HTML — build elements with api.el / api.svg and set textContent",
            new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "srcdoc", "createContextualFragment" }),
        ("reaches outside the widget", new[] { "ownerDocument", "defaultView", "cookie", "sendBeacon" })
    };

    private static readonly Regex Identifier = new(@"(?<![\w$])[A-Za-z_$][\w$]*", RegexOptions.Compiled);
    private static readonly Regex Url = new(@"^\s*(?:https?:)?//|\b(?:https?|ftp|wss?):", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Các lỗi của code widget (rỗng ⇒ dùng được). <paramref name="where"/> là tiền tố của câu báo.</summary>
    public static List<string> ScriptProblems(string script, string where)
    {
        var problems = new List<string>();
        if (script.Trim().Length == 0)
        {
            problems.Add($"{where}: a widget needs a 'script' — the body of function (root, api) {{ … }} that draws the widget into root.");
            return problems;
        }
        if (script.Length > MaxScriptLength)
            problems.Add($"{where}: the widget script is {script.Length} characters; keep it under {MaxScriptLength} — a widget is one focused view, not an app.");

        var (code, strings) = Split(script);
        var found = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (Match m in Identifier.Matches(code))
        {
            var name = m.Value;
            var member = IsMember(code, m.Index);
            foreach (var (why, names) in member ? BannedMembers : BannedGlobals.Concat(BannedMembers))
                if (names.Contains(name, StringComparer.Ordinal))
                    Add(found, why, name);
        }
        foreach (var (why, names) in found)
            problems.Add($"{where}: the widget script uses {string.Join(", ", names.Select(n => $"'{n}'"))}, which {why}.");

        var colours = strings.SelectMany(s => PocStyleRules.RawColour.Matches(s).Select(m => m.Value)).Distinct(StringComparer.Ordinal).ToList();
        if (colours.Count > 0)
            problems.Add($"{where}: the widget script writes raw colours ({string.Join(", ", colours.Take(4).Select(c => $"'{c}'"))}). Use a token: api.token('--…') for a canvas or SVG attribute, var(--…) in the widget style.");
        if (strings.Any(s => Url.IsMatch(s)))
            problems.Add($"{where}: the widget script contains a web address. A widget loads nothing: draw with SVG/canvas from api.records and the tokens.");
        return problems;
    }

    /// <summary>Các lỗi của CSS riêng của widget (rỗng ⇒ dùng được).</summary>
    public static List<string> StyleProblems(string style, string where)
    {
        var problems = new List<string>();
        if (style.Trim().Length == 0)
            return problems;
        if (style.Length > MaxStyleLength)
            problems.Add($"{where}: the widget style is {style.Length} characters; keep it under {MaxStyleLength}.");
        var css = PocStyleRules.StripComments(style);
        if (Regex.IsMatch(css, @"url\(|@import|@font-face|expression\(|javascript:|</", RegexOptions.IgnoreCase))
            problems.Add($"{where}: the widget style may not load anything (url(), @import, @font-face) — draw shapes with SVG and use the tokens.");
        var colours = PocStyleRules.RawColour.Matches(css).Select(m => m.Value).Distinct(StringComparer.Ordinal).ToList();
        if (colours.Count > 0)
            problems.Add($"{where}: the widget style writes raw colours ({string.Join(", ", colours.Take(4).Select(c => $"'{c}'"))}). Use colour tokens: var(--…).");
        foreach (var property in PocStyleRules.TokenProperties)
        {
            var values = PocStyleRules.UntokenizedValues(css, property).Distinct(StringComparer.Ordinal).ToList();
            if (values.Count > 0)
                problems.Add($"{where}: the widget style sets {property}: {values[0]} — use a token (var(--…)).");
        }
        return problems;
    }

    // Tên đứng sau dấu chấm (truy cập thuộc tính) — trừ dấu ba chấm của spread.
    private static bool IsMember(string code, int index)
    {
        var k = index - 1;
        while (k >= 0 && char.IsWhiteSpace(code[k])) k--;
        return k >= 0 && code[k] == '.' && !(k >= 2 && code[k - 1] == '.' && code[k - 2] == '.');
    }

    private static void Add(Dictionary<string, SortedSet<string>> found, string why, string name)
    {
        if (!found.TryGetValue(why, out var set))
            found[why] = set = new SortedSet<string>(StringComparer.Ordinal);
        set.Add(name);
    }

    /// <summary>
    /// Tách code khỏi chú thích và chuỗi: <c>code</c> giữ nguyên chỗ (chuỗi thành <c>""</c>, chú thích thành khoảng
    /// trắng) để so tên; <c>strings</c> là nội dung các chuỗi (kể cả phần chữ của template literal) để tìm màu/địa chỉ.
    /// Biểu thức <c>${…}</c> trong template literal là code. Regex literal nhận theo ký tự đứng trước dấu <c>/</c>.
    /// </summary>
    internal static (string Code, List<string> Strings) Split(string source)
    {
        var code = new StringBuilder(source.Length);
        var strings = new List<string>();
        var templates = new Stack<int>(); // độ sâu ngoặc nhọn tại mỗi ${ đang mở
        var depth = 0;
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
                code.Append(' ');
                continue;
            }
            if (c == '/' && next == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 2;
                code.Append(' ');
                continue;
            }
            if (c is '"' or '\'')
            {
                i = ReadQuoted(source, i, c, strings);
                code.Append("\"\"");
                continue;
            }
            if (c == '`' || (c == '}' && templates.Count > 0 && templates.Peek() == depth))
            {
                if (c == '}') templates.Pop();
                var (after, opensExpression) = ReadTemplate(source, i + 1, strings);
                i = after;
                code.Append("\"\"");
                if (opensExpression)
                {
                    templates.Push(depth);
                    code.Append('(');
                }
                continue;
            }
            if (c == '/' && StartsRegex(code))
            {
                i = ReadRegex(source, i);
                code.Append("/r/");
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}') depth--;
            code.Append(c);
            i++;
        }
        return (code.ToString(), strings);
    }

    private static int ReadQuoted(string s, int start, char quote, List<string> strings)
    {
        var sb = new StringBuilder();
        var i = start + 1;
        while (i < s.Length && s[i] != quote && s[i] != '\n')
        {
            if (s[i] == '\\' && i + 1 < s.Length) { sb.Append(s[i + 1]); i += 2; continue; }
            sb.Append(s[i++]);
        }
        strings.Add(sb.ToString());
        return Math.Min(i + 1, s.Length);
    }

    // Đọc phần CHỮ của template literal từ start đến dấu ` đóng (trả opensExpression=false) hoặc đến ${ (true).
    private static (int After, bool OpensExpression) ReadTemplate(string s, int start, List<string> strings)
    {
        var sb = new StringBuilder();
        var i = start;
        while (i < s.Length)
        {
            if (s[i] == '\\' && i + 1 < s.Length) { sb.Append(s[i + 1]); i += 2; continue; }
            if (s[i] == '`') { strings.Add(sb.ToString()); return (i + 1, false); }
            if (s[i] == '$' && i + 1 < s.Length && s[i + 1] == '{') { strings.Add(sb.ToString()); return (i + 2, true); }
            sb.Append(s[i++]);
        }
        strings.Add(sb.ToString());
        return (i, false);
    }

    private static bool StartsRegex(StringBuilder code)
    {
        for (var k = code.Length - 1; k >= 0; k--)
        {
            var p = code[k];
            if (char.IsWhiteSpace(p)) continue;
            if ("(,=:[!&|?{};+-*%<>~^".Contains(p)) return true;
            if (char.IsLetterOrDigit(p) || p is '_' or '$')
            {
                var end = k;
                while (k >= 0 && (char.IsLetterOrDigit(code[k]) || code[k] is '_' or '$')) k--;
                var word = code.ToString(k + 1, end - k);
                return word is "return" or "typeof" or "case" or "in" or "of" or "void" or "yield" or "delete";
            }
            return false;
        }
        return true;
    }

    private static int ReadRegex(string s, int start)
    {
        var i = start + 1;
        var inClass = false;
        while (i < s.Length && s[i] != '\n')
        {
            var c = s[i];
            if (c == '\\') { i += 2; continue; }
            if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            else if (c == '/' && !inClass) { i++; break; }
            i++;
        }
        while (i < s.Length && char.IsLetter(s[i])) i++;
        return i;
    }
}
