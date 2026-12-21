using ICOGenerator.Application.Requirements;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Ux;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// BƯỚC DUYỆT DANH SÁCH MÀN trước khi dựng POC: người dùng đổi dạng một màn ngay trên thẻ màn của bản Brief nháp.
// Các luật được khoá ở đây: chỉ đưa ra các dạng mà dữ liệu/tác vụ của màn dựng được (UxScreenPatterns.Options),
// server từ chối mọi thứ ngoài danh sách đó, lựa chọn được ghi vào CẢ bản sống lẫn ảnh chụp của bản Brief, bản đã
// duyệt không đổi được, và lựa chọn sống qua các lần thiết kế lại (ApplyChoices) trừ khi màn không còn, dạng không
// còn dựng được, hoặc người dùng gửi góp ý mới hơn về đúng màn đó.
public class ChangeScreenPatternTests
{
    private static UxField Field(string name, string type, string reference = "")
        => new() { Name = name, Type = type, Reference = reference };

    // Một bản thiết kế "đủ hình dạng": Project có trạng thái, khoảng ngày và trường cha (cây); Policy là tài liệu
    // để đọc; Request là form; Home là tổng quan; Order chỉ có danh sách thường.
    private static UxBlueprint Blueprint() => new()
    {
        Objects =
        {
            new UxObject
            {
                Name = "Project", States = { "Draft", "Active", "Closed" },
                Fields =
                {
                    Field("Name", UxFieldType.Text),
                    Field("Start Date", UxFieldType.Date),
                    Field("End Date", UxFieldType.Date),
                    Field("Parent Project", UxFieldType.Reference, "Project"),
                    Field("Owner Team", UxFieldType.Reference, "Team")
                }
            },
            new UxObject { Name = "Policy", IsDocument = true, Fields = { Field("Title", UxFieldType.Text) } },
            new UxObject { Name = "Request", FieldCount = 12, HasLineItems = true, Fields = { Field("Title", UxFieldType.Text) } },
            new UxObject { Name = "Order", Fields = { Field("Code", UxFieldType.Text) } },
            new UxObject { Name = "Listing", States = { "Visible", "Sold" }, Fields = { Field("Title", UxFieldType.Text), Field("Price", UxFieldType.Money), Field("Photos", UxFieldType.File) } }
        },
        Tasks =
        {
            new UxTask { Id = "T-01", Name = "Browse projects", Object = "Project", Kind = UxTaskKind.Browse, Actors = { "PM" } },
            new UxTask { Id = "T-02", Name = "Create project", Object = "Project", Kind = UxTaskKind.Create, Actors = { "PM" } },
            new UxTask { Id = "T-03", Name = "View project map", Object = "Project", Kind = UxTaskKind.View, Actors = { "Director" } },
            new UxTask { Id = "T-04", Name = "Approve project", Object = "Project", Kind = UxTaskKind.Transition, Actors = { "Director" } },
            new UxTask { Id = "T-05", Name = "Submit request", Object = "Request", Kind = UxTaskKind.Create, Actors = { "PM" } },
            new UxTask { Id = "T-06", Name = "Browse orders", Object = "Order", Kind = UxTaskKind.Browse, Actors = { "PM" } },
            new UxTask { Id = "T-07", Name = "Read policies", Object = "Policy", Kind = UxTaskKind.Browse, Actors = { "PM" } },
            new UxTask { Id = "T-08", Name = "Edit policy", Object = "Policy", Kind = UxTaskKind.Edit, Actors = { "Admin" } },
            new UxTask { Id = "T-09", Name = "Hold item", Object = "Listing", Kind = UxTaskKind.Transition, Actors = { "PM" } }
        },
        Screens =
        {
            Screen("S-01", "Projects", UxPattern.List, "Project", "T-01", "T-02"),
            Screen("S-02", "Project Map", UxPattern.Graph, "Project", "T-03"),
            Screen("S-03", "Project Approvals", UxPattern.Queue, "Project", "T-04"),
            Screen("S-04", "New Request", UxPattern.Form, "Request", "T-05"),
            Screen("S-05", "Home", UxPattern.Dashboard, "", "T-06"),
            Screen("S-06", "Orders", UxPattern.List, "Order", "T-06"),
            Screen("S-07", "Project Detail", UxPattern.Detail, "Project", "T-01"),
            Screen("S-08", "Policies", UxPattern.List, "Policy", "T-07", "T-08"),
            Screen("S-20", "Listings", UxPattern.ListDetail, "Listing", "T-09")
        }
    };

    private static UxScreen Screen(string id, string name, string pattern, string obj, params string[] tasks) => new()
    {
        Id = id, Name = name, Pattern = pattern, Object = obj, Audience = { "PM" },
        Actions = tasks.Select(t => new UxAction { Task = t, Label = t, Prominence = UxProminence.Primary, Placement = UxPlacement.Toolbar }).ToList()
    };

    private static IReadOnlyList<string> OptionsOf(UxBlueprint bp, string id)
        => UxScreenPatterns.Options(bp, bp.Screens.Single(s => s.Id == id));

    // ==== các dạng được đưa ra ====

    [Fact]
    public void Options_HomeList_OffersEveryShapeItsDataCanDraw_CurrentFirst()
    {
        var options = OptionsOf(Blueprint(), "S-01");

        Assert.Equal(UxPattern.List, options[0]);
        Assert.Contains(UxPattern.ListDetail, options);
        Assert.Contains(UxPattern.Board, options);      // có trạng thái
        Assert.Contains(UxPattern.Calendar, options);   // có ngày
        Assert.Contains(UxPattern.Timeline, options);   // có ngày bắt đầu + kết thúc
        Assert.Contains(UxPattern.Tree, options);       // có trường cha cùng loại
        // Màn nhà DUY NHẤT của Project không được thành màn phụ — đối tượng sẽ mất chỗ tạo/sửa.
        Assert.DoesNotContain(UxPattern.Queue, options);
        Assert.DoesNotContain(UxPattern.Graph, options);
        Assert.DoesNotContain(UxPattern.Library, options);
    }

    // Lưới thẻ khi người ta chọn theo hình hoặc giá: đối tượng có tệp/ảnh hoặc tiền. Nó là màn nhà (chở hành
    // động), nên màn nhà duy nhất của đối tượng đổi sang được mà đối tượng không mất chỗ làm việc.
    [Fact]
    public void Options_GalleryForObjectsPickedByPictureOrPrice()
    {
        var bp = Blueprint();

        Assert.Contains(UxPattern.Gallery, OptionsOf(bp, "S-20"));
        Assert.DoesNotContain(UxPattern.Gallery, OptionsOf(bp, "S-01")); // không ảnh, không giá
        Assert.Contains(UxPattern.Gallery, UxPattern.Home);
    }

    [Fact]
    public void Options_PlainObject_OnlyListShapes()
    {
        var options = OptionsOf(Blueprint(), "S-06");

        Assert.Equal(new[] { UxPattern.List, UxPattern.ListDetail }, options);
    }

    [Fact]
    public void Options_SecondaryScreen_NeverBecomesASecondHome()
    {
        var bp = Blueprint();

        // Sơ đồ quan hệ chỉ đọc, đối tượng đã có màn nhà ⇒ không được thành danh sách/kanban/cây thứ hai.
        Assert.Equal(new[] { UxPattern.Graph }, OptionsOf(bp, "S-02"));
        // Hàng chờ duyệt có tác vụ đổi trạng thái ⇒ chỉ là chính nó (không có dạng phụ nào khác hợp).
        Assert.Equal(new[] { UxPattern.Queue }, OptionsOf(bp, "S-03"));
    }

    [Fact]
    public void Options_FixedAndPairedFamilies()
    {
        var bp = Blueprint();

        Assert.Equal(new[] { UxPattern.Form, UxPattern.Wizard }, OptionsOf(bp, "S-04"));
        Assert.Equal(new[] { UxPattern.Dashboard, UxPattern.Report }, OptionsOf(bp, "S-05"));
        Assert.Equal(new[] { UxPattern.Detail }, OptionsOf(bp, "S-07"));
    }

    [Fact]
    public void Options_LibraryOnlyForReadOnlyDocumentScreens()
    {
        var bp = Blueprint();
        // Màn chính của tài liệu có cả việc sửa ⇒ không thành thư viện chỉ đọc.
        Assert.DoesNotContain(UxPattern.Library, OptionsOf(bp, "S-08"));

        // Thêm một màn phụ chỉ đọc của Policy: đó mới là nơi thư viện hợp.
        bp.Screens.Add(Screen("S-09", "Policy Reader", UxPattern.Graph, "Policy", "T-07"));
        Assert.Contains(UxPattern.Library, OptionsOf(bp, "S-09"));
        // Policy đã có màn nhà «Policies» ⇒ màn phụ này không thành danh sách/kanban thứ hai.
        Assert.False(UxScreenPatterns.Allows(bp, bp.Screens[^1], UxPattern.List));
    }

    // ==== đổi dạng màn ====

    private static (UxBlueprint Live, UxBlueprint Snapshot) Pair()
    {
        var live = Blueprint();
        var snapshot = UxBlueprintBuilder.Parse(UxBlueprintBuilder.Serialize(live));
        return (live, snapshot);
    }

    [Fact]
    public void Apply_ChangesLiveAndSnapshot_AndRemembersTheChoice()
    {
        var (live, snapshot) = Pair();
        var now = new DateTime(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);

        var result = ChangeScreenPatternUseCase.Apply(live, snapshot, "S-01", "board", null, now);

        Assert.Equal("", result.Error);
        Assert.Equal(UxPattern.Board, result.Pattern);
        Assert.Equal(UxPattern.Board, live.Screens.Single(s => s.Id == "S-01").Pattern);
        Assert.Equal(UxPattern.Board, snapshot.Screens.Single(s => s.Id == "S-01").Pattern);
        var choice = Assert.Single(live.PatternChoices);
        Assert.Equal(("S-01", "Projects", UxPattern.Board, now), (choice.ScreenId, choice.Screen, choice.Pattern, choice.ChosenAt));
        Assert.Single(snapshot.PatternChoices);
    }

    [Fact]
    public void Apply_SecondChoiceForTheSameScreen_ReplacesTheFirst()
    {
        var (live, snapshot) = Pair();

        ChangeScreenPatternUseCase.Apply(live, snapshot, "S-01", UxPattern.Board, null, DateTime.UtcNow);
        ChangeScreenPatternUseCase.Apply(live, snapshot, "S-01", UxPattern.Tree, null, DateTime.UtcNow);

        Assert.Equal(UxPattern.Tree, Assert.Single(live.PatternChoices).Pattern);
        Assert.Equal(UxPattern.Tree, live.Screens.Single(s => s.Id == "S-01").Pattern);
    }

    [Theory]
    [InlineData("S-06", UxPattern.Board)]   // Order không có trạng thái
    [InlineData("S-07", UxPattern.List)]    // trang chi tiết không đổi dạng
    [InlineData("S-04", UxPattern.Graph)]   // form không thành sơ đồ
    public void Apply_PatternOutsideTheScreensOptions_IsRefusedAndNothingChanges(string screenId, string pattern)
    {
        var (live, snapshot) = Pair();
        var before = UxBlueprintBuilder.Serialize(live);

        var result = ChangeScreenPatternUseCase.Apply(live, snapshot, screenId, pattern, null, DateTime.UtcNow);

        Assert.Equal("", result.Pattern);
        Assert.NotEqual("", result.Error);
        Assert.Equal(before, UxBlueprintBuilder.Serialize(live));
        Assert.Empty(snapshot.PatternChoices);
    }

    [Theory]
    [InlineData("kanban-lạ")]
    [InlineData("")]
    [InlineData(null)]
    public void Apply_UnknownPattern_IsRefused(string? pattern)
    {
        var (live, snapshot) = Pair();

        var result = ChangeScreenPatternUseCase.Apply(live, snapshot, "S-01", pattern, null, DateTime.UtcNow);

        Assert.Equal("", result.Pattern);
        Assert.Equal(UxPattern.List, live.Screens.Single(s => s.Id == "S-01").Pattern);
    }

    [Fact]
    public void Apply_ScreenNoLongerInTheLiveBlueprint_IsRefusedAsStale()
    {
        var (live, snapshot) = Pair();
        live.Screens.RemoveAll(s => s.Id == "S-01");

        var result = ChangeScreenPatternUseCase.Apply(live, snapshot, "S-01", UxPattern.Board, null, DateTime.UtcNow);

        Assert.Equal("", result.Pattern);
        Assert.Equal(UxPattern.List, snapshot.Screens.Single(s => s.Id == "S-01").Pattern);
    }

    [Fact]
    public void Apply_LiveScreenFoundByNameWhenIdsDiffer()
    {
        var (live, snapshot) = Pair();
        live.Screens.Single(s => s.Id == "S-01").Id = "S-21";

        var result = ChangeScreenPatternUseCase.Apply(live, snapshot, "S-01", UxPattern.Timeline, null, DateTime.UtcNow);

        Assert.Equal(UxPattern.Timeline, result.Pattern);
        Assert.Equal(UxPattern.Timeline, live.Screens.Single(s => s.Id == "S-21").Pattern);
    }

    [Fact]
    public void Apply_RecomputesFindingsOnTheNewPattern()
    {
        var (live, snapshot) = Pair();
        live.Findings = new List<UxFinding> { new() { Code = "stale", Message = "cũ" } };

        ChangeScreenPatternUseCase.Apply(live, snapshot, "S-04", UxPattern.Wizard, null, DateTime.UtcNow);

        Assert.DoesNotContain(live.Findings, f => f.Code == "stale");
    }

    // ==== lựa chọn sống qua các lần thiết kế lại ====

    [Fact]
    public void ApplyChoices_ReappliesTheUsersPatternOverTheModels()
    {
        var redesigned = Blueprint(); // model lại đưa Projects về "list"
        var choices = new[] { new UxPatternChoice { ScreenId = "S-01", Screen = "Projects", Pattern = UxPattern.Board } };

        var kept = UxScreenPatterns.ApplyChoices(redesigned, choices, null);

        Assert.Equal(UxPattern.Board, redesigned.Screens.Single(s => s.Id == "S-01").Pattern);
        Assert.Single(kept);
    }

    [Fact]
    public void ApplyChoices_DropsChoicesWhoseScreenIsGoneOrNoLongerDrawable()
    {
        var redesigned = Blueprint();
        redesigned.Objects.Single(o => o.Name == "Project").States.Clear(); // hết trạng thái ⇒ hết kanban
        var choices = new[]
        {
            new UxPatternChoice { ScreenId = "S-01", Screen = "Projects", Pattern = UxPattern.Board },
            new UxPatternChoice { ScreenId = "S-99", Screen = "Gone Screen", Pattern = UxPattern.Tree }
        };

        var kept = UxScreenPatterns.ApplyChoices(redesigned, choices, null);

        Assert.Empty(kept);
        Assert.Equal(UxPattern.List, redesigned.Screens.Single(s => s.Id == "S-01").Pattern);
    }

    [Fact]
    public void ApplyChoices_NewerDesignNoteAboutTheSameScreen_WinsOverTheChoice()
    {
        var chosenAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var choices = new[] { new UxPatternChoice { ScreenId = "S-01", Screen = "Projects", Pattern = UxPattern.Board, ChosenAt = chosenAt } };

        var older = new[] { new UxDesignNote { Text = "Projects nên là cây", CreatedAt = chosenAt.AddDays(-1) } };
        Assert.Single(UxScreenPatterns.ApplyChoices(Blueprint(), choices, older));

        var newer = new[] { new UxDesignNote { Text = "Màn Projects nên là cây", CreatedAt = chosenAt.AddDays(1) } };
        Assert.Empty(UxScreenPatterns.ApplyChoices(Blueprint(), choices, newer));

        // Góp ý chung không nhắc màn nào thì không đụng tới lựa chọn.
        var general = new[] { new UxDesignNote { Text = "Menu gọn hơn", CreatedAt = chosenAt.AddDays(1) } };
        Assert.Single(UxScreenPatterns.ApplyChoices(Blueprint(), choices, general));
    }

    [Fact]
    public void PatternChoices_SurviveSerialization_AndOldBlueprintsReadAsEmpty()
    {
        var bp = Blueprint();
        bp.PatternChoices.Add(new UxPatternChoice { ScreenId = "S-01", Screen = "Projects", Pattern = UxPattern.Tree });

        var roundTrip = UxBlueprintBuilder.Parse(UxBlueprintBuilder.Serialize(bp));
        Assert.Equal(UxPattern.Tree, Assert.Single(roundTrip.PatternChoices).Pattern);

        Assert.Empty(UxBlueprintBuilder.Parse("{\"Screens\":[],\"PatternChoices\":null}").PatternChoices);
    }

    [Fact]
    public void DesignInput_CarriesTheChoicesToTheDesigner()
    {
        var bp = Blueprint();
        bp.PatternChoices.Add(new UxPatternChoice { ScreenId = "S-01", Screen = "Projects", Pattern = UxPattern.Tree });

        var input = UxDesignInputBuilder.Build(bp, null, null, null, new[] { "PM" }, UxDesignMode.Design, bp);

        Assert.Equal(new[] { "Projects: tree" }, input.PatternChoices);
        Assert.Contains("\"patternChoices\"", UxDesignInputBuilder.Render(input));
    }

    // ==== tab "Trực quan" ====

    [Fact]
    public void BriefVisual_EachScreenCarriesItsIdAndPatternOptions()
    {
        var vm = GetBriefVisualQuery.Build(null, UxBlueprintBuilder.Serialize(Blueprint()));

        var projects = vm.Screens.Single(s => s.Name == "Projects");
        Assert.Equal("S-01", projects.Id);
        Assert.Equal(UxPattern.List, projects.PatternOptions[0]);
        Assert.Contains(UxPattern.Tree, projects.PatternOptions);
        Assert.Equal(new[] { UxPattern.Detail }, vm.Screens.Single(s => s.Name == "Project Detail").PatternOptions);
    }

    // ==== qua DB: bản sống + ảnh chụp, bản đã duyệt ====

    [Fact]
    public async Task Execute_SavesToProjectAndDraftSnapshot_ButNeverToAnApprovedVersion()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options, new PassthroughApiKeyProtector());
        db.Database.EnsureCreated();

        var json = UxBlueprintBuilder.Serialize(Blueprint());
        var project = new Project { Id = Guid.NewGuid(), Name = "P", UxBlueprint = json };
        var approved = new ProjectDocument { ProjectId = project.Id, FileName = "ProductBrief.docx", VersionName = "V1", UxBlueprintSnapshot = json };
        var draft = new ProjectDocument { ProjectId = project.Id, FileName = "ProductBrief.docx", UxBlueprintSnapshot = json };
        db.Projects.Add(project);
        db.ProjectDocuments.AddRange(approved, draft);
        await db.SaveChangesAsync();

        var useCase = new ChangeScreenPatternUseCase(db);

        var refused = await useCase.ExecuteAsync(project.Id, approved.Id, "S-01", UxPattern.Board);
        Assert.Equal("", refused.Pattern);
        Assert.NotEqual("", refused.Error);

        var ok = await useCase.ExecuteAsync(project.Id, draft.Id, "S-01", UxPattern.Board);
        Assert.Equal(UxPattern.Board, ok.Pattern);

        db.ChangeTracker.Clear();
        var savedProject = await db.Projects.SingleAsync(p => p.Id == project.Id);
        var savedDraft = await db.ProjectDocuments.SingleAsync(d => d.Id == draft.Id);
        var savedApproved = await db.ProjectDocuments.SingleAsync(d => d.Id == approved.Id);
        Assert.Equal(UxPattern.Board, UxBlueprintBuilder.Parse(savedProject.UxBlueprint).Screens.Single(s => s.Id == "S-01").Pattern);
        Assert.Equal(UxPattern.Board, UxBlueprintBuilder.Parse(savedDraft.UxBlueprintSnapshot).Screens.Single(s => s.Id == "S-01").Pattern);
        Assert.Equal(UxPattern.List, UxBlueprintBuilder.Parse(savedApproved.UxBlueprintSnapshot).Screens.Single(s => s.Id == "S-01").Pattern);

        // Bản Brief của một project khác không bao giờ đổi được qua project này.
        var other = await useCase.ExecuteAsync(Guid.NewGuid(), draft.Id, "S-01", UxPattern.Tree);
        Assert.Equal("", other.Pattern);
    }
}
