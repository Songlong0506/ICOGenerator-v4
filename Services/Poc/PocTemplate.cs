using System.Net;
using System.Text;

namespace ICOGenerator.Services.Poc;

/// <summary>
/// Single source of truth for the POC content region; both workspace seeding (AgentRunTaskHandler)
/// and in-place editing (PocTools.SetPocContent) go through here so the markers can't drift
/// apart — that drift was the original cause of the "poc-demo.html identical to template" bug.
/// </summary>
public static class PocTemplate
{
    public const string MockupRelativePath = "04_Implementation/poc-demo.html";

    /// <summary>Must match the literal line in Prompts/Design/poc-shell/shell.html.</summary>
    public const string StartMarker = "<!-- POC_CONTENT_START : replace everything below with the feature UI -->";
    public const string EndMarker = "<!-- POC_CONTENT_END -->";

    public const string Placeholder = "<!-- POC_CONTENT -->";

    /// <summary>
    /// Second marked region: the POC page-logic script (business-rule behaviour — computed values,
    /// sign/state flows, role simulation), written only via SetPocScript/AppendPocScript. Lives AFTER
    /// the shell script so the shell hooks (window.pocToast / window.pocNavigate) already exist when
    /// it runs. Must match the literal lines in Prompts/Design/poc-shell/shell.html.
    /// </summary>
    public const string ScriptStartMarker = "<!-- POC_SCRIPT_START : page logic injected via SetPocScript -->";
    public const string ScriptEndMarker = "<!-- POC_SCRIPT_END -->";

    public const string ScriptPlaceholder = "/* POC_SCRIPT */";

    /// <summary>
    /// Builds the poc-demo.html body by collapsing everything between the markers into a single
    /// placeholder line. Returns null when the markers are missing/malformed (caller falls back to a raw copy).
    /// </summary>
    public static string? SeedFromTemplate(string template)
    {
        if (!TryLocateRegion(template, out var afterStart, out var endIdx))
            return null;

        return template[..afterStart]
            + "\n                    " + Placeholder + "\n                    "
            + template[endIdx..];
    }

    /// <summary>
    /// Đường dẫn app-relative của annotator — script được tiêm khi POC phục vụ ở chế độ REVIEW
    /// (Projects/Mockup?review=1, nhúng trong trang PocReview / trang khách): ghim ghi chú + "chỉ chỗ" của
    /// User guide, nói chuyện với trang cha qua postMessage. Là file tĩnh (không inline) để cache và sửa
    /// như mọi asset wwwroot; file tĩnh không cần đăng nhập nên tài liệu sandbox origin mờ vẫn tải được.
    /// Phía gọi phải phân giải "~" bằng <c>Url.Content</c>: trên server app nằm dưới virtual directory IIS
    /// (<c>/hcp-idea-app</c>), một "/js/..." cứng trỏ về gốc host ⇒ 404 ⇒ annotator không bao giờ chạy và
    /// ghim/chỉ chỗ im lặng biến mất — không lỗi nào hiện lên trang cha.
    /// </summary>
    public const string AnnotatorScriptPath = "~/js/poc-annotator.js";

    /// <summary>
    /// Appends the review annotator script just before &lt;/body&gt; (or at the end when the generated
    /// HTML has no closing body tag). Injected ONLY at serve time in review mode — the file on disk and
    /// the normal Mockup view stay untouched, so the annotator can never leak into the delivered POC.
    /// </summary>
    /// <param name="scriptUrl">URL đã phân giải của <see cref="AnnotatorScriptPath"/> (đã gồm PathBase).</param>
    public static string InjectAnnotator(string html, string scriptUrl)
    {
        if (string.IsNullOrEmpty(html))
            return html;

        var tag = $"<script src=\"{System.Net.WebUtility.HtmlEncode(scriptUrl)}\" defer></script>";
        var bodyIdx = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return bodyIdx < 0
            ? html + "\n" + tag
            : html[..bodyIdx] + tag + "\n" + html[bodyIdx..];
    }

    /// <summary>
    /// Replaces everything between the markers (exclusive) with <paramref name="newContent"/>,
    /// keeping the markers intact. Returns null when the markers are missing/malformed.
    /// </summary>
    public static string? ReplaceContent(string current, string newContent)
    {
        if (!TryLocateRegion(current, out var afterStart, out var endIdx))
            return null;

        return current[..afterStart]
            + "\n" + newContent.Trim('\n') + "\n                    "
            + current[endIdx..];
    }

    /// <summary>
    /// Appends <paramref name="addition"/> to the END of the content region (just before the end
    /// marker), keeping any content already there and the markers intact. This lets a large POC be
    /// built across several tool calls so no single call has to carry the whole page — the call that
    /// would be cut off by the token limit (finish_reason=length). The seed placeholder is dropped the
    /// first time real content is appended. Returns the input unchanged when <paramref name="addition"/>
    /// is blank, or null when the markers are missing/malformed.
    /// </summary>
    public static string? AppendContent(string current, string addition)
    {
        if (string.IsNullOrWhiteSpace(addition))
            return current;
        if (!TryLocateRegion(current, out var afterStart, out var endIdx))
            return null;

        // Content already between the markers; drop the seed placeholder so the first append replaces
        // the invisible <!-- POC_CONTENT --> comment instead of stacking after it. TrimEnd collapses the
        // trailing indentation so the new chunk lines up the same way ReplaceContent lays out the first one.
        var existing = current[afterStart..endIdx].Replace(Placeholder, string.Empty).TrimEnd();

        return current[..afterStart]
            + existing
            + "\n" + addition.Trim('\n') + "\n                    "
            + current[endIdx..];
    }

    private static bool TryLocateRegion(string content, out int afterStart, out int endIdx) =>
        TryLocateRegion(content, StartMarker, EndMarker, out afterStart, out endIdx);

    private static bool TryLocateRegion(string content, string startMarker, string endMarker, out int afterStart, out int endIdx)
    {
        afterStart = 0;
        var startIdx = content.IndexOf(startMarker, StringComparison.Ordinal);
        endIdx = content.IndexOf(endMarker, StringComparison.Ordinal);

        if (startIdx < 0 || endIdx <= startIdx)
            return false;

        afterStart = startIdx + startMarker.Length;
        return true;
    }

    // ---- POC page-logic script (the POC_SCRIPT region) ----

    /// <summary>
    /// Replaces the POC_SCRIPT region with a single &lt;script&gt; carrying <paramref name="script"/>
    /// (normalized: an accidental &lt;script&gt; wrapper or markdown fence is stripped, "&lt;/script"
    /// inside the code is escaped so it can't terminate the element early). Returns the input unchanged
    /// when the script is blank, or null when the file has no POC_SCRIPT region.
    /// </summary>
    public static string? ReplaceScript(string current, string script)
    {
        var js = NormalizeScript(script);
        if (js.Length == 0)
            return current;

        return TryLocateRegion(current, ScriptStartMarker, ScriptEndMarker, out var afterStart, out var endIdx)
            ? current[..afterStart] + ScriptBlock(js) + current[endIdx..]
            : null;
    }

    /// <summary>
    /// Appends <paramref name="addition"/> to the END of the script already in the POC_SCRIPT region,
    /// so long page logic can be delivered across several small calls (same reason AppendContent
    /// exists: one big call gets cut off at the token limit). Chunks share one &lt;script&gt; element
    /// and run in order. Returns null when the file has no POC_SCRIPT region.
    /// </summary>
    public static string? AppendScript(string current, string addition)
    {
        var js = NormalizeScript(addition);
        if (js.Length == 0)
            return current;

        if (!TryLocateRegion(current, ScriptStartMarker, ScriptEndMarker, out var afterStart, out var endIdx))
            return null;

        var existing = ExtractScriptBody(current[afterStart..endIdx]);
        var merged = existing.Length == 0 ? js : existing + "\n\n" + js;
        return current[..afterStart] + ScriptBlock(merged) + current[endIdx..];
    }

    /// <summary>
    /// The JavaScript currently in the POC_SCRIPT region ("" when the region is missing or still the
    /// seed placeholder). Used by the audit to tell a behaving POC from static screens.
    /// </summary>
    public static string GetScriptBody(string current) =>
        TryLocateRegion(current, ScriptStartMarker, ScriptEndMarker, out var afterStart, out var endIdx)
            ? ExtractScriptBody(current[afterStart..endIdx])
            : string.Empty;

    /// <summary>
    /// The feature markup currently between the POC_CONTENT markers ("" when the region is missing).
    /// Used by the checks that must look at what the DEMO shows and nothing else — the shell around it
    /// (sidebar, topbar, User/Imprint popups) ships fixed sample text of its own, so scanning the whole
    /// file for sample data or UI language would be reading the template, not the generated POC.
    /// </summary>
    public static string GetContentBody(string current) =>
        TryLocateRegion(current, out var afterStart, out var endIdx)
            ? current[afterStart..endIdx]
            : string.Empty;

    /// <summary>
    /// Line ranges (1-based, inclusive) of the shell's own blocks in a POC file: the embedded third-party
    /// libraries (<c>&lt;style data-poc-vendor&gt;</c> / <c>&lt;script data-poc-vendor&gt;</c> — Bootstrap, Bootstrap
    /// Icons), the design-system &lt;style&gt; and the inline shell &lt;script&gt;; together almost the whole file. The
    /// file tools (ReadFile / SearchInFiles) fold them away for the agent: it may not edit them (FixPocAndAudit
    /// only touches the two marked regions), and a search for "modal" or "pocNavigate" otherwise returns shell
    /// lines that crowd the feature's own lines out of the result cap. Everything else — sidebar/menu, topbar,
    /// popups, both marked regions — stays visible, since a revision may legitimately change the menu. Empty
    /// when <paramref name="html"/> is not a POC (no content marker); callers then show the file unchanged.
    /// A POC seeded from an older shell (one &lt;style&gt;, Bootstrap from a CDN &lt;script src&gt;) folds the same way.
    /// </summary>
    public static IReadOnlyList<PocShellBlock> ShellLineRanges(string html)
    {
        var blocks = new List<PocShellBlock>();
        if (string.IsNullOrEmpty(html))
            return blocks;
        var contentStart = html.IndexOf(StartMarker, StringComparison.Ordinal);
        var contentEnd = html.IndexOf(EndMarker, StringComparison.Ordinal);
        if (contentStart < 0 || contentEnd <= contentStart)
            return blocks;

        // Every <style> in <head> belongs to the shell (vendor libraries first, then the design system).
        AddLeadingBlocks(html, blocks, "<style", "</style>", 0, contentStart, "shell <style>");

        // Every <script> after the content region and before the POC_SCRIPT region belongs to the shell: the
        // embedded Bootstrap bundle, then the shell script. The POC_SCRIPT region's own <script> is the agent's.
        var pageScript = html.IndexOf(ScriptStartMarker, contentEnd, StringComparison.Ordinal);
        if (pageScript > contentEnd)
            AddLeadingBlocks(html, blocks, "<script", "</script>", contentEnd, pageScript, "shell <script>");

        return blocks;
    }

    private static void AddLeadingBlocks(string html, List<PocShellBlock> blocks, string openTag, string closeTag,
        int from, int before, string shellLabel)
    {
        for (var open = IndexOfLeadingTag(html, openTag, from); open >= 0 && open < before;
             open = IndexOfLeadingTag(html, openTag, from))
        {
            var close = html.IndexOf(closeTag, open, StringComparison.OrdinalIgnoreCase);
            if (close < 0 || close >= before)
                return;
            var tagEnd = html.IndexOf('>', open);
            var tag = tagEnd > open ? html[open..(tagEnd + 1)] : openTag;
            var vendor = System.Text.RegularExpressions.Regex.Match(tag, PocShell.VendorAttribute + @"=""(?<v>[^""]*)""");
            var what = vendor.Success
                ? $"embedded {System.Net.WebUtility.HtmlDecode(vendor.Groups["v"].Value)}"
                : tag.Contains(" src=", StringComparison.OrdinalIgnoreCase) ? "shell <script src>" : shellLabel;
            blocks.Add(new PocShellBlock(LineOf(html, open), LineOf(html, close), what));
            from = close + closeTag.Length;
        }
    }

    // First occurrence of <paramref name="tag"/> that opens its line (only whitespace before it). Prose
    // mentioning the tag — "themed to Bosch by the <style> below" in a comment — never qualifies.
    private static int IndexOfLeadingTag(string html, string tag, int from)
    {
        for (var i = html.IndexOf(tag, from, StringComparison.OrdinalIgnoreCase); i >= 0;
             i = html.IndexOf(tag, i + tag.Length, StringComparison.OrdinalIgnoreCase))
        {
            var j = i - 1;
            while (j >= 0 && (html[j] == ' ' || html[j] == '\t')) j--;
            if (j < 0 || html[j] == '\n') return i;
        }
        return -1;
    }

    private static int LineOf(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < index; i++)
            if (text[i] == '\n') line++;
        return line;
    }

    private static string ScriptBlock(string js) =>
        "\n    <script>\n" + js + "\n    </script>\n    ";

    private static string ExtractScriptBody(string region)
    {
        var open = region.IndexOf("<script", StringComparison.OrdinalIgnoreCase);
        if (open < 0)
            return string.Empty;
        var openEnd = region.IndexOf('>', open);
        var close = region.LastIndexOf("</script>", StringComparison.OrdinalIgnoreCase);
        if (openEnd < 0 || close <= openEnd)
            return string.Empty;
        return region[(openEnd + 1)..close].Replace(ScriptPlaceholder, string.Empty).Trim();
    }

    // Models sometimes wrap the JS in a <script> tag or a markdown fence despite instructions — accept
    // it and keep just the code. "</script" inside the code would terminate the inline element early
    // (the classic breakout), so it's escaped the standard way; legitimate JS only carries that text
    // inside a string literal, where "<\/script" is equivalent.
    private static string NormalizeScript(string? script)
    {
        var js = (script ?? string.Empty).Trim();

        if (js.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = js.IndexOf('\n');
            js = firstLineEnd < 0 ? string.Empty : js[(firstLineEnd + 1)..];
            var closingFence = js.LastIndexOf("```", StringComparison.Ordinal);
            if (closingFence >= 0)
                js = js[..closingFence];
            js = js.Trim();
        }

        if (js.StartsWith("<script", StringComparison.OrdinalIgnoreCase))
        {
            var openEnd = js.IndexOf('>');
            var close = js.LastIndexOf("</script>", StringComparison.OrdinalIgnoreCase);
            if (openEnd >= 0 && close > openEnd)
                js = js[(openEnd + 1)..close].Trim();
        }

        // "</script" đóng thẻ sớm; "<!--" (kèm một "<script" phía sau) đẩy parser HTML vào trạng thái
        // double-escaped để "</script>" của vùng script không còn đóng thẻ — script bị nuốt cả phần HTML sau.
        // "<\!--" vẫn là "<!--" trong chuỗi, template và regex (không cờ u).
        return js.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase)
                 .Replace("<!--", "<\\!--", StringComparison.Ordinal);
    }

    // Shell customization (App Name, browser title, breadcrumb, left nav) — these live OUTSIDE the
    // POC_CONTENT markers, the parts the dev agent never touched (why POCs kept showing "App Name"
    // and the template menu). Anchors are literal markup from poc-shell/shell.html; a missing anchor or
    // empty input leaves the document untouched, so a partial template can't throw or wipe the shell.

    private const string AppNameOpen = "<span class=\"app-name\">";
    private const string TitleOpen = "<title>";
    private const string BreadcrumbOpen = "<div class=\"breadcrumb\">";
    private const string NavOpen = "<nav class=\"sidebar-nav\">";
    private const string NavClose = "</nav>";
    private const string RolesOpen = "<div class=\"view-as-list\" id=\"viewAsList\">";

    /// <summary>Sets the sidebar header name and the browser tab title.</summary>
    public static string ReplaceAppName(string current, string appName)
    {
        var name = WebUtility.HtmlEncode((appName ?? string.Empty).Trim());
        if (name.Length == 0)
            return current;

        current = ReplaceInner(current, AppNameOpen, "</span>", name);
        current = ReplaceInner(current, TitleOpen, "</title>", name);
        return current;
    }

    public static string ReplaceBreadcrumb(string current, string breadcrumb)
    {
        var text = WebUtility.HtmlEncode((breadcrumb ?? string.Empty).Trim());
        return text.Length == 0 ? current : ReplaceInner(current, BreadcrumbOpen, "</div>", text);
    }

    /// <summary>
    /// Rebuilds the left sidebar menu from <paramref name="items"/> using the template's nav classes;
    /// the first LEAF (top-level item, or the first child when the menu opens with a group) is active
    /// and the first group expanded — a group header only expands, so it never carries the active
    /// state. Returns input unchanged when there's nothing renderable or the nav element is missing.
    /// </summary>
    public static string ReplaceNav(string current, IReadOnlyList<PocNavItem> items)
    {
        var rendered = RenderNav(items);
        if (rendered.Length == 0)
            return current;

        var startIdx = current.IndexOf(NavOpen, StringComparison.Ordinal);
        if (startIdx < 0)
            return current;

        var innerStart = startIdx + NavOpen.Length;
        var closeIdx = current.IndexOf(NavClose, innerStart, StringComparison.Ordinal);
        if (closeIdx < 0)
            return current;

        return current[..innerStart] + "\n" + rendered + "                " + current[closeIdx..];
    }

    /// <summary>
    /// Dựng khối VIEW AS ở cuối sidebar: mỗi vai một nút <c>.view-as-item[data-role]</c>, vai đầu tiên
    /// là vai mặc định lúc mở demo. Đây là thứ THAY CHO một màn đăng nhập giả — POC không có backend
    /// nên "đăng nhập" chỉ là cửa gác che mất chính phần nghiệp vụ cần xem (và che luôn khỏi các cổng
    /// tự kiểm). Danh sách rỗng ⇒ giữ nguyên file (shell tự ẩn khối khi có ít hơn hai vai).
    /// </summary>
    public static string ReplaceRoles(string current, IReadOnlyList<string> roles)
    {
        var rendered = RenderRoles(roles);
        if (rendered.Length == 0)
            return current;

        var startIdx = current.IndexOf(RolesOpen, StringComparison.Ordinal);
        if (startIdx < 0)
            return current;

        var innerStart = startIdx + RolesOpen.Length;
        var closeIdx = current.IndexOf("</div>", innerStart, StringComparison.Ordinal);
        if (closeIdx < 0)
            return current;

        return current[..innerStart] + "\n" + rendered + "                        " + current[closeIdx..];
    }

    private static string RenderRoles(IReadOnlyList<string>? roles)
    {
        if (roles == null)
            return string.Empty;

        var sb = new StringBuilder();
        var activeUsed = false;
        foreach (var role in roles.Take(PocRole.MaxRoles))
        {
            var label = (role ?? string.Empty).Trim();
            if (label.Length == 0)
                continue;

            var encoded = WebUtility.HtmlEncode(label);
            var active = activeUsed ? string.Empty : " active";
            activeUsed = true;
            sb.Append("                            <button type=\"button\" class=\"view-as-item").Append(active)
              .Append("\" data-role=\"").Append(encoded).Append("\">").Append(encoded).Append("</button>\n");
        }

        return sb.ToString();
    }

    // Replaces the text between the first `open` tag and the next `close` after it.
    private static string ReplaceInner(string content, string open, string close, string newInner)
    {
        var openIdx = content.IndexOf(open, StringComparison.Ordinal);
        if (openIdx < 0)
            return content;

        var innerStart = openIdx + open.Length;
        var closeIdx = content.IndexOf(close, innerStart, StringComparison.Ordinal);
        if (closeIdx < 0)
            return content;

        return content[..innerStart] + newInner + content[closeIdx..];
    }

    // Sidebar icons come from Bootstrap Icons, which the shell embeds once in <head>, so
    // the menu can use any of the ~2000 icons without hand-defining SVGs. Each item renders an
    // <i class="bi bi-NAME"> where NAME is the agent-supplied PocNavItem.Icon, falling back to
    // DefaultIcon when an item doesn't specify one. The chevron marking an expandable group stays an
    // inline SVG (its rotate animation is tied to .nav-chevron).
    private const string Chevron = "<svg class=\"ico nav-chevron\" viewBox=\"0 0 24 24\"><path d=\"M6 9l6 6 6-6\" /></svg>";

    private const string DefaultIcon = "dot";

    private static string RenderNav(IReadOnlyList<PocNavItem>? items)
    {
        if (items == null)
            return string.Empty;

        var sb = new StringBuilder();
        var activeUsed = false;

        foreach (var item in items)
        {
            var rawLabel = (item?.Label ?? string.Empty).Trim();
            if (rawLabel.Length == 0)
                continue;

            var label = WebUtility.HtmlEncode(rawLabel);
            var icon = IconMarkup(item!.Icon);

            var children = item.Children?
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Label))
                .ToList() ?? new List<PocNavItem>();

            if (children.Count == 0)
            {
                var active = activeUsed ? string.Empty : " active";
                activeUsed = true;

                sb.Append("                    <div class=\"nav-item").Append(active).Append("\" title=\"").Append(label).Append('"')
                  .Append(RolesAttribute(item.Roles)).Append(">\n");
                sb.Append("                        ").Append(icon).Append('\n');
                sb.Append("                        <span class=\"nav-label\">").Append(label).Append("</span>\n");
                sb.Append("                    </div>\n");
                continue;
            }

            // XỔ SẴN đúng nhóm chứa mục đang mở (tức nhóm đứng đầu menu, khi menu mở bằng một nhóm) —
            // các nhóm còn lại đóng. Trước đây nhóm ĐẦU TIÊN luôn xổ sẵn dù mục đang mở nằm ngoài nó,
            // và với menu đã gom thì cái xổ sẵn ấy trả lại nguyên dãy 5–8 màn danh mục lên sidebar —
            // đúng thứ việc gom nhóm sinh ra để thu lại.
            var open = activeUsed ? string.Empty : " open";

            sb.Append("                    <div class=\"nav-group").Append(open).Append("\">\n");
            // Tiêu đề nhóm KHÔNG bao giờ là mục active: nó chỉ xổ/thu nhóm, không mở màn hình nào. Đánh
            // active cho nó (thứ tự cũ) thì một menu bắt đầu bằng nhóm mở demo với mục đang sáng không
            // ứng với màn nào — shell rơi về section đầu tiên, người xem thấy menu chỉ sai chỗ này.
            sb.Append("                        <div class=\"nav-item\" title=\"").Append(label).Append('"')
              .Append(RolesAttribute(item.Roles)).Append(">\n");
            sb.Append("                            ").Append(icon).Append('\n');
            sb.Append("                            <span class=\"nav-label\">").Append(label).Append("</span>\n");
            sb.Append("                            ").Append(Chevron).Append('\n');
            sb.Append("                        </div>\n");
            sb.Append("                        <div class=\"nav-sub\">\n");
            foreach (var child in children)
            {
                var childLabel = child.Label.Trim();
                var childActive = activeUsed ? string.Empty : " active";
                activeUsed = true;

                sb.Append("                            <div class=\"nav-item").Append(childActive).Append('"')
                  .Append(RolesAttribute(child.Roles)).Append('>')
                  .Append(IconMarkup(child.Icon))
                  .Append("<span class=\"nav-label\">").Append(WebUtility.HtmlEncode(childLabel)).Append("</span></div>\n");
            }
            sb.Append("                        </div>\n");
            sb.Append("                    </div>\n");
        }

        return sb.ToString();
    }

    // data-roles="Manager,HR" — vai được thấy mục menu này (khối VIEW AS ở cuối sidebar lọc theo đúng
    // thuộc tính này). Không khai báo ⇒ không phát thuộc tính ⇒ mọi vai đều thấy.
    private static string RolesAttribute(IReadOnlyList<string>? roles)
    {
        if (roles == null || roles.Count == 0)
            return string.Empty;

        var labels = roles
            .Select(r => (r ?? string.Empty).Trim())
            .Where(r => r.Length > 0)
            .Take(PocRole.MaxRoles)
            .ToList();

        return labels.Count == 0
            ? string.Empty
            : " data-roles=\"" + WebUtility.HtmlEncode(string.Join(",", labels)) + "\"";
    }

    // Renders the Bootstrap Icons element for a nav item: the agent-supplied name (sanitized so it
    // can't break out of the class attribute) or DefaultIcon when none/invalid is given.
    private static string IconMarkup(string? icon) =>
        "<i class=\"bi bi-" + (SanitizeIconName(icon) ?? DefaultIcon) + "\" aria-hidden=\"true\"></i>";

    // Bootstrap Icons names are [a-z0-9-]; lower-case, drop an optional leading "bi-"/"bi ", and keep
    // only that safe charset so an agent-supplied value can never break out of the class attribute.
    // Returns null when nothing usable remains, so the caller falls back to DefaultIcon.
    private static string? SanitizeIconName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var s = raw.Trim().ToLowerInvariant();
        if (s.StartsWith("bi-", StringComparison.Ordinal) || s.StartsWith("bi ", StringComparison.Ordinal))
            s = s[3..];

        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
                sb.Append(ch);
        }

        var cleaned = sb.ToString().Trim('-');
        return cleaned.Length == 0 ? null : cleaned;
    }
}
