using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Requirements;
using Xunit;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Requirements.Spec;

namespace ICOGenerator.Tests.Requirements;

// §6b của AI Design Spec do code dựng từ bảng phân quyền đã chốt (không còn để model chép). Các test chốt: khuôn
// dòng mà PocSpec đọc vai (VIEW AS + audit POC) vẫn đọc ra ĐÚNG các vai có quyền — không vai bịa từ dòng "chưa vai
// nào", không vai mang theo phạm vi; phạm vi thành điều kiện lọc; vị trí sau §6; chạy lại không nhân đôi.
public class PermissionSpecSectionTests
{
    private static string Matrix() => JsonSerializer.Serialize(new List<PermissionMatrixRow>
    {
        new()
        {
            TaskId = "T-01", Screen = "Permit List", Function = "Create permit", Condition = "chỉ khi chưa submit",
            Grants =
            {
                new PermissionGrant { Role = "Bosch PIC", Scope = PermissionScope.Own },
                new PermissionGrant { Role = "Area Owner", Scope = PermissionScope.Unit },
                new PermissionGrant { Role = "HSE Officer", Scope = PermissionScope.All },
                new PermissionGrant { Role = "Contractor", Scope = PermissionScope.None }
            }
        },
        new()
        {
            TaskId = "T-02", Screen = "LOTO Board", Function = "Confirm LOTO",
            Grants = { new PermissionGrant { Role = "Bosch PIC" }, new PermissionGrant { Role = "Contractor" } }
        }
    });

    [Fact]
    public void Render_OneLinePerTask_WithScopeAsFilterCondition()
    {
        var section = PermissionSpecSection.Render(Matrix());

        Assert.StartsWith(PermissionSpecSection.Heading + "\n", section.Replace("\r\n", "\n"));
        Assert.Contains("- PM-1 (Permit List): Create permit — Bosch PIC (của mình), Area Owner (của đơn vị), HSE Officer (tất cả)", section);
        Assert.Contains("  - Bosch PIC: của mình — lọc: chỉ bản ghi do chính người đang xem tạo/đứng tên", section);
        Assert.Contains("  - Area Owner: của đơn vị — lọc: bản ghi của nhân sự/đơn vị mà người đang xem phụ trách", section);
        Assert.Contains("  - Điều kiện: chỉ khi chưa submit", section);
        Assert.Contains("- PM-2 (LOTO Board): Confirm LOTO — (chưa vai nào có quyền)", section);
    }

    // Không lặp lại ở từng dòng thứ câu dẫn đầu mục đã nói: phạm vi «tất cả» không có dòng lọc, không có dòng
    // "Ẩn với", dòng chưa vai nào có quyền không kèm câu giải thích riêng.
    [Fact]
    public void Render_DoesNotRepeatPerRowWhatTheLeadSays()
    {
        var section = PermissionSpecSection.Render(Matrix());

        Assert.DoesNotContain("  - HSE Officer:", section);
        Assert.DoesNotContain("Ẩn với", section);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(section, "ẩn với mọi vai"));
    }

    [Fact]
    public void RenderedSection_ParsesToExactlyTheGrantedRoles()
    {
        var spec = PermissionSpecSection.Apply("# AI Design Spec\n## 6. Screens To Generate\n### 6.1. Permit List\n## 7. UI/UX Direction\n", Matrix());

        var roles = PocSpec.Parse(spec).Roles;

        Assert.Equal(new[] { "Bosch PIC", "Area Owner", "HSE Officer" }, roles);
    }

    [Fact]
    public void Apply_ReplacesModelSection_RightAfterSection6_AndIsIdempotent()
    {
        const string spec = "# AI Design Spec\n## 6. Screens To Generate\n### 6.1. Permit List\n- a\n"
                            + "## 7. UI/UX Direction\n- b\n## 6b. Permission Matrix\n- PM-1 (X): bịa — Ai Đó (tất cả)\n## 8. Business Rules\n- BR-1: x\n";

        var once = PermissionSpecSection.Apply(spec, Matrix());
        var twice = PermissionSpecSection.Apply(once, Matrix());

        Assert.Equal(once, twice);
        Assert.DoesNotContain("Ai Đó", once);
        Assert.True(once.IndexOf("- a", StringComparison.Ordinal) < once.IndexOf("## 6b.", StringComparison.Ordinal));
        Assert.True(once.IndexOf("## 6b.", StringComparison.Ordinal) < once.IndexOf("## 7.", StringComparison.Ordinal));
        Assert.Contains("## 8. Business Rules\n- BR-1: x", once);
    }

    [Fact]
    public void NoConfirmedMatrix_WritesNone()
    {
        var spec = PermissionSpecSection.Apply("# AI Design Spec\n## 6. Screens To Generate\n### 6.1. A\n## 7. UI/UX Direction\n", null);

        Assert.Contains("## 6b. Permission Matrix\n- Không có\n\n## 7. UI/UX Direction", spec);
        Assert.Empty(PocSpec.Parse(spec).Roles);
    }
}
