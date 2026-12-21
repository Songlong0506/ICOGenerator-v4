using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc.Spec;
using Xunit;

namespace ICOGenerator.Tests.Poc;

/// <summary>
/// Khối <c>gallery</c> dựng như một trang bán hàng chứ không phải một bảng xếp thành thẻ: một nút chính trên thẻ (phần
/// còn lại vào menu "…", sửa/xoá dưới "Owner only"), chỉ hiện bản ghi ở trạng thái nút chính chờ, chip lọc theo trường
/// tham chiếu lấy từ dữ liệu, giá 0 là "Free", dòng phụ là người TẠO chứ không phải người duyệt, hành động
/// <c>detail-header</c> đi vào trang sản phẩm. Kèm luật cấp màn: việc hệ thống tự làm không thành nút đầu màn.
/// Ca gốc: chợ đồ cũ nội bộ nhà máy (E2E "Factory Marketplace v4").
/// </summary>
public sealed class PocGalleryBlockTests
{
    internal static UxBlueprint Blueprint()
    {
        var listing = new UxObject
        {
            Name = "Listing",
            States = { "Pending Review", "Visible", "Sold" },
            Fields =
            {
                new UxField { Name = "Listing No", Required = true, Unique = true, System = true },
                new UxField { Name = "Title", Required = true },
                new UxField { Name = "Category", Type = UxFieldType.Reference, Reference = "Category" },
                new UxField { Name = "Price", Type = UxFieldType.Money, Format = "VND" },
                new UxField { Name = "Condition", Type = UxFieldType.Enum, Options = { "New", "Used" } },
                new UxField { Name = "Description", Type = UxFieldType.LongText },
                new UxField { Name = "Reviewed By", Type = UxFieldType.User, System = true },
                new UxField { Name = "Status", Type = UxFieldType.Enum, System = true, Options = { "Pending Review", "Visible", "Sold" } },
                new UxField { Name = "Created By", Type = UxFieldType.User, System = true }
            }
        };
        var category = new UxObject
        {
            Name = "Category", IsCatalog = true,
            Fields = { new UxField { Name = "Name", Required = true, Unique = true } }
        };
        return new UxBlueprint
        {
            Objects = { listing, category },
            Tasks =
            {
                new UxTask { Id = "T-1", Name = "Mua hàng", Object = "Listing", Kind = UxTaskKind.Transition, FromState = "Visible", ToState = "Sold", Actors = { "Employee" } },
                new UxTask { Id = "T-2", Name = "Chat với người bán", Object = "Listing", Kind = UxTaskKind.View, Actors = { "Employee" } },
                new UxTask { Id = "T-3", Name = "Gia hạn tin", Object = "Listing", Kind = UxTaskKind.Edit, Actors = { "Employee" } },
                new UxTask { Id = "T-4", Name = "Tự hết hạn tin", Object = "Listing", Kind = UxTaskKind.Transition, FromState = "Visible", ToState = "Sold", Actors = { "Hệ thống" } },
                new UxTask { Id = "T-5", Name = "Báo cáo vi phạm", Object = "Listing", Kind = UxTaskKind.Edit, Actors = { "Employee" } },
                new UxTask { Id = "T-6", Name = "Chặn từ khoá cấm", Object = "Listing", Kind = UxTaskKind.Create, Actors = { "Employee", "Hệ thống" } },
                new UxTask { Id = "T-7", Name = "Đăng tin", Object = "Listing", Kind = UxTaskKind.Create, Actors = { "Employee" } }
            },
            Screens =
            {
                new UxScreen
                {
                    Id = "S-1", Name = "Market", Pattern = UxPattern.Gallery, Object = "Listing", Audience = { "Employee" },
                    Actions =
                    {
                        new UxAction { Task = "T-7", Label = "Post Listing", Placement = UxPlacement.Toolbar, Prominence = UxProminence.Primary },
                        new UxAction { Task = "T-1", Label = "Buy Item", Placement = UxPlacement.Row, Prominence = UxProminence.Primary, WhenState = "Visible" },
                        new UxAction { Task = "T-2", Label = "Chat with Seller", Placement = UxPlacement.Row, WhenState = "Visible" },
                        new UxAction { Task = "T-3", Label = "Extend Listing", Placement = UxPlacement.Row, WhenState = "Visible" },
                        new UxAction { Task = "T-4", Label = "Auto-Expire Listing", Placement = UxPlacement.Section, WhenState = "Visible" },
                        new UxAction { Task = "T-5", Label = "Report Violation", Placement = UxPlacement.DetailHeader, WhenState = "Visible" },
                        new UxAction { Task = "T-6", Label = "Block Banned Keywords", Placement = UxPlacement.Section }
                    }
                },
                new UxScreen { Id = "S-2", Name = "Categories", Pattern = UxPattern.MasterData, Object = "Category", Audience = { "Employee" } }
            },
            Navigation =
            {
                new UxNavigation
                {
                    Role = "Employee",
                    Items = { new UxNavItem { Label = "Market", Screen = "Market" }, new UxNavItem { Label = "Categories", Screen = "Categories" } }
                }
            }
        };
    }

    internal const string Data = """
        {
          "Category": [ { "Name": "Books" }, { "Name": "Tools" } ],
          "Listing": [
            { "Listing No": "L-1", "Title": "Drill", "Category": "Tools", "Price": 300000, "Condition": "Used", "Description": "Barely used.", "Reviewed By": "Mod Ann", "Status": "Visible", "Created By": "Seller Bob" },
            { "Listing No": "L-2", "Title": "Old novel", "Category": "Books", "Price": 0, "Condition": "Used", "Description": "Free to a good home.", "Reviewed By": "Mod Ann", "Status": "Visible", "Created By": "Seller Cat" },
            { "Listing No": "L-3", "Title": "Saw", "Category": "Tools", "Price": 150000, "Condition": "New", "Description": "Waiting.", "Status": "Pending Review", "Created By": "Seller Dan" } ]
        }
        """;

    internal static PocScreenSpec Spec() =>
        PocSpecStore.Parse("{ \"schemaVersion\": 1, \"appName\": \"Market\", \"data\": " + Data +
                           ", \"screens\": [ { \"screen\": \"Market\", \"blocks\": [ { \"type\": \"gallery\", \"id\": \"items\", \"object\": \"Listing\" } ] } ] }", out var error)
        ?? throw new InvalidOperationException(error);

    private static (PocSpecRendering Rendering, IDocument Doc) Render()
    {
        var model = new PocSpecModel(Blueprint());
        var spec = Spec();
        var check = PocSpecValidator.Validate(model, spec);
        Assert.True(check.Ok, check.ToText());
        var rendering = PocSpecRenderer.Render(model, spec);
        return (rendering, new HtmlParser().ParseDocument("<!doctype html><html><body>" + rendering.Content + "</body></html>"));
    }

    private static IElement Card(IDocument doc, string id) => doc.QuerySelector($".gal-card[data-id=\"{id}\"]")!;

    [Fact]
    public void Card_ShowsOneMainButton_TheRestInTheMoreMenu_EditUnderOwnerOnly()
    {
        var (_, doc) = Render();
        var card = Card(doc, "L-1");
        var direct = card.QuerySelectorAll(".gal-actions > [data-poc-action]").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(new[] { "Buy Item" }, direct);

        var menu = card.QuerySelector(".gal-actions .gal-more")!;
        Assert.False(menu.HasAttribute("hidden"));
        var items = menu.QuerySelectorAll(".dropdown-menu [data-poc-action]").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(new[] { "Chat with Seller", "Extend Listing" }, items);
        Assert.Equal("Extend Listing", menu.QuerySelector(".gal-owner [data-poc-action]")!.TextContent.Trim());
        Assert.NotNull(menu.QuerySelector(".gal-owner-head .dropdown-header"));
    }

    [Fact]
    public void OnlyRecordsInTheStateTheMainButtonWaitsFor_AreShown_ASwitchRevealsTheRest()
    {
        var (_, doc) = Render();
        Assert.False(Card(doc, "L-1").HasAttribute("hidden"));
        Assert.False(Card(doc, "L-2").HasAttribute("hidden"));
        Assert.True(Card(doc, "L-3").HasAttribute("hidden")); // Pending Review: người mua không thấy
        Assert.Equal("2 Listings", doc.QuerySelector(".gal-count")!.TextContent);
        Assert.NotNull(doc.QuerySelector(".gal-bar [data-gal-all]"));
        Assert.Contains("\"live\":[\"Visible\"]", doc.QuerySelector(".gallery")!.GetAttribute("data-gallery"));
    }

    [Fact]
    public void ReferenceFacet_TakesItsChipsFromTheData_AndTintsTheCoverByGroup()
    {
        var (_, doc) = Render();
        var chips = doc.QuerySelectorAll(".gal-chip").Select(c => c.TextContent).ToList();
        Assert.Equal(new[] { "All", "Tools", "Books" }, chips);
        Assert.Contains($"gal-tone-{ICOGenerator.Services.Poc.Spec.Blocks.PocGalleryBlock.Tone("Tools")}", Card(doc, "L-1").QuerySelector(".gal-cover")!.ClassName);
    }

    [Fact]
    public void ZeroPrice_ShowsFree_AndTheCardLineIsTheCreatorNotTheReviewer()
    {
        var (_, doc) = Render();
        var free = Card(doc, "L-2").QuerySelector(".gal-price")!;
        Assert.Equal("Free", free.TextContent);
        Assert.Contains("is-free", free.ClassName);

        var meta = Card(doc, "L-1").QuerySelector(".gal-meta")!.TextContent;
        Assert.Contains("Seller Bob", meta);
        Assert.DoesNotContain("Mod Ann", meta);
    }

    [Fact]
    public void DetailHeaderActions_GoToTheItemPage_NotTheScreenHead()
    {
        var (_, doc) = Render();
        var detail = doc.QuerySelector(".gallery .gal-detail-actions")!;
        Assert.True(detail.HasAttribute("hidden"));
        Assert.Contains("Report Violation", detail.TextContent);
        Assert.DoesNotContain("Report Violation", doc.QuerySelector(".page-actions")!.TextContent);
    }

    [Fact]
    public void SystemWork_IsARunsAutomaticallyNote_NotAButton()
    {
        var (_, doc) = Render();
        var head = doc.QuerySelector("[data-view=\"Market\"] .page-actions")!;
        Assert.Equal(new[] { "Post Listing" }, head.QuerySelectorAll("[data-poc-action]").Select(b => b.TextContent.Trim()).ToArray());

        var rules = doc.QuerySelector("[data-view=\"Market\"] .auto-rules")!;
        Assert.Equal(new[] { "T-4", "T-6" }, rules.QuerySelectorAll(".auto-rule").Select(r => r.GetAttribute("data-poc-rule")).ToArray());
        Assert.Contains("Auto-Expire Listing", rules.TextContent);
        Assert.Contains("on Visible", rules.TextContent);
        Assert.Null(doc.QuerySelector("button[data-poc-action=\"T-4\"]"));
        Assert.Null(doc.QuerySelector("button[data-poc-action=\"T-6\"]"));
    }

    // ---- So với Shopee/Lazada (E2E "Factory Marketplace v5"): giá tặng, sắp xếp, nút của chủ tin, dải luật gập ----

    /// <summary>Bản thiết kế thêm cờ "Is Free", ngày đăng và một việc đổi trạng thái chỉ người đăng làm (Resubmit).</summary>
    private static (IDocument Doc, IElement Gallery) RenderShop()
    {
        var blueprint = Blueprint();
        var listing = blueprint.Objects[0];
        listing.Fields.Add(new UxField { Name = "Is Free", Type = UxFieldType.Bool });
        listing.Fields.Add(new UxField { Name = "Created At", Type = UxFieldType.DateTime, System = true });
        blueprint.Tasks.Add(new UxTask { Id = "T-8", Name = "Sửa tin và gửi duyệt lại", Object = "Listing", Kind = UxTaskKind.Transition, FromState = "Visible", ToState = "Pending Review", Actors = { "Employee" } });
        blueprint.Screens[0].Actions.Add(new UxAction { Task = "T-8", Label = "Resubmit Listing", Placement = UxPlacement.Row, WhenState = "Visible" });
        var data = Data
            .Replace("\"Price\": 0,", "\"Is Free\": true,")
            .Replace("\"Created By\": \"Seller Bob\"", "\"Created By\": \"Seller Bob\", \"Created At\": \"2026-12-01T08:00\"")
            .Replace("\"Created By\": \"Seller Cat\"", "\"Created By\": \"Seller Cat\", \"Created At\": \"2026-12-05T08:00\"");
        var spec = PocSpecStore.Parse("{ \"schemaVersion\": 1, \"appName\": \"Market\", \"data\": " + data +
                                      ", \"screens\": [ { \"screen\": \"Market\", \"blocks\": [ { \"type\": \"gallery\", \"id\": \"items\", \"object\": \"Listing\" } ] } ] }", out var error)
                   ?? throw new InvalidOperationException(error);
        var model = new PocSpecModel(blueprint);
        var check = PocSpecValidator.Validate(model, spec);
        Assert.True(check.Ok, check.ToText());
        var doc = new HtmlParser().ParseDocument("<!doctype html><html><body>" + PocSpecRenderer.Render(model, spec).Content + "</body></html>");
        return (doc, doc.QuerySelector(".gallery")!);
    }

    [Fact]
    public void FreeFlag_ShowsFree_EvenWithNoPrice_AndSortsAsZero()
    {
        var (doc, _) = RenderShop();
        var giveaway = Card(doc, "L-2");
        Assert.Equal("Free", giveaway.QuerySelector(".gal-price.is-free")!.TextContent);
        Assert.Equal("0", giveaway.GetAttribute("data-price"));
        Assert.Equal("300000", Card(doc, "L-1").GetAttribute("data-price"));
    }

    [Fact]
    public void Grid_HasASortBy_NewestWhenThereIsAPostedDate_PriceWhenThereIsAPrice()
    {
        var (doc, gallery) = RenderShop();
        var sort = gallery.QuerySelector(".gal-bar select[data-gal-sort]")!;
        Assert.Equal(new[] { "", "newest", "price-asc", "price-desc" }, sort.QuerySelectorAll("option").Select(o => o.GetAttribute("value")).ToArray());
        Assert.Equal("2026-12-05T08:00", Card(doc, "L-2").GetAttribute("data-posted"));
        Assert.Equal(new[] { "0", "1", "2" }, gallery.QuerySelectorAll(".gal-card").Select(c => c.GetAttribute("data-order")).ToArray());
        Assert.Contains("\"posted\":", gallery.GetAttribute("data-gallery"));
        Assert.Contains("\"free\":", gallery.GetAttribute("data-gallery"));
    }

    [Fact]
    public void StatusChangeOnlyThePosterDoes_GoesUnderOwnerOnly_NotNextToTheBuyerButtons()
    {
        var (doc, _) = RenderShop();
        var menu = Card(doc, "L-1").QuerySelector(".gal-more .dropdown-menu")!;
        Assert.NotNull(menu.QuerySelector(".gal-owner [data-poc-action=\"T-8\"]"));
        Assert.NotNull(menu.QuerySelector(".gal-owner [data-poc-action=\"T-3\"]"));
        Assert.Null(menu.QuerySelector(".gal-owner [data-poc-action=\"T-2\"]"));
        Assert.Null(doc.QuerySelector(".gal-owner [data-poc-action=\"T-1\"]"));
    }

    [Fact]
    public void RunsAutomatically_IsFoldedToOnePill_WithTheRuleCount()
    {
        var (_, doc) = Render();
        var rules = doc.QuerySelector("[data-view=\"Market\"] details.auto-rules")!;
        Assert.False(rules.HasAttribute("open"));
        Assert.Equal("2", rules.QuerySelector("summary .auto-rules-count")!.TextContent);
        Assert.Equal(2, rules.QuerySelectorAll(".auto-rules-list .auto-rule").Length);
    }

    [Fact]
    public void DateTime_ShowsWithoutTheMachineT()
    {
        var field = new UxField { Name = "Created At", Type = UxFieldType.DateTime };
        Assert.Equal("2026-12-17 06:00", PocSpecModel.Display(field, "2026-12-17T06:00"));
        Assert.Equal("2026-12-17", PocSpecModel.Display(field, "2026-12-17"));
    }
}
