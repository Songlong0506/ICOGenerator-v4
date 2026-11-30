using System.Net;
using System.Text;

namespace ICOGenerator.Services.Artifacts;

/// <summary>
/// Single source of truth for the POC content region; both workspace seeding (AgentTaskWorker)
/// and in-place editing (WorkspaceTools.SetPocContent) go through here so the markers can't drift
/// apart — that drift was the original cause of the "poc-demo.html identical to template" bug.
/// </summary>
public static class PocTemplate
{
    public const string MockupRelativePath = "04_Implementation/poc-demo.html";

    /// <summary>Must match the literal line in Prompts/Design/poc-template.html.</summary>
    public const string StartMarker = "<!-- POC_CONTENT_START : replace everything below with the feature UI -->";
    public const string EndMarker = "<!-- POC_CONTENT_END -->";

    public const string Placeholder = "<!-- POC_CONTENT -->";

    /// <summary>
    /// Second marked region: the POC page-logic script (business-rule behaviour — computed values,
    /// sign/state flows, role simulation), written only via SetPocScript/AppendPocScript. Lives AFTER
    /// the shell script so the shell hooks (window.pocToast / window.pocNavigate) already exist when
    /// it runs. Must match the literal lines in Prompts/Design/poc-template.html.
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
    /// Removes the leading developer-agent instruction block — the big comment between the DOCTYPE and the
    /// opening &lt;html&gt; tag that older versions of poc-template.html carried (the current template has none;
    /// demos seeded from the old one still do, and they are served through here). That block is guidance for
    /// the LLM authoring the POC and must never reach the browser: it carries literal &lt;script&gt; text and the marker names, so if the
    /// comment is ever disturbed (a re-emit, an encoding slip, a stray early "--&gt;") its instructions leak
    /// onto the page as raw text — the "(POC_SCRIPT_START/END) holds ONE …" garbage instead of the POC.
    /// It strips by anchors (keep the DOCTYPE, drop everything up to &lt;html&gt;), NOT by matching the comment,
    /// so it works even when the comment itself is malformed. Idempotent, and returns the input unchanged
    /// when there is no &lt;html&gt; tag to anchor on (or the document already starts with it).
    /// </summary>
    public static string StripDeveloperGuide(string html)
    {
        if (string.IsNullOrEmpty(html))
            return html;

        var htmlIdx = html.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
        if (htmlIdx <= 0)
            return html; // no <html>, or it's already the first tag — nothing before it to strip

        // Keep a DOCTYPE that sits before <html> (so the page never falls into quirks mode), and drop
        // only the block between it and <html>.
        var doctypeIdx = html.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
        if (doctypeIdx >= 0 && doctypeIdx < htmlIdx)
        {
            var doctypeEnd = html.IndexOf('>', doctypeIdx);
            if (doctypeEnd >= 0 && doctypeEnd < htmlIdx)
                return html[..(doctypeEnd + 1)] + "\n" + html[htmlIdx..];
        }

        // No usable DOCTYPE before <html>: drop whatever precedes <html> outright.
        return html[htmlIdx..];
    }

    /// <summary>
    /// Script tag injected when the POC is served in REVIEW mode (Projects/Mockup?review=1, embedded by
    /// the PocReview page): loads the pin-comment annotator that talks to the parent page via postMessage.
    /// A static-file URL (not inline) so the script stays cacheable and editable like any other wwwroot
    /// asset; static files need no auth, so the opaque-origin sandboxed document can still fetch it.
    /// </summary>
    public const string AnnotatorScriptTag = "<script src=\"/js/poc-annotator.js\" defer></script>";

    /// <summary>
    /// Appends the review annotator script just before &lt;/body&gt; (or at the end when the generated
    /// HTML has no closing body tag). Injected ONLY at serve time in review mode — the file on disk and
    /// the normal Mockup view stay untouched, so the annotator can never leak into the delivered POC.
    /// </summary>
    public static string InjectAnnotator(string html)
    {
        if (string.IsNullOrEmpty(html))
            return html;

        var bodyIdx = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return bodyIdx < 0
            ? html + "\n" + AnnotatorScriptTag
            : html[..bodyIdx] + AnnotatorScriptTag + "\n" + html[bodyIdx..];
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
    /// inside the code is escaped so it can't terminate the element early). When the file predates the
    /// script region (a workspace seeded from an older template), the whole region is grafted in just
    /// before &lt;/body&gt; so SetPocScript keeps working without re-seeding the demo. Returns the input
    /// unchanged when the script is blank, or null when there is neither a region nor a &lt;/body&gt;.
    /// </summary>
    public static string? ReplaceScript(string current, string script)
    {
        var js = NormalizeScript(script);
        if (js.Length == 0)
            return current;

        if (TryLocateRegion(current, ScriptStartMarker, ScriptEndMarker, out var afterStart, out var endIdx))
            return current[..afterStart] + ScriptBlock(js) + current[endIdx..];

        var bodyIdx = current.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (bodyIdx < 0)
            return null;

        return current[..bodyIdx]
            + "    " + ScriptStartMarker + ScriptBlock(js) + ScriptEndMarker + "\n"
            + current[bodyIdx..];
    }

    /// <summary>
    /// Appends <paramref name="addition"/> to the END of the script already in the POC_SCRIPT region,
    /// so long page logic can be delivered across several small calls (same reason AppendContent
    /// exists: one big call gets cut off at the token limit). Chunks share one &lt;script&gt; element
    /// and run in order. On an empty region (or a file without one) this behaves like ReplaceScript.
    /// </summary>
    public static string? AppendScript(string current, string addition)
    {
        var js = NormalizeScript(addition);
        if (js.Length == 0)
            return current;

        if (!TryLocateRegion(current, ScriptStartMarker, ScriptEndMarker, out var afterStart, out var endIdx))
            return ReplaceScript(current, addition); // no region yet: also covers the pre-region fallback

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
    /// Line ranges (1-based, inclusive) of the shell's own &lt;style&gt; and inline shell &lt;script&gt; in a POC
    /// file — together ~165 KB of the ~175 KB shell. The file tools (ReadFile / SearchInFiles) fold them away
    /// for the agent: it may not edit them (FixPocAndAudit only touches the two marked regions), and a search
    /// for "modal" or "pocNavigate" otherwise returns shell lines that crowd the feature's own lines out of the
    /// result cap. Everything else — sidebar/menu, topbar, popups, both marked regions — stays visible, since a
    /// revision may legitimately change the menu. Empty when <paramref name="html"/> is not a POC (no content
    /// marker) or the blocks cannot be located; callers then show the file unchanged.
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

        // The shell <style> sits in <head>, before the content region.
        var styleOpen = IndexOfLeadingTag(html, "<style", 0);
        if (styleOpen >= 0 && styleOpen < contentStart)
        {
            var styleClose = html.IndexOf("</style>", styleOpen, StringComparison.OrdinalIgnoreCase);
            if (styleClose >= 0 && styleClose < contentStart)
                blocks.Add(new PocShellBlock(LineOf(html, styleOpen), LineOf(html, styleClose), "shell <style>"));
        }

        // The shell script is the first attribute-less <script> after the content region (the Bootstrap
        // bundle before it has a src) — and it must not be the POC_SCRIPT region's own <script>.
        var scriptOpen = IndexOfLeadingTag(html, "<script>", contentEnd);
        var pageScript = html.IndexOf(ScriptStartMarker, contentEnd, StringComparison.Ordinal);
        if (scriptOpen >= 0 && (pageScript < 0 || scriptOpen < pageScript))
        {
            var scriptClose = html.IndexOf("</script>", scriptOpen, StringComparison.OrdinalIgnoreCase);
            if (scriptClose >= 0 && (pageScript < 0 || scriptClose < pageScript))
                blocks.Add(new PocShellBlock(LineOf(html, scriptOpen), LineOf(html, scriptClose), "shell <script>"));
        }

        return blocks;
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

        return js.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase);
    }

    // Shell customization (App Name, browser title, breadcrumb, left nav) — these live OUTSIDE the
    // POC_CONTENT markers, the parts the dev agent never touched (why POCs kept showing "App Name"
    // and the template menu). Anchors are literal markup from poc-template.html; a missing anchor or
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

    // Sidebar icons come from Bootstrap Icons, which the shell loads once via a <link> in <head>, so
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
