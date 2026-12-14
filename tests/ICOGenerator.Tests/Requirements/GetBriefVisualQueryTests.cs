using ICOGenerator.Application.Requirements;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Localization;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Tab "Trực quan" của popup Product Brief: thẻ màn hình + timeline luồng dựng từ ẢNH CHỤP bản thiết kế UX và bảng
// luồng lưu kèm bản Brief. Các luật được khoá ở đây: bước luồng nối tới màn bằng đúng phép nối của hành trình UX,
// bước làm ngoài phần mềm không có màn, vai giữ một màu cho mọi chỗ nó xuất hiện, và bản không có ảnh chụp thì
// không có tab (null ⇒ controller trả 204).
public class GetBriefVisualQueryTests
{
    private static string Flows() => FlowMapBuilder.Serialize(new[]
    {
        new FlowMapRow
        {
            Name = "Đăng ký khóa học", Kind = FlowKind.Happy, Role = "Nhân viên",
            Steps =
            {
                new FlowMapStep { Actor = "Nhân viên", Action = "Bấm Đăng ký trên khóa học", Outcome = "Chờ duyệt" },
                new FlowMapStep { Actor = "Trưởng nhóm", Action = "Duyệt yêu cầu", Outcome = "Đã duyệt" },
                new FlowMapStep { Actor = "Nhân viên", Action = "Ký danh sách điểm danh giấy", OutsideSoftware = true }
            }
        },
        new FlowMapRow
        {
            Name = "Trưởng nhóm từ chối", Kind = FlowKind.Exception, Role = "Trưởng nhóm",
            Trigger = "trưởng nhóm không đồng ý",
            Steps =
            {
                new FlowMapStep { Actor = "Trưởng nhóm", Action = "Từ chối kèm lý do", Outcome = "Bị từ chối" },
                new FlowMapStep { Actor = "Hệ thống", Action = "Báo kết quả cho nhân viên" }
            }
        }
    });

    private static string Blueprint() => UxBlueprintBuilder.Serialize(new UxBlueprint
    {
        Tasks =
        {
            new UxTask { Id = "T-01", Name = "Đăng ký", Actors = { "Nhân viên" }, FlowSteps = { "Bấm Đăng ký trên khóa học" } },
            new UxTask { Id = "T-02", Name = "Duyệt", Actors = { "Trưởng nhóm" }, FlowSteps = { "Duyệt yêu cầu" } },
            new UxTask { Id = "T-03", Name = "Từ chối", Actors = { "Trưởng nhóm" }, FlowSteps = { "Từ chối kèm lý do" } }
        },
        Screens =
        {
            new UxScreen
            {
                Id = "S-01", Name = "Course Catalog", Pattern = UxPattern.List, Purpose = "Xem và đăng ký khóa học",
                Audience = { "Nhân viên" },
                Actions =
                {
                    new UxAction { Task = "T-00", Label = "Export", Prominence = UxProminence.Overflow },
                    new UxAction { Task = "T-01", Label = "Register", Prominence = UxProminence.Primary }
                }
            },
            new UxScreen
            {
                Id = "S-02", Name = "Approval Queue", Pattern = "hàng chờ lạ", Audience = { "Trưởng nhóm" },
                Actions =
                {
                    new UxAction { Task = "T-02", Label = "Approve", Prominence = UxProminence.Primary },
                    new UxAction { Task = "T-03", Label = "Reject" }
                }
            },
            new UxScreen { Id = "S-03", Name = "Training Dashboard", Pattern = UxPattern.Dashboard, Audience = { "Admin" } }
        }
    });

    [Fact]
    public void Build_LinksEachStepToTheScreenWhereItIsDone()
    {
        var vm = GetBriefVisualQuery.Build(Flows(), Blueprint());

        var main = vm.Flows[0];
        Assert.False(main.IsException);
        Assert.Equal(new[] { 0, 1, -1 }, main.Steps.Select(s => s.ScreenIndex));
        Assert.Equal(new[] { 0, 1 }, main.Journey);
        Assert.Equal("Chờ duyệt", main.Steps[0].Outcome);

        // Bước làm ngoài phần mềm không bao giờ có màn, dù chữ của nó trùng một tác vụ nào đó.
        Assert.True(main.Steps[2].OutsideSoftware);

        var exception = vm.Flows[1];
        Assert.True(exception.IsException);
        Assert.Equal("trưởng nhóm không đồng ý", exception.Trigger);
        Assert.Equal(new[] { 1, -1 }, exception.Steps.Select(s => s.ScreenIndex));
    }

    [Fact]
    public void Build_CountsFlowsPerScreen_AndPutsPrimaryActionsFirst()
    {
        var vm = GetBriefVisualQuery.Build(Flows(), Blueprint());

        Assert.Equal(new[] { 1, 2, 0 }, vm.Screens.Select(s => s.FlowCount));
        Assert.Equal(new[] { "Register", "Export" }, vm.Screens[0].Actions.Select(a => a.Label));
        Assert.True(vm.Screens[0].Actions[0].Primary);
        // Dạng màn lạ được chuẩn hoá như mọi chỗ khác đọc bản thiết kế — view luôn có hình phác để vẽ.
        Assert.Contains(vm.Screens[1].Pattern, UxPattern.All);
    }

    [Fact]
    public void Build_GivesEachRoleOneColor_AndTheSystemGrey()
    {
        var vm = GetBriefVisualQuery.Build(Flows(), Blueprint());

        var employee = vm.Roles.Single(r => r.Name == "Nhân viên");
        var lead = vm.Roles.Single(r => r.Name == "Trưởng nhóm");
        Assert.Equal(0, employee.ColorIndex);
        Assert.Equal(1, lead.ColorIndex);
        Assert.Equal(-1, vm.Roles.Single(r => r.Name == "Hệ thống").ColorIndex);
        // Vai chỉ xuất hiện ở người dùng của màn cũng có màu, sau các vai của luồng.
        Assert.Equal(2, vm.Roles.Single(r => r.Name == "Admin").ColorIndex);

        Assert.Same(employee, vm.Flows[0].Steps[0].Actor);
        Assert.Same(employee, vm.Screens[0].Audience.Single());
    }

    [Fact]
    public void Build_WithoutABlueprint_StillDrawsTheFlows()
    {
        var vm = GetBriefVisualQuery.Build(Flows(), null);

        Assert.Empty(vm.Screens);
        Assert.Equal(2, vm.Flows.Count);
        Assert.All(vm.Flows.SelectMany(f => f.Steps), s => Assert.Equal(-1, s.ScreenIndex));
        Assert.False(vm.IsEmpty);
        Assert.True(GetBriefVisualQuery.Build(null, null).IsEmpty);
    }

    [Theory]
    [InlineData("Nhân viên", "NV")]
    [InlineData("Admin", "AD")]
    [InlineData("Admin đào tạo", "AĐ")]
    [InlineData("  ", "?")]
    public void Initials_TakeTheFirstLetters(string name, string expected) =>
        Assert.Equal(expected, GetBriefVisualQuery.Initials(name));

    [Fact]
    public async Task ExecuteAsync_ReturnsNull_ForABriefWrittenBeforeSnapshots()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options, new PassthroughApiKeyProtector());
        db.Database.EnsureCreated();

        var project = new Project { Id = Guid.NewGuid(), Name = "P" };
        var old = new ProjectDocument { ProjectId = project.Id, FileName = "ProductBrief.docx", Content = "# P" };
        var current = new ProjectDocument
        {
            ProjectId = project.Id, FileName = "ProductBrief.docx", VersionName = "V1", Content = "# P",
            FlowMapSnapshot = Flows(), UxBlueprintSnapshot = Blueprint()
        };
        db.Projects.Add(project);
        db.ProjectDocuments.AddRange(old, current);
        await db.SaveChangesAsync();

        var query = new GetBriefVisualQuery(db);
        Assert.Null(await query.ExecuteAsync(old.Id));
        Assert.Null(await query.ExecuteAsync(Guid.NewGuid()));
        var vm = await query.ExecuteAsync(current.Id);
        Assert.NotNull(vm);
        Assert.Equal(3, vm!.Screens.Count);
    }
}
