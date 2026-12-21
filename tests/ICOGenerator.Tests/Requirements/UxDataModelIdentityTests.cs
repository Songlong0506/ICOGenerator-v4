using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

/// <summary>
/// Bản ghi được đối tượng khác tham chiếu tới phải định danh được. Ca gốc: E2E "Bosch Connect" v2 — Post và Conversation
/// không có mã, khoá rơi về trường đầu tiên là một lựa chọn ("Post Type", "Conversation Type"), bình luận và tin nhắn trỏ
/// tới "Company News" / "One-to-One" (bài nào? hội thoại nào?), agent POC thêm dấu cách vào cuối giá trị để né luật khoá
/// không trùng; Group có "Status" hệ thống mang format nên bảng nhóm lấy Status làm cột mã.
/// </summary>
public sealed class UxDataModelIdentityTests
{
    private static List<UxObject> Social() => new()
    {
        new UxObject
        {
            Name = "Post",
            Fields =
            {
                new UxField { Name = "Post Type", Type = UxFieldType.Enum, Options = { "Personal", "Company News" } },
                new UxField { Name = "Content", Type = UxFieldType.LongText }
            }
        },
        new UxObject
        {
            Name = "Comment",
            Fields =
            {
                new UxField { Name = "Post", Type = UxFieldType.Reference, Reference = "Post", Required = true },
                new UxField { Name = "Content", Type = UxFieldType.LongText }
            }
        },
        new UxObject { Name = "Group", Fields = { new UxField { Name = "Name" }, new UxField { Name = "Description", Type = UxFieldType.LongText } } },
        new UxObject { Name = "Membership", Fields = { new UxField { Name = "Group", Type = UxFieldType.Reference, Reference = "Group" } } }
    };

    [Fact]
    public void AReferencedObjectWithoutAnIdentifier_GetsASystemCode_First()
    {
        var objects = Social();

        UxDataModelBuilder.Repair(objects);

        var key = objects[0].Fields[0];
        Assert.Equal("Post No", key.Name);
        Assert.True(key.System && key.Unique);
        Assert.Equal("POST-####", key.Format);
        Assert.Equal("Post No", PocSpecModel.KeyField(objects[0])!.Name);
        Assert.DoesNotContain(objects[2].Fields, f => f.Name == "Group No");   // "Name" đứng đầu đã định danh
        Assert.DoesNotContain(objects[1].Fields, f => f.Name == "Comment No"); // không ai trỏ tới bình luận
    }

    [Fact]
    public void ACodeTheUserRemoved_IsNotAddedBack()
    {
        var objects = Social();
        objects[0].RemovedFields.Add("Post No");

        UxDataModelBuilder.Repair(objects);

        Assert.DoesNotContain(objects[0].Fields, f => f.Name == "Post No");
    }

    [Theory]
    [InlineData("Friend Request", "FR")]
    [InlineData("Conversation", "CONV")]
    [InlineData("Post", "POST")]
    public void CodePrefix_IsInitialsOrTheFirstFourLetters(string name, string prefix) =>
        Assert.Equal(prefix, UxDataModelBuilder.CodePrefix(name));

    [Fact]
    public void ASystemStatusWithAFormat_IsNeverTheKey()
    {
        var group = new UxObject
        {
            Name = "Group",
            Fields =
            {
                new UxField { Name = "Name" },
                new UxField { Name = "Status", Type = UxFieldType.Text, System = true, Format = "Created" }
            }
        };

        Assert.Equal("Name", PocSpecModel.KeyField(group)!.Name);
    }

    [Fact]
    public void AKeyThatFellBackToAChoice_MayRepeat()
    {
        var bp = new UxBlueprint
        {
            Objects = { new UxObject { Name = "Conversation", Fields = { new UxField { Name = "Conversation Type", Type = UxFieldType.Enum, Options = { "One-to-One", "Group" } } } } }
        };
        var spec = PocSpecStore.Parse("""{ "schemaVersion": 1, "appName": "X", "data": { "Conversation": [ { "Conversation Type": "One-to-One" }, { "Conversation Type": "One-to-One" } ] }, "screens": [] }""", out var error)
                   ?? throw new InvalidOperationException(error);

        Assert.DoesNotContain(PocSpecValidator.Validate(new PocSpecModel(bp), spec).Errors, e => e.Contains("used by two records"));
    }
}
