using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc.Spec;
using Xunit;

namespace ICOGenerator.Tests.Poc;

/// <summary>
/// Khối <c>list-detail</c> dựng như trang đơn hàng của một chợ (Shopee/Lazada): dòng của danh sách hẹp chỉ còn menu
/// "…", khung chi tiết chở mọi hành động của bản ghi đang chọn; trường trống ẩn sau "Show N empty fields"; tham chiếu
/// ghi bằng MÃ hệ thống hiện tên bản ghi đích. Ca gốc: danh sách đơn giữ hàng của chợ nội bộ (E2E "Factory Marketplace
/// v5") — nút dài bị cắt ở mép bảng, cột Listing chỉ có LST-001, khung chi tiết mười dòng "–".
/// </summary>
public sealed class PocListDetailBlockTests
{
    private static UxBlueprint Blueprint()
    {
        var item = new UxObject
        {
            Name = "Item",
            Fields =
            {
                new UxField { Name = "Item No", Required = true, Unique = true, System = true },
                new UxField { Name = "Title", Required = true }
            }
        };
        var shift = new UxObject
        {
            Name = "Shift", IsCatalog = true,
            Fields =
            {
                new UxField { Name = "Name", Required = true, Unique = true },
                new UxField { Name = "Start Time" }
            }
        };
        var order = new UxObject
        {
            Name = "Order",
            States = { "Pending", "Confirmed" },
            Fields =
            {
                new UxField { Name = "Order No", Required = true, Unique = true, System = true },
                new UxField { Name = "Item", Type = UxFieldType.Reference, Reference = "Item" },
                new UxField { Name = "Shift", Type = UxFieldType.Reference, Reference = "Shift" },
                new UxField { Name = "Confirmed At", Type = UxFieldType.DateTime, System = true },
                new UxField { Name = "Status", Type = UxFieldType.Enum, System = true, Options = { "Pending", "Confirmed" } }
            }
        };
        return new UxBlueprint
        {
            Objects = { item, shift, order },
            Tasks =
            {
                new UxTask { Id = "T-1", Name = "Xác nhận đơn", Object = "Order", Kind = UxTaskKind.Transition, FromState = "Pending", ToState = "Confirmed", Actors = { "Seller" } },
                new UxTask { Id = "T-2", Name = "Xem chat", Object = "Order", Kind = UxTaskKind.View, Actors = { "Seller" } },
                new UxTask { Id = "T-3", Name = "Tra cứu đơn", Object = "Order", Kind = UxTaskKind.Browse, Actors = { "Seller" } }
            },
            Screens =
            {
                new UxScreen
                {
                    Id = "S-1", Name = "Orders", Pattern = UxPattern.ListDetail, Object = "Order", Audience = { "Seller" },
                    Actions =
                    {
                        new UxAction { Task = "T-1", Label = "Confirm Order", Placement = UxPlacement.Row, Prominence = UxProminence.Primary, WhenState = "Pending" },
                        new UxAction { Task = "T-2", Label = "View Deal Chat", Placement = UxPlacement.Row }
                    }
                }
            },
            Navigation = { new UxNavigation { Role = "Seller", Items = { new UxNavItem { Label = "Orders", Screen = "Orders" } } } }
        };
    }

    private const string Data = """
        {
          "Item": [ { "Item No": "IT-001", "Title": "Folding bike" } ],
          "Shift": [ { "Name": "Shift 1 (06:00-14:00)", "Start Time": "06:00" } ],
          "Order": [
            { "Order No": "OD-1", "Item": "IT-001", "Shift": "Shift 1 (06:00-14:00)", "Status": "Pending" },
            { "Order No": "OD-2", "Item": "IT-001", "Shift": "Shift 1 (06:00-14:00)", "Confirmed At": "2026-12-10T09:00", "Status": "Confirmed" } ]
        }
        """;

    private static IDocument Render()
    {
        var model = new PocSpecModel(Blueprint());
        var spec = PocSpecStore.Parse("{ \"schemaVersion\": 1, \"appName\": \"Shop\", \"data\": " + Data +
                                      ", \"screens\": [ { \"screen\": \"Orders\", \"blocks\": [ { \"type\": \"list-detail\", \"id\": \"orders\", \"object\": \"Order\", \"columns\": [\"Order No\", \"Item\", \"Status\"] } ] } ] }", out var error)
                   ?? throw new InvalidOperationException(error);
        var check = PocSpecValidator.Validate(model, spec);
        Assert.True(check.Ok, check.ToText());
        return new HtmlParser().ParseDocument("<!doctype html><html><body>" + PocSpecRenderer.Render(model, spec).Content + "</body></html>");
    }

    [Fact]
    public void Row_KeepsItsActionsInOneMoreMenu_ThePanelCarriesThemAsButtons()
    {
        var doc = Render();
        var row = doc.QuerySelector(".split-list tbody tr[data-id]")!;
        Assert.Empty(row.QuerySelectorAll("td:last-child > [data-poc-action]"));
        Assert.Equal(new[] { "T-1", "T-2" }, row.QuerySelectorAll(".dropdown-menu [data-poc-action]").Select(b => b.GetAttribute("data-poc-action")).Order().ToArray());
        var template = new HtmlParser().ParseFragment(doc.QuerySelector(".split-list template[data-poc-row-actions]")!.InnerHtml, doc.Body!);
        Assert.Contains(template.OfType<IElement>(), e => e.QuerySelector(".dropdown-menu [data-poc-action=\"T-1\"]") != null);

        var panel = doc.QuerySelector(".split-detail .split-detail-actions")!;
        var confirm = panel.QuerySelector("[data-poc-action=\"T-1\"]")!;
        Assert.Contains("btn-primary", confirm.ClassName);
        Assert.False(confirm.HasAttribute("hidden"));
        Assert.NotNull(panel.QuerySelector("[data-poc-action=\"T-2\"]"));
    }

    [Fact]
    public void MoreMenu_IsHidden_WhenNothingInItAppliesToTheRowState()
    {
        var blueprint = Blueprint();
        blueprint.Screens[0].Actions.RemoveAll(a => a.Task == "T-2");
        var model = new PocSpecModel(blueprint);
        var spec = PocSpecStore.Parse("{ \"schemaVersion\": 1, \"appName\": \"Shop\", \"data\": " + Data +
                                      ", \"screens\": [ { \"screen\": \"Orders\", \"blocks\": [ { \"type\": \"list-detail\", \"id\": \"orders\", \"object\": \"Order\" } ] } ] }", out _)!;
        var doc = new HtmlParser().ParseDocument("<!doctype html><html><body>" + PocSpecRenderer.Render(model, spec).Content + "</body></html>");
        Assert.False(doc.QuerySelector(".split-list tr[data-id=\"OD-1\"] .dropdown")!.HasAttribute("hidden"));
        Assert.True(doc.QuerySelector(".split-list tr[data-id=\"OD-2\"] .dropdown")!.HasAttribute("hidden"));
    }

    [Fact]
    public void EmptyFields_WaitBehindAToggle()
    {
        var doc = Render();
        var kv = doc.QuerySelector(".split-detail dl.kv")!;
        Assert.Equal(2, kv.QuerySelectorAll(".kv-empty").Length); // dt + dd of "Confirmed At"
        Assert.Equal("kv-empty", kv.QuerySelector("dd[data-field=\"confirmedAt\"]")!.ClassName);
        var toggle = kv.NextElementSibling!;
        Assert.True(toggle.HasAttribute("data-kv-toggle"));
        Assert.False(toggle.HasAttribute("hidden"));
        Assert.Equal("Show 1 empty field", toggle.TextContent);
    }

    [Fact]
    public void ReferenceWrittenAsASystemCode_ShowsTheRecordName_APeopleTypedKeyStaysAsIs()
    {
        var doc = Render();
        var cell = doc.QuerySelector(".split-list tr[data-id=\"OD-1\"] .ref-cell")!;
        Assert.Equal("Folding bike", cell.FirstChild!.TextContent);
        Assert.Equal("IT-001", cell.QuerySelector(".ref-key")!.TextContent);
        Assert.Equal("Shift 1 (06:00-14:00)", doc.QuerySelector(".split-detail dd[data-field=\"shift\"]")!.TextContent);
    }
}
