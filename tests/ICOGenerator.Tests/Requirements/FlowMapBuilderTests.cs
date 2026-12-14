using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// FlowMapBuilder là CHỐT CHẶN TẤT ĐỊNH trên lời model của lượt ráp luồng (FlowMapDraftService). Test nhắm đúng
// các đường hỏng đã biết chứ không nhắm độ phủ:
//  • luồng một bước / trùng tên bị loại, bước thiếu vai nhận vai chủ luồng;
//  • vượt trần thì cắt luồng CHÍNH, không bao giờ cắt ngoại lệ trước;
//  • ráp lại không làm mất cờ "làm ngoài phần mềm" mà lượt thiết kế đã đặt (CarryOver);
//  • bảng lưu từ thời người dùng còn chốt bảng (bước "included": false) đọc ra KHÔNG có bước đã bỏ.
public class FlowMapBuilderTests
{
    private static FlowDraftRow Flow(string name, string kind, string role, params (string Actor, string Action, string Outcome)[] steps)
        => new()
        {
            Name = name,
            Kind = kind,
            Role = role,
            Steps = steps.Select(s => new FlowDraftStep { Actor = s.Actor, Action = s.Action, Outcome = s.Outcome }).ToList()
        };

    [Fact]
    public void Build_DropsSingleStepAndDuplicateFlows()
    {
        var rows = FlowMapBuilder.Build(new[]
        {
            Flow("Mượn tủ", FlowKind.Happy, "Employee", ("Employee", "Gửi yêu cầu mượn tủ", ""), ("FCM", "Cấp tủ", "Tủ chuyển sang Assigned")),
            Flow("Chỉ một bước", FlowKind.Happy, "FCM", ("FCM", "Xem danh sách tủ", "")),
            Flow("mượn tủ", FlowKind.Happy, "Employee", ("Employee", "Bản trùng tên", ""), ("FCM", "Cấp tủ", ""))
        });

        var flow = Assert.Single(rows);
        Assert.Equal("Mượn tủ", flow.Name);
        Assert.Equal(2, flow.Steps.Count);
    }

    [Fact]
    public void Build_FallsBackToTheFlowRoleForStepsWithoutAnActor()
    {
        var rows = FlowMapBuilder.Build(new[]
        {
            Flow("Trả tủ", FlowKind.Happy, "Employee", ("", "Bấm trả tủ", ""), ("FCM", "Xác nhận đã thu hồi", ""))
        });

        Assert.Equal("Employee", rows[0].Steps[0].Actor);
    }

    [Fact]
    public void Build_PutsMainFlowsFirst_AndNeverDropsExceptionsToFitTheCap()
    {
        var proposed = new List<FlowDraftRow>
        {
            Flow("Ngoại lệ 1", FlowKind.Exception, "FCM", ("FCM", "Từ chối yêu cầu", ""), ("Employee", "Sửa rồi gửi lại", ""))
        };
        for (var i = 1; i <= FlowMapBuilder.MaxFlows; i++)
            proposed.Add(Flow($"Luồng chính {i}", FlowKind.Happy, "Employee", ("Employee", $"Bước A{i}", ""), ("FCM", $"Bước B{i}", "")));

        var rows = FlowMapBuilder.Build(proposed);

        Assert.Equal(FlowMapBuilder.MaxFlows, rows.Count);
        Assert.Equal(FlowKind.Happy, rows[0].Kind);
        Assert.Equal("Ngoại lệ 1", rows[^1].Name);
    }

    [Fact]
    public void Build_KeepsTriggerOnlyOnExceptionFlows()
    {
        var happy = Flow("Mượn tủ", FlowKind.Happy, "Employee", ("Employee", "Gửi yêu cầu", ""), ("FCM", "Cấp tủ", ""));
        happy.Trigger = "khi cần tủ";
        var exception = Flow("Tủ hỏng", FlowKind.Exception, "Employee", ("Employee", "Báo hỏng", ""), ("FCM", "Đổi tủ khác", ""));
        exception.Trigger = "khi tủ không khoá được";

        var rows = FlowMapBuilder.Build(new[] { happy, exception });

        Assert.Equal(string.Empty, rows[0].Trigger);
        Assert.Equal("khi tủ không khoá được", rows[1].Trigger);
    }

    [Fact]
    public void Build_ReturnsEmptyWhenNothingIsUsable()
    {
        Assert.Empty(FlowMapBuilder.Build(null));
        Assert.Empty(FlowMapBuilder.Build(new[] { Flow("", FlowKind.Happy, "FCM", ("FCM", "A", ""), ("FCM", "B", "")) }));
    }

    [Fact]
    public void Build_CarriesTheOutsideSoftwareFlagOverToStepsWithTheSameWording()
    {
        var previous = FlowMapBuilder.Build(new[]
        {
            Flow("Nhận file lương", FlowKind.Happy, "HR", ("HR", "Gửi file lương qua email", ""), ("Payroll", "Nhập file lương", ""))
        });
        previous[0].Steps[0].OutsideSoftware = true;
        previous[0].Steps[0].OutsideReason = "HR gửi qua email";

        var redrafted = FlowMapBuilder.Build(new[]
        {
            Flow("Nhận file lương", FlowKind.Happy, "HR",
                ("HR", "  gửi file lương qua EMAIL ", ""),
                ("Payroll", "Nhập file lương vào ứng dụng", ""))
        }, previous);

        Assert.True(redrafted[0].Steps[0].OutsideSoftware);
        Assert.Equal("HR gửi qua email", redrafted[0].Steps[0].OutsideReason);
        // Bước đổi chữ thì mất cờ: lượt danh mục tác vụ kế tiếp phải xét lại nó.
        Assert.False(redrafted[0].Steps[1].OutsideSoftware);
    }

    [Fact]
    public void Parse_DropsStepsTheUserRejectedOnALegacyConfirmedTable()
    {
        const string legacy = """
            [{"Name":"Mượn tủ","Kind":"main","Role":"Employee","AddedByUser":false,"Steps":[
              {"Actor":"Employee","Action":"Gửi yêu cầu","Outcome":"","Included":true},
              {"Actor":"Manager","Action":"Duyệt yêu cầu","Outcome":"","Included":false},
              {"Actor":"FCM","Action":"Cấp tủ","Outcome":"","Included":true}]}]
            """;

        var flow = Assert.Single(FlowMapBuilder.Parse(legacy));

        Assert.Equal(new[] { "Gửi yêu cầu", "Cấp tủ" }, flow.Steps.Select(s => s.Action));
        Assert.Equal(new[] { "Gửi yêu cầu", "Cấp tủ" }, UxInventoryBuilder.FlowSteps(legacy).Select(s => s.Action));
        Assert.DoesNotContain("Duyệt yêu cầu", FlowMapBuilder.RenderBlock(legacy));
    }

    [Fact]
    public void FlowSteps_LeavesOutStepsDoneOutsideTheSoftware()
    {
        var json = FlowMapBuilder.Serialize(FlowMapBuilder.Build(new[]
        {
            Flow("Nhận file lương", FlowKind.Happy, "HR", ("HR", "Gửi file lương qua email", ""), ("Payroll", "Nhập file lương", ""))
        }));
        json = FlowMapBuilder.MarkOutsideSoftware(json, new[] { new UxOutsideStep { Step = "Gửi file lương qua email", Reason = "email" } })!;

        Assert.Equal(new[] { "Nhập file lương" }, UxInventoryBuilder.FlowSteps(json).Select(s => s.Action));
        Assert.Contains("[NGOÀI PHẦN MỀM — email]", FlowMapBuilder.RenderBlock(json));
    }

    [Fact]
    public void RenderBlock_IsNullWithoutATable_AndCarriesNoHeader()
    {
        Assert.Null(FlowMapBuilder.RenderBlock(null));

        var json = FlowMapBuilder.Serialize(FlowMapBuilder.Build(new[]
        {
            Flow("Mượn tủ", FlowKind.Happy, "Employee", ("Employee", "Gửi yêu cầu", ""), ("FCM", "Cấp tủ", "Tủ chuyển sang Assigned"))
        }));
        var block = FlowMapBuilder.RenderBlock(json)!;

        // Tiêu đề là việc của từng tầng đọc (lượt chat gắn nhãn "BA tổng hợp — không phải lời người dùng").
        Assert.DoesNotContain("CHỐT", block);
        Assert.Contains("* Mượn tủ", block);
        Assert.Contains("FCM: Cấp tủ ⇒ Tủ chuyển sang Assigned", block);
    }

    [Fact]
    public void Serialize_GiuNguyenTiengVietVaDocLaiDuocCaBanCuEscape()
    {
        var rows = new List<FlowMapRow>
        {
            new()
            {
                Name = "Thu hồi tủ của nhân viên nghỉ việc",
                Kind = FlowKind.Happy,
                Role = "FCM",
                Steps =
                {
                    new FlowMapStep { Actor = "FCM", Action = "Đi thu hồi tủ" },
                    new FlowMapStep { Actor = "FCM", Action = "Xác nhận tủ sẵn sàng", Outcome = "Tủ chuyển sang Available" }
                }
            }
        };

        var json = FlowMapBuilder.Serialize(rows);

        Assert.Contains("\"Name\":\"Thu hồi tủ của nhân viên nghỉ việc\"", json);
        Assert.DoesNotContain("\\u", json);

        // Bản đã lưu kiểu cũ (escape \uXXXX) phải đọc ra đúng cùng dữ liệu — không cần migration.
        var legacy = JsonSerializer.Serialize(rows);
        Assert.Contains("\\u", legacy);
        Assert.Equal(FlowMapBuilder.Parse(json)[0].Name, FlowMapBuilder.Parse(legacy)[0].Name);
        Assert.Equal(FlowMapBuilder.RenderBlock(json), FlowMapBuilder.RenderBlock(legacy));
    }
}
