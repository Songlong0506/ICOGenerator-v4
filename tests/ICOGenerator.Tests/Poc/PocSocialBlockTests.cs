using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Poc.Spec.Blocks;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Poc;

/// <summary>
/// Ba khối mạng xã hội dựng như một mạng xã hội chứ không như bảng quản trị: <c>feed</c> (thẻ bài mới nhất trước, bài bị
/// gỡ ẩn, thanh Thích/Bình luận/Chia sẻ, việc khác vào "…", bình luận lồng, ô soạn bài + story thay nút đầu màn),
/// <c>chat</c> (hội thoại theo tham chiếu, tin của tôi bên phải, nút gửi là tác vụ tạo tin) và <c>profile</c> (danh bạ
/// + trang cá nhân với tab bản ghi của người đó). Kèm các sửa nhỏ cùng ca: ô tìm không lấy tên tác vụ xem làm
/// placeholder, icon menu theo tên màn, dải "Runs automatically" xuống cuối màn mạng xã hội.
/// Ca gốc: E2E "Bosch Connect" (mạng xã hội nội bộ kiểu Facebook) — News Feed ra một bảng 5 cột.
/// </summary>
public sealed class PocSocialBlockTests
{
    private static UxField Sys(string name, string type = UxFieldType.Text) => new() { Name = name, Type = type, System = true };

    internal static UxBlueprint Blueprint()
    {
        var post = new UxObject
        {
            Name = "Post",
            States = { "Visible", "Temporarily Hidden", "Removed" },
            Fields =
            {
                Sys("Post No"),
                new UxField { Name = "Content", Type = UxFieldType.LongText },
                new UxField { Name = "Photos", Type = UxFieldType.File },
                new UxField { Name = "Visibility", Type = UxFieldType.Enum, Options = { "Everyone", "Friends Only", "Only Me" } },
                new UxField { Name = "Group", Type = UxFieldType.Reference, Reference = "Group" },
                new UxField { Name = "Shared Post", Type = UxFieldType.Reference, Reference = "Post" },
                new UxField { Name = "Status", Type = UxFieldType.Enum, System = true, Options = { "Visible", "Temporarily Hidden", "Removed" } },
                Sys("Created By", UxFieldType.User),
                Sys("Created At", UxFieldType.DateTime)
            }
        };
        var comment = new UxObject
        {
            Name = "Comment",
            Fields =
            {
                Sys("Comment No"),
                new UxField { Name = "Post", Type = UxFieldType.Reference, Reference = "Post", Required = true },
                new UxField { Name = "Parent Comment", Type = UxFieldType.Reference, Reference = "Comment" },
                new UxField { Name = "Content", Type = UxFieldType.LongText, Required = true },
                Sys("Created By", UxFieldType.User),
                Sys("Created At", UxFieldType.DateTime)
            }
        };
        var group = new UxObject { Name = "Group", Fields = { new UxField { Name = "Name", Required = true } } };
        var story = new UxObject { Name = "Story", Fields = { Sys("Story No"), new UxField { Name = "Caption" }, Sys("Created By", UxFieldType.User) } };
        var conversation = new UxObject { Name = "Conversation", Fields = { Sys("Conversation No"), new UxField { Name = "Name" } } };
        var message = new UxObject
        {
            Name = "Message",
            Fields =
            {
                Sys("Message No"),
                new UxField { Name = "Conversation", Type = UxFieldType.Reference, Reference = "Conversation", Required = true },
                new UxField { Name = "Text", Type = UxFieldType.LongText, Required = true },
                Sys("Sent By", UxFieldType.User),
                Sys("Sent At", UxFieldType.DateTime)
            }
        };
        var profile = new UxObject
        {
            Name = "Employee Profile",
            Fields =
            {
                new UxField { Name = "Employee", Type = UxFieldType.User, Required = true },
                new UxField { Name = "Job Title" },
                new UxField { Name = "Department" },
                new UxField { Name = "Avatar", Type = UxFieldType.File }
            }
        };
        UxTask T(string id, string name, string obj, string kind, string from = "", string to = "", string actor = "Employee") =>
            new() { Id = id, Name = name, Object = obj, Kind = kind, FromState = from, ToState = to, Actors = { actor } };
        return new UxBlueprint
        {
            Objects = { post, comment, group, story, conversation, message, profile },
            Tasks =
            {
                T("T-1", "Đăng bài", "Post", UxTaskKind.Create),
                T("T-2", "Bày tỏ cảm xúc", "Post", UxTaskKind.Edit),
                T("T-3", "Bình luận", "Comment", UxTaskKind.Create),
                T("T-4", "Chia sẻ bài", "Post", UxTaskKind.Create),
                T("T-5", "Báo cáo bài", "Post", UxTaskKind.Transition, "Visible", "Temporarily Hidden"),
                T("T-6", "Xoá bài", "Post", UxTaskKind.Delete),
                T("T-7", "Xem news feed", "Post", UxTaskKind.Browse),
                T("T-8", "Đăng story", "Story", UxTaskKind.Create),
                T("T-9", "Tự ẩn bài thông tin mật", "Post", UxTaskKind.Transition, "Visible", "Temporarily Hidden", "Hệ thống"),
                T("T-10", "Gửi tin nhắn", "Message", UxTaskKind.Create),
                T("T-11", "Thu hồi tin nhắn", "Message", UxTaskKind.Delete),
                T("T-12", "Kết bạn", "Employee Profile", UxTaskKind.Edit),
                T("T-13", "Tạo nhóm chat", "Conversation", UxTaskKind.Create)
            },
            Screens =
            {
                new UxScreen
                {
                    Id = "S-1", Name = "News Feed", Pattern = UxPattern.Feed, Object = "Post", Audience = { "Employee" },
                    Actions =
                    {
                        new UxAction { Task = "T-7", Label = "Browse Feed", Placement = UxPlacement.Filter },
                        new UxAction { Task = "T-1", Label = "Create Post", Placement = UxPlacement.Toolbar, Prominence = UxProminence.Primary },
                        new UxAction { Task = "T-8", Label = "Add Story", Placement = UxPlacement.Toolbar },
                        new UxAction { Task = "T-2", Label = "React to Post", Placement = UxPlacement.Row, WhenState = "Visible" },
                        new UxAction { Task = "T-3", Label = "Add Comment", Placement = UxPlacement.Row, WhenState = "Visible" },
                        new UxAction { Task = "T-4", Label = "Share Post", Placement = UxPlacement.Row, WhenState = "Visible" },
                        new UxAction { Task = "T-5", Label = "Report Content", Placement = UxPlacement.Row, Prominence = UxProminence.Overflow, WhenState = "Visible" },
                        new UxAction { Task = "T-6", Label = "Delete Post", Placement = UxPlacement.Row, Prominence = UxProminence.Overflow },
                        new UxAction { Task = "T-9", Label = "Auto-Hide Confidential Posts", Placement = UxPlacement.Section, WhenState = "Visible" }
                    }
                },
                new UxScreen
                {
                    Id = "S-2", Name = "Messenger", Pattern = UxPattern.Chat, Object = "Message", Audience = { "Employee" },
                    Actions =
                    {
                        new UxAction { Task = "T-10", Label = "Send Message", Placement = UxPlacement.Toolbar, Prominence = UxProminence.Primary },
                        new UxAction { Task = "T-13", Label = "New Group Chat", Placement = UxPlacement.Toolbar },
                        new UxAction { Task = "T-11", Label = "Unsend Message", Placement = UxPlacement.Row, Prominence = UxProminence.Overflow }
                    }
                },
                new UxScreen
                {
                    Id = "S-3", Name = "People", Pattern = UxPattern.Profile, Object = "Employee Profile", Audience = { "Employee" },
                    Actions = { new UxAction { Task = "T-12", Label = "Add Friend", Placement = UxPlacement.DetailHeader, Prominence = UxProminence.Primary } }
                }
            },
            Navigation =
            {
                new UxNavigation
                {
                    Role = "Employee",
                    Items =
                    {
                        new UxNavItem { Label = "News Feed", Screen = "News Feed" },
                        new UxNavItem { Label = "Messenger", Screen = "Messenger" },
                        new UxNavItem { Label = "People", Screen = "People" }
                    }
                }
            }
        };
    }

    internal const string Data = """
        {
          "Group": [ { "Name": "Football" } ],
          "Post": [
            { "Post No": "P-001", "Content": "500 days without accidents!", "Visibility": "Everyone", "Group": "Football", "Status": "Visible", "Created By": "Le Hoang Nam", "Created At": "2026-12-17T08:30" },
            { "Post No": "P-002", "Content": "Team trip photos", "Photos": "a.jpg, b.jpg, c.jpg, d.jpg, e.jpg", "Visibility": "Friends Only", "Status": "Visible", "Created By": "Vu Thi Lan", "Created At": "2026-12-18T07:00" },
            { "Post No": "P-003", "Content": "Cheap motorbike for sale", "Visibility": "Everyone", "Status": "Removed", "Created By": "Tran Thanh Tam", "Created At": "2026-12-15T13:00" },
            { "Post No": "P-004", "Content": "Proud of you all", "Visibility": "Everyone", "Shared Post": "P-001", "Status": "Visible", "Created By": "Do Quoc Bao", "Created At": "2026-12-16T09:00" } ],
          "Comment": [
            { "Comment No": "C-001", "Post": "P-001", "Content": "Amazing!", "Created By": "Vu Thi Lan", "Created At": "2026-12-17T09:00" },
            { "Comment No": "C-002", "Post": "P-001", "Content": "Congrats", "Created By": "Do Quoc Bao", "Created At": "2026-12-17T10:00" },
            { "Comment No": "C-003", "Post": "P-001", "Parent Comment": "C-001", "Content": "Thanks Lan", "Created By": "Le Hoang Nam", "Created At": "2026-12-17T11:00" },
            { "Comment No": "C-004", "Post": "P-001", "Content": "Well done", "Created By": "Pham Duc Minh", "Created At": "2026-12-17T12:00" } ],
          "Story": [ { "Story No": "S-001", "Caption": "Morning shift", "Created By": "Le Hoang Nam" } ],
          "Conversation": [ { "Conversation No": "CV-1", "Name": "Team TEF" }, { "Conversation No": "CV-2", "Name": "Lunch" } ],
          "Message": [
            { "Message No": "M-1", "Conversation": "CV-1", "Text": "Hi team", "Sent By": "Le Hoang Nam", "Sent At": "2026-12-18T08:00" },
            { "Message No": "M-2", "Conversation": "CV-1", "Text": "Hello", "Sent By": "Vu Thi Lan", "Sent At": "2026-12-18T08:01" },
            { "Message No": "M-3", "Conversation": "CV-1", "Text": "Morning", "Sent By": "Do Quoc Bao", "Sent At": "2026-12-18T08:02" },
            { "Message No": "M-4", "Conversation": "CV-2", "Text": "Lunch?", "Sent By": "Le Hoang Nam", "Sent At": "2026-12-17T11:00" },
            { "Message No": "M-5", "Conversation": "CV-2", "Text": "Ok", "Sent By": "Vu Thi Lan", "Sent At": "2026-12-17T11:05" } ],
          "Employee Profile": [
            { "Employee": "Le Hoang Nam", "Job Title": "Engineer", "Department": "HcP/TEF" },
            { "Employee": "Vu Thi Lan", "Job Title": "HR Partner", "Department": "HcP/HRL" } ]
        }
        """;

    private static IDocument Render(UxBlueprint? blueprint = null, string? data = null)
    {
        var model = new PocSpecModel(blueprint ?? Blueprint());
        var spec = PocSpecStore.Parse("{ \"schemaVersion\": 1, \"appName\": \"Bosch Connect\", \"data\": " + (data ?? Data) + ", \"screens\": [] }", out var error)
                   ?? throw new InvalidOperationException(error);
        var check = PocSpecValidator.Validate(model, spec);
        Assert.True(check.Ok, check.ToText());
        var rendering = PocSpecRenderer.Render(model, spec);
        return new HtmlParser().ParseDocument("<!doctype html><html><body>" + rendering.Content + "</body></html>");
    }

    private static IElement Card(IDocument doc, string id) => doc.QuerySelector($".feed-card[data-id=\"{id}\"]")!;

    // ---------------------------------------------------------------- feed

    [Fact]
    public void Feed_IsAColumnOfPostCards_NewestFirst_NotATable()
    {
        var doc = Render();
        var feed = doc.QuerySelector("[data-view=\"News Feed\"]")!;
        Assert.Null(feed.QuerySelector("table"));
        Assert.Equal(new[] { "P-002", "P-001", "P-004", "P-003" }, feed.QuerySelectorAll(".feed-card").Select(c => c.GetAttribute("data-id")).ToArray());

        var head = Card(doc, "P-001").QuerySelector(".feed-head")!;
        Assert.Equal("Le Hoang Nam", head.QuerySelector(".feed-author")!.TextContent);
        Assert.Contains("Football", head.QuerySelector(".feed-in")!.TextContent);
        Assert.Equal("2026-12-17T08:30", head.QuerySelector("time.feed-time")!.GetAttribute("datetime"));
        Assert.Equal("Everyone", head.QuerySelector(".feed-audience")!.GetAttribute("aria-label"));
        Assert.Contains("bi-people-fill", Card(doc, "P-002").QuerySelector(".feed-audience")!.ClassName);
    }

    [Fact]
    public void RemovedPost_IsNotInTheFeed_UnlessShowHiddenPostsIsOn()
    {
        var doc = Render();
        Assert.True(Card(doc, "P-003").HasAttribute("hidden"));
        Assert.Contains("Removed", Card(doc, "P-003").QuerySelector(".feed-sub")!.TextContent);
        Assert.Null(Card(doc, "P-001").QuerySelector(".feed-sub .badge")); // bài bình thường không mang badge
        Assert.NotNull(doc.QuerySelector(".feed [data-feed-all]"));
        Assert.Equal("1", doc.QuerySelector(".feed-hidden-count")!.TextContent);
    }

    [Fact]
    public void LikeCommentShare_AreTheBarUnderThePost_EverythingElseInTheMoreMenu()
    {
        var doc = Render();
        var card = Card(doc, "P-001");
        var bar = card.QuerySelectorAll(".feed-bar > [data-feed-act]").ToList();
        Assert.Equal(new[] { "like", "comment", "share" }, bar.Select(b => b.GetAttribute("data-feed-act")).ToArray());
        Assert.Equal("Like", bar[0].QuerySelector(".feed-act-word")!.TextContent);
        Assert.Contains("React to Post", bar[0].TextContent);      // nhãn thiết kế vẫn có (audit, UAT)
        Assert.Equal(6, bar[0].QuerySelectorAll(".feed-pick").Length);
        Assert.Null(bar[0].GetAttribute("data-poc-entity"));       // runtime mặc định không chạy chồng

        var menu = card.QuerySelector(".feed-head .feed-more")!;
        Assert.Equal(new[] { "Report Content", "Delete Post" }, menu.QuerySelectorAll("[data-poc-action]").Select(b => b.TextContent.Trim()).ToArray());
        Assert.Null(card.QuerySelector(".feed-bar [data-poc-action=\"T-5\"]"));
    }

    [Fact]
    public void Comments_AreRealRecords_TwoNewestShown_RepliesNested()
    {
        var doc = Render();
        var card = Card(doc, "P-001");
        Assert.Equal("4 comments", card.QuerySelector("[data-feed-show-comments]")!.TextContent);
        var top = card.QuerySelectorAll(".feed-comments > .feed-thread > .feed-comment").ToList();
        Assert.Equal(new[] { "C-001", "C-002", "C-004" }, top.Select(c => c.GetAttribute("data-id")).ToArray());
        Assert.True(top[0].HasAttribute("hidden"));
        Assert.False(top[1].HasAttribute("hidden"));
        Assert.Equal("View 1 more comment", card.QuerySelector("[data-feed-more-comments]")!.TextContent);
        Assert.Equal("C-003", top[0].QuerySelector(".feed-replies > .feed-comment")!.GetAttribute("data-id"));
        Assert.NotNull(card.QuerySelector("form[data-feed-comment-form] input[placeholder=\"Write a comment…\"]"));
        Assert.Contains("\"entity\":\"comment\"", doc.QuerySelector(".feed")!.GetAttribute("data-feed"));
    }

    [Fact]
    public void SharedPost_IsNestedInside_AndPhotosAreAGridWithPlusN()
    {
        var doc = Render();
        var shared = Card(doc, "P-004").QuerySelector(".feed-shared")!;
        Assert.Contains("Le Hoang Nam", shared.TextContent);
        Assert.Contains("500 days without accidents!", shared.TextContent);
        var media = Card(doc, "P-002").QuerySelector(".feed-media")!;
        Assert.Contains("feed-media-4", media.ClassName);
        Assert.Equal("+1", media.QuerySelector(".feed-photo-more")!.TextContent);
    }

    [Fact]
    public void CreatePost_IsTheComposer_AddStory_IsTheStoryStrip_NotHeadButtons()
    {
        var doc = Render();
        var view = doc.QuerySelector("[data-view=\"News Feed\"]")!;
        Assert.Null(view.QuerySelector(".page-actions"));
        Assert.Equal("What's on your mind?", view.QuerySelector("[data-feed-compose]")!.TextContent);
        Assert.Contains("Create Post", view.QuerySelector(".feed-composer-actions")!.TextContent);
        var stories = view.QuerySelector(".feed-stories")!;
        Assert.Contains("Add Story", stories.QuerySelector(".feed-story-new")!.TextContent);
        Assert.Equal("S-001", stories.QuerySelector("[data-feed-story]")!.GetAttribute("data-id"));
        // "Browse Feed" là tên tác vụ xem — chỉ còn là chữ ẩn cho audit, không thành nút hay placeholder.
        Assert.Contains("Browse Feed", view.QuerySelector(".feed > .visually-hidden")!.TextContent);
        Assert.Null(view.QuerySelector("input[placeholder=\"Browse Feed\"]"));
    }

    [Fact]
    public void SystemRules_SitAfterTheFeed_NotAboveTheFirstPost()
    {
        var doc = Render();
        var view = doc.QuerySelector("[data-view=\"News Feed\"]")!;
        var children = view.Children.ToList();
        var rules = children.FindIndex(c => c.ClassList.Contains("auto-rules"));
        var feed = children.FindIndex(c => c.QuerySelector(".feed") != null);
        Assert.True(rules > feed && feed >= 0, $"auto-rules at {rules}, feed at {feed}");
    }

    // ---------------------------------------------------------------- chat

    [Fact]
    public void Chat_GroupsByConversation_NewestFirst_MyMessagesOnTheRight()
    {
        var doc = Render();
        var chat = doc.QuerySelector("[data-view=\"Messenger\"] .chat")!;
        var items = chat.QuerySelectorAll(".chat-item").ToList();
        Assert.Equal(new[] { "CV-1", "CV-2" }, items.Select(i => i.GetAttribute("data-thread")).ToArray());
        Assert.Equal("Team TEF", items[0].QuerySelector(".chat-name")!.TextContent);
        Assert.Equal("Morning", items[0].QuerySelector(".chat-last")!.TextContent);
        Assert.Contains("is-unread", items[1].ClassName);                 // tin cuối của người kia, chưa mở

        var thread = chat.QuerySelector(".chat-thread[data-thread=\"CV-1\"]")!;
        Assert.False(thread.HasAttribute("hidden"));
        Assert.True(chat.QuerySelector(".chat-thread[data-thread=\"CV-2\"]")!.HasAttribute("hidden"));
        Assert.Contains("is-me", thread.QuerySelector(".chat-msg[data-id=\"M-1\"]")!.ClassName);    // Le Hoang Nam = tôi
        var them = thread.QuerySelector(".chat-msg[data-id=\"M-2\"]")!;
        Assert.Contains("is-them", them.ClassName);
        Assert.Equal("Vu Thi Lan", them.QuerySelector(".chat-from")!.TextContent);                  // chat nhóm: tên người gửi
        Assert.Equal("3 members", thread.QuerySelector(".chat-head-sub")!.TextContent);
    }

    [Fact]
    public void Chat_SendIsTheCreateTask_NewGroupChatSitsOverTheList_UnsendIsOnTheBubble()
    {
        var doc = Render();
        var view = doc.QuerySelector("[data-view=\"Messenger\"]")!;
        var send = view.QuerySelector(".chat-composer [data-chat-send]")!;
        Assert.Equal("T-10", send.GetAttribute("data-poc-action"));
        Assert.Contains("Send Message", send.TextContent);
        Assert.Contains("New Group Chat", view.QuerySelector(".chat-side-head")!.TextContent);
        Assert.Null(view.QuerySelector(".page-actions"));
        Assert.Contains("Unsend Message", view.QuerySelector(".chat-msg[data-id=\"M-1\"] .chat-msg-actions")!.TextContent);
    }

    // ---------------------------------------------------------------- profile

    [Fact]
    public void Profile_HasDirectory_CoverAvatarName_ActionsAndTabsOfThatPersonsRecords()
    {
        var doc = Render();
        var prof = doc.QuerySelector("[data-view=\"People\"] .prof")!;
        Assert.Equal(2, prof.QuerySelectorAll(".prof-person").Length);
        var page = prof.QuerySelector(".prof-page:not([hidden])")!;
        Assert.Equal("Le Hoang Nam", page.QuerySelector(".prof-name")!.TextContent);
        Assert.Equal("Engineer · HcP/TEF", page.QuerySelector(".prof-sub")!.TextContent);
        Assert.NotNull(page.QuerySelector(".prof-cover"));
        Assert.Contains("Add Friend", page.QuerySelector(".prof-actions")!.TextContent);

        var tabs = page.QuerySelectorAll(".prof-tab").Select(t => t.TextContent).ToList();
        Assert.Equal("About", tabs[0]);
        Assert.Contains(tabs, t => t.StartsWith("Posts"));
        Assert.DoesNotContain(tabs, t => t.StartsWith("Messages"));   // tin nhắn riêng tư không lên trang cá nhân
        Assert.DoesNotContain(tabs, t => t.StartsWith("Comments"));   // bản ghi phụ thuộc bài, không phải mục của hồ sơ
        var posts = page.QuerySelector(".prof-panel[data-prof-panel=\"post\"]")!;
        Assert.Contains("500 days without accidents!", posts.TextContent);
        Assert.DoesNotContain("Team trip photos", posts.TextContent);   // bài của người khác
    }

    // ---------------------------------------------------------------- thiết kế UX và các sửa nhỏ

    [Fact]
    public void PostObject_CanBecomeAFeed_AndTheSocialSynonymsNormalize()
    {
        var bp = Blueprint();
        var screen = bp.Screens[0];
        screen.Pattern = UxPattern.List;
        Assert.Contains(UxPattern.Feed, UxScreenPatterns.Options(bp, screen));
        Assert.Equal(UxPattern.Feed, UxBlueprintBuilder.NormalizePattern("newsfeed"));
        Assert.Equal(UxPattern.Chat, UxBlueprintBuilder.NormalizePattern("Messenger"));
        Assert.Equal(UxPattern.Profile, UxBlueprintBuilder.NormalizePattern("user profile"));
        Assert.Equal(UxPattern.Timeline, UxBlueprintBuilder.NormalizePattern("timeline")); // vẫn là Gantt
        Assert.Contains(UxPattern.Feed, UxPattern.Home);
    }

    [Theory]
    [InlineData("Browse Feed", "Search posts")]
    [InlineData("View Received Requests", "Search posts")]
    [InlineData("Search JDs", "Search JDs")]
    [InlineData("Find a colleague", "Find a colleague")]
    public void SearchPlaceholder_IsNeverATaskName(string filterLabel, string expected)
    {
        var post = Blueprint().Objects[0];
        Assert.Equal(expected, PocRenderKit.SearchPlaceholder(new[] { new UxAction { Label = filterLabel } }, post));
    }

    [Theory]
    [InlineData("Friend Request List", UxPattern.List, "person-plus")]
    [InlineData("Group List", UxPattern.List, "people")]
    [InlineData("Moderation Queue", UxPattern.Queue, "shield-check")]
    [InlineData("Appeal List", UxPattern.ListDetail, "flag")]
    [InlineData("Leave Requests", UxPattern.List, "list-ul")]
    [InlineData("Group Dashboard", UxPattern.Dashboard, "speedometer2")]
    public void MenuIcon_FollowsTheScreenName_OnGenericListScreens(string name, string pattern, string icon)
    {
        Assert.Equal(icon, PocSpecNavigation.IconFor(new UxScreen { Name = name, Pattern = pattern }));
    }

    // ---------------------------------------------------------------- vòng 2 (E2E "Bosch Connect" v2)

    [Fact]
    public void TwoCommentTasks_GiveOneCommentButton_TheSecondLabelRidesAlong()
    {
        var bp = Blueprint();
        bp.Tasks.Add(new UxTask { Id = "T-20", Name = "Trả lời bình luận", Object = "Comment", Kind = UxTaskKind.Create, Actors = { "Employee" } });
        bp.Screens[0].Actions.Add(new UxAction { Task = "T-20", Label = "Reply to Comment", Placement = UxPlacement.Row, WhenState = "Visible" });

        var bar = Card(Render(bp), "P-001").QuerySelectorAll(".feed-bar > [data-feed-act]").ToList();

        Assert.Equal(new[] { "like", "comment", "share" }, bar.Select(b => b.GetAttribute("data-feed-act")).ToArray());
        Assert.Contains("Reply to Comment", bar[1].TextContent);
    }

    [Fact]
    public void OfficialFlag_ShowsOfficial_NotTheFieldName_AndThePostLeadsTheFeed()
    {
        var bp = Blueprint();
        bp.Objects[0].Fields.Add(new UxField { Name = "Official News Label", Type = UxFieldType.Bool });
        var data = Data.Replace("\"Post No\": \"P-001\",", "\"Post No\": \"P-001\", \"Official News Label\": true,");

        var doc = Render(bp, data);

        Assert.Equal("Official", Card(doc, "P-001").QuerySelector(".feed-pin")!.TextContent);
        Assert.Equal("P-001", doc.QuerySelector(".feed-list > .feed-card")!.GetAttribute("data-id"));
    }

    [Fact]
    public void SendPhoto_IsTheComposerPhotoButton_AndAOneToOneThreadIsNamedAfterTheOtherPerson()
    {
        var bp = Blueprint();
        bp.Tasks.Add(new UxTask { Id = "T-21", Name = "Gửi ảnh", Object = "Message", Kind = UxTaskKind.Create, Actors = { "Employee" } });
        bp.Screens[1].Actions.Add(new UxAction { Task = "T-21", Label = "Send Photo", Placement = UxPlacement.Toolbar });
        var data = Data.Replace("{ \"Conversation No\": \"CV-2\", \"Name\": \"Lunch\" }", "{ \"Conversation No\": \"CV-2\", \"Name\": \"Le Hoang Nam, Vu Thi Lan\" }");

        var view = Render(bp, data).QuerySelector("[data-view=\"Messenger\"]")!;

        Assert.Null(view.QuerySelector(".page-actions"));
        Assert.Equal("T-21", view.QuerySelector("[data-chat-photo]")!.GetAttribute("data-poc-action"));
        Assert.Equal("Vu Thi Lan", view.QuerySelector(".chat-item[data-thread=\"CV-2\"] .chat-name")!.TextContent);
    }

    [Fact]
    public void Profile_DropsItsOwnViewButton_InboxObjects_AndTheVisibilitySetting()
    {
        var bp = Blueprint();
        var profile = bp.Objects.Single(o => o.Name == "Employee Profile");
        profile.Fields.Clear();
        profile.Fields.Add(new UxField { Name = "Employee", Type = UxFieldType.User, Required = true });
        profile.Fields.Add(new UxField { Name = "Bio", Type = UxFieldType.LongText });
        profile.Fields.Add(new UxField { Name = "Visibility", Type = UxFieldType.Enum, Options = { "Everyone", "Friends Only" } });
        bp.Objects.Add(new UxObject { Name = "Notification", Fields = { Sys("Notification No"), new UxField { Name = "Recipient", Type = UxFieldType.User }, new UxField { Name = "Message" } } });
        bp.Tasks.Add(new UxTask { Id = "T-22", Name = "Xem hồ sơ", Object = "Employee Profile", Kind = UxTaskKind.View, Actors = { "Employee" } });
        bp.Screens[2].Actions.Add(new UxAction { Task = "T-22", Label = "View Profile", Placement = UxPlacement.Row });
        var data = Data
            .Replace("{ \"Employee\": \"Le Hoang Nam\", \"Job Title\": \"Engineer\", \"Department\": \"HcP/TEF\" }", "{ \"Employee\": \"Le Hoang Nam\", \"Bio\": \"HcP/TEF maintenance engineer\", \"Visibility\": \"Friends Only\" }")
            .Replace("{ \"Employee\": \"Vu Thi Lan\", \"Job Title\": \"HR Partner\", \"Department\": \"HcP/HRL\" }", "{ \"Employee\": \"Vu Thi Lan\", \"Bio\": \"HR partner\", \"Visibility\": \"Everyone\" }")
            .Replace("\"Employee Profile\": [", "\"Notification\": [ { \"Notification No\": \"N-1\", \"Recipient\": \"Le Hoang Nam\", \"Message\": \"Lan liked your post\" } ], \"Employee Profile\": [");

        var page = Render(bp, data).QuerySelector(".prof-page:not([hidden])")!;

        Assert.Equal("HcP/TEF maintenance engineer", page.QuerySelector(".prof-sub")!.TextContent);
        Assert.DoesNotContain("View Profile", page.QuerySelector(".prof-actions")!.TextContent);
        Assert.DoesNotContain(page.QuerySelectorAll(".prof-tab"), t => t.TextContent.StartsWith("Notifications"));
    }

    [Fact]
    public void ABrowseTaskOnTheScreenHead_IsNotAButton()
    {
        var bp = Blueprint();
        bp.Tasks.Add(new UxTask { Id = "T-23", Name = "Xem danh bạ", Object = "Employee Profile", Kind = UxTaskKind.Browse, Actors = { "Employee" } });
        bp.Screens[2].Actions.Add(new UxAction { Task = "T-23", Label = "View People", Placement = UxPlacement.Toolbar });

        var view = Render(bp).QuerySelector("[data-view=\"People\"]")!;

        Assert.Null(view.QuerySelector("button[data-poc-action=\"T-23\"]"));
        Assert.Contains("View People", view.TextContent);
    }

    [Fact]
    public void FriendRequests_AsAGallery_ArePersonCards()
    {
        var bp = Blueprint();
        bp.Objects.Add(new UxObject
        {
            Name = "Friend Request", States = { "Pending", "Accepted" },
            Fields =
            {
                Sys("Friend Request No"),
                new UxField { Name = "Receiver", Type = UxFieldType.User },
                new UxField { Name = "Status", Type = UxFieldType.Enum, System = true, Options = { "Pending", "Accepted" } },
                Sys("Created By", UxFieldType.User)
            }
        });
        bp.Tasks.Add(new UxTask { Id = "T-24", Name = "Chấp nhận lời mời", Object = "Friend Request", Kind = UxTaskKind.Transition, FromState = "Pending", ToState = "Accepted", Actors = { "Employee" } });
        bp.Screens.Add(new UxScreen
        {
            Id = "S-4", Name = "Friend Requests", Pattern = UxPattern.Gallery, Object = "Friend Request", Audience = { "Employee" },
            Actions = { new UxAction { Task = "T-24", Label = "Confirm", Placement = UxPlacement.Row, Prominence = UxProminence.Primary, WhenState = "Pending" } }
        });
        bp.Navigation[0].Items.Add(new UxNavItem { Label = "Friend Requests", Screen = "Friend Requests" });
        var data = Data.Replace("\"Employee Profile\": [", "\"Friend Request\": [ { \"Friend Request No\": \"FR-0001\", \"Receiver\": \"Le Hoang Nam\", \"Status\": \"Pending\", \"Created By\": \"Vu Thi Lan\" } ], \"Employee Profile\": [");

        var card = Render(bp, data).QuerySelector("[data-view=\"Friend Requests\"] .gal-card")!;

        Assert.Equal("Vu Thi Lan", card.QuerySelector(".gal-title")!.TextContent);
        Assert.Equal("VL", card.QuerySelector(".gal-person-cover .gal-face")!.TextContent);
        Assert.Contains("Confirm", card.QuerySelector(".gal-actions")!.TextContent);
    }

    // ---------------------------------------------------------------- vòng 3 (E2E "Bosch Connect" v4)

    internal static (UxBlueprint Blueprint, string Data) WithNotifications()
    {
        var bp = Blueprint();
        bp.Objects.Add(new UxObject
        {
            Name = "Notification",
            Fields =
            {
                new UxField { Name = "Recipient", Type = UxFieldType.User, System = true },
                new UxField { Name = "Title", System = true },
                new UxField { Name = "Message", Type = UxFieldType.LongText, System = true },
                new UxField { Name = "Is Read", Type = UxFieldType.Bool, System = true },
                Sys("Created At", UxFieldType.DateTime)
            }
        });
        bp.Tasks.Add(new UxTask { Id = "T-30", Name = "Khiếu nại cảnh cáo", Object = "Notification", Kind = UxTaskKind.Edit, Actors = { "Employee" } });
        bp.Screens.Add(new UxScreen
        {
            Id = "S-5", Name = "Notifications", Pattern = UxPattern.Notifications, Object = "Notification", Audience = { "Employee" },
            Actions = { new UxAction { Task = "T-30", Label = "Submit Appeal", Placement = UxPlacement.Row, Prominence = UxProminence.Overflow } }
        });
        bp.Navigation[0].Items.Add(new UxNavItem { Label = "Notifications", Screen = "Notifications" });
        var data = Data.Replace("\"Employee Profile\": [",
            "\"Notification\": [ "
            + "{ \"Recipient\": \"Le Hoang Nam\", \"Title\": \"Post approved\", \"Message\": \"Your post is live.\", \"Is Read\": false, \"Created At\": \"2026-12-18T09:00\" }, "
            + "{ \"Recipient\": \"Le Hoang Nam\", \"Title\": \"New comment\", \"Message\": \"Lan commented on your post.\", \"Is Read\": true, \"Created At\": \"2026-12-17T09:00\" }, "
            + "{ \"Recipient\": \"Le Hoang Nam\", \"Title\": \"Warning\", \"Message\": \"A post was removed.\", \"Is Read\": false, \"Created At\": \"2026-12-16T09:00\" }, "
            + "{ \"Recipient\": \"Vu Thi Lan\", \"Title\": \"Someone else's\", \"Message\": \"Not mine.\", \"Is Read\": false, \"Created At\": \"2026-12-18T10:00\" } ], \"Employee Profile\": [");
        return (bp, data);
    }

    [Fact]
    public void Notifications_AreMyInbox_NewestFirst_UnreadMarked_NoRecipientColumn()
    {
        var (bp, data) = WithNotifications();

        var view = Render(bp, data).QuerySelector("[data-view=\"Notifications\"]")!;

        Assert.Null(view.QuerySelector("table"));
        var items = view.QuerySelectorAll(".notif-item").ToList();
        Assert.Equal(new[] { "Post approved", "New comment", "Warning" }, items.Select(i => i.QuerySelector(".notif-title")!.TextContent).ToArray());
        Assert.Contains("is-unread", items[0].ClassName);
        Assert.DoesNotContain("is-unread", items[1].ClassName);
        Assert.Equal("2", view.QuerySelector(".notif-count")!.TextContent);
        Assert.DoesNotContain("Someone else's", view.TextContent);
        Assert.Contains("Submit Appeal", items[0].QuerySelector(".notif-actions .dropdown-menu")!.TextContent);
        Assert.NotNull(view.QuerySelector("[data-notif-all-read]"));
    }

    [Fact]
    public void ABlankOneToOneConversation_IsNamedAfterItsOtherParticipant_AndKeylessRecordsGetDistinctIds()
    {
        var bp = Blueprint();
        var conversation = bp.Objects.Single(o => o.Name == "Conversation");
        conversation.Fields.Add(new UxField { Name = "Participants", Type = UxFieldType.User });
        var data = Data.Replace("{ \"Conversation No\": \"CV-2\", \"Name\": \"Lunch\" }", "{ \"Conversation No\": \"CV-2\", \"Participants\": \"Le Hoang Nam, Vu Thi Lan\" }");

        var doc = Render(bp, data);

        Assert.Equal("Vu Thi Lan", doc.QuerySelector(".chat-item[data-thread=\"CV-2\"] .chat-name")!.TextContent);
        Assert.Null(PocSpecModel.KeyField(new UxObject { Name = "Friend Request", Fields = { new UxField { Name = "Recipient", Type = UxFieldType.User } } }));
    }
}
