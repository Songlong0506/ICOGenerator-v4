using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

/// <summary>
/// Chức năng người dùng đã chốt (mục «Chức năng &amp; luồng» của bản đồ bao phủ) phải có tác vụ THẬT nhận — không chỉ
/// các bước của bảng luồng. Ca gốc: E2E "Bosch Connect", Messenger / trang cá nhân / sáu cảm xúc đã chốt trong buổi
/// phỏng vấn nhưng không nằm trong luồng duyệt nào, nên rơi khỏi danh mục tác vụ, Brief và bản demo.
/// </summary>
public sealed class UxInventoryFeatureCoverageTests
{
    private static readonly List<UxTask> Tasks = new()
    {
        new UxTask { Id = "T-1", Name = "Gửi tin nhắn", Object = "Message", Kind = UxTaskKind.Create },
        new UxTask { Id = "T-2", Name = "Báo cáo bài vi phạm", Object = "Post", Kind = UxTaskKind.Transition }
    };

    [Fact]
    public void FeatureWithARealTask_IsCovered_TheOthersAreMissing()
    {
        var confirmed = new[] { "Messenger: nhắn 1–1, chat nhóm, gửi ảnh", "Trang cá nhân có ảnh bìa, phòng ban, chức danh" };
        var covers = new[] { new UxFeatureCover { Feature = "Messenger: nhắn 1–1, chat nhóm, gửi ảnh", Tasks = { "Gửi tin nhắn" } } };

        var missing = UxInventoryBuilder.UncoveredFeatures(confirmed, covers, Tasks);

        Assert.Equal(new[] { "Trang cá nhân có ảnh bìa, phòng ban, chức danh" }, missing);
    }

    [Fact]
    public void ATaskNameThatIsNotInTheCatalog_DoesNotCover()
    {
        var confirmed = new[] { "Sáu loại cảm xúc trên bài viết" };
        var covers = new[] { new UxFeatureCover { Feature = "Sáu loại cảm xúc trên bài viết", Tasks = { "Bày tỏ cảm xúc" } } };

        Assert.Single(UxInventoryBuilder.UncoveredFeatures(confirmed, covers, Tasks));
    }

    [Fact]
    public void FeatureTextCopiedLoosely_StillMatches_AndNoConfirmedFeatures_MeansNothingMissing()
    {
        var confirmed = new[] { "Messenger: nhắn 1–1, chat nhóm, gửi ảnh." };
        var covers = new[] { new UxFeatureCover { Feature = "messenger: nhắn 1–1, chat nhóm", Tasks = { "gửi tin nhắn" } } };

        Assert.Empty(UxInventoryBuilder.UncoveredFeatures(confirmed, covers, Tasks));
        Assert.Empty(UxInventoryBuilder.UncoveredFeatures(Array.Empty<string>(), null, Tasks));
    }

    [Fact]
    public void AShortPhrase_DoesNotCoverALongFeature()
    {
        var confirmed = new[] { "Messenger: nhắn 1–1, chat nhóm, gửi ảnh, thu hồi tin, ghim hội thoại" };
        var covers = new[] { new UxFeatureCover { Feature = "Messenger", Tasks = { "Gửi tin nhắn" } } };

        Assert.Single(UxInventoryBuilder.UncoveredFeatures(confirmed, covers, Tasks));
    }
}
