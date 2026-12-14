using AngleSharp.Dom;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Làm sạch HTML của khối <c>custom</c> — lối thoát cho thứ khối chuẩn không diễn tả được. Khối tự do vẫn là
/// một phần của vùng nội dung do bộ dựng giữ, nên nó không được phá cấu trúc: không script (logic đi vùng
/// script), không thuộc tính <c>on*</c>, không lồng một <c>page-view</c> khác, không trùng id của shell.
/// </summary>
public static class PocSpecHtml
{
    public static string Sanitize(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;
        var doc = PocDom.Parse("<body>" + html + "</body>");
        var body = doc.Body!;
        foreach (var el in body.QuerySelectorAll("script, section.page-view, link, meta, base, iframe").ToList())
            el.Remove();
        foreach (var el in body.QuerySelectorAll("*"))
        {
            foreach (var attr in el.Attributes.ToList())
            {
                var name = attr.Name.ToLowerInvariant();
                var value = attr.Value.Trim().ToLowerInvariant();
                if (name.StartsWith("on", StringComparison.Ordinal)
                    || ((name is "href" or "src" or "action" or "formaction") && value.StartsWith("javascript:", StringComparison.Ordinal)))
                    el.RemoveAttribute(attr.Name);
            }
            if (el.Id is { } id && PocSpecValidator.ShellIds.Contains(id))
                el.RemoveAttribute("id");
        }
        return body.InnerHtml;
    }
}
