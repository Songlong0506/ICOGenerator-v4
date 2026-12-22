using ICOGenerator.Application.Documents;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

// Người duyệt soát Database Design ngay trên khung xem trước: bảng Markdown phải thành bảng thật, còn nội dung
// do model viết thì không được chạy thành mã trong trang.
public class MarkdownPreviewTests
{
    [Fact]
    public void RenderMarkdown_TurnsPipeTablesIntoRealTables()
    {
        var html = GetDocumentPreviewQuery.RenderMarkdown("## Database Design\n\n| Column | Type |\n|---|---|\n| Id | int |\n");

        Assert.Contains("<h2", html);
        Assert.Contains("<table>", html);
        Assert.Contains("<td>Id</td>", html);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("a <img src=x onerror=alert(1)> b")]
    public void RenderMarkdown_ShowsRawHtmlAsText(string markdown)
    {
        var html = GetDocumentPreviewQuery.RenderMarkdown(markdown);

        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;", html);
    }

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JaVaScRiPt:alert(1))")]
    [InlineData("[x][r]\n\n[r]: javascript:alert(1)")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("![x](https://example.com/track.png)")]
    public void RenderMarkdown_DropsUnsafeLinkTargets(string markdown)
    {
        var html = GetDocumentPreviewQuery.RenderMarkdown(markdown);

        Assert.DoesNotContain("href=\"javascript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("src=\"https", html);
    }

    [Fact]
    public void RenderMarkdown_KeepsWebLinks() =>
        Assert.Contains("href=\"https://example.com\"", GetDocumentPreviewQuery.RenderMarkdown("[x](https://example.com)"));
}
