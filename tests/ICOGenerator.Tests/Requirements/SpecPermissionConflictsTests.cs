using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Spec;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Điểm lệch giữa bản thiết kế UX và bảng phân quyền trước bước sinh spec. Dữ liệu dựng theo ca thật PTW
// (2026-12-06): «Confirm LOTO» giao cho Bosch Electrician và vai này có màn riêng, nhưng dòng LOTO của bảng phân
// quyền để trống. Test chốt: (1) tác vụ của NGƯỜI mà không vai nào có quyền ⇒ một điểm lệch kèm nhãn nút; (2) vai
// có màn mà không có quyền nào ⇒ một điểm lệch; (3) tác vụ của "Hệ thống" để trống là đúng, không phải lệch;
// (4) thiếu một trong hai bảng ⇒ không có gì để đối chiếu.
public class SpecPermissionConflictsTests
{
    [Fact]
    public void HumanTaskWithNoGrant_AndRoleWithoutAnyPermission_AreReported()
    {
        var conflicts = SpecPermissionConflicts.Find(Blueprint(), Matrix());

        Assert.Equal(2, conflicts.Count);
        Assert.Contains(conflicts, c => c.Contains("«Confirm LOTO»", StringComparison.Ordinal)
                                        && c.Contains("giao cho Bosch Electrician", StringComparison.Ordinal));
        Assert.Contains(conflicts, c => c.Contains("Vai «Bosch Electrician» có màn trong bản thiết kế (Permit Detail)", StringComparison.Ordinal));
    }

    [Fact]
    public void SystemTaskWithNoGrant_IsNotAConflict()
    {
        var conflicts = SpecPermissionConflicts.Find(Blueprint(), Matrix());

        Assert.DoesNotContain(conflicts, c => c.Contains("Tự chuyển sang Expired", StringComparison.Ordinal));
    }

    [Fact]
    public void MatchingTables_HaveNoConflict()
    {
        var conflicts = SpecPermissionConflicts.Find(Blueprint(), Matrix(electricianCanConfirm: true));

        Assert.Empty(conflicts);
    }

    [Fact]
    public void MissingEitherTable_HasNothingToCompare()
    {
        Assert.Empty(SpecPermissionConflicts.Find(null, Matrix()));
        Assert.Empty(SpecPermissionConflicts.Find(Blueprint(), null));
    }

    private static string Blueprint()
    {
        var bp = new UxBlueprint
        {
            Tasks =
            {
                new UxTask { Id = "T-01", Name = "Tạo đề nghị", Actors = { "Bosch PIC" } },
                new UxTask { Id = "T-40", Name = "Xác nhận LOTO", Actors = { "Bosch Electrician" } },
                new UxTask { Id = "T-25", Name = "Tự chuyển sang Expired", Actors = { "Hệ thống" } }
            },
            Screens =
            {
                new UxScreen
                {
                    Name = "Permit List", Pattern = UxPattern.List, Audience = { "Bosch PIC" },
                    Actions = { new UxAction { Task = "T-01", Label = "New Permit" }, new UxAction { Task = "T-25", Label = "Show Expired Permits" } }
                },
                new UxScreen
                {
                    Name = "Permit Detail", Pattern = UxPattern.Detail, Audience = { "Bosch PIC", "Bosch Electrician" },
                    Actions = { new UxAction { Task = "T-40", Label = "Confirm LOTO" } }
                }
            },
            Navigation = { new UxNavigation { Role = "Bosch Electrician", Landing = "Permit List" } }
        };
        return UxBlueprintBuilder.Serialize(bp);
    }

    private static string Matrix(bool electricianCanConfirm = false)
    {
        PermissionMatrixRow Row(string task, string screen, string function, params (string Role, string Scope)[] grants) => new()
        {
            TaskId = task,
            Screen = screen,
            Function = function,
            Grants = grants.Select(g => new PermissionGrant { Role = g.Role, Scope = g.Scope }).ToList()
        };

        var rows = new List<PermissionMatrixRow>
        {
            Row("T-01", "Permit List", "Tạo đề nghị", ("Bosch PIC", PermissionScope.Own), ("Bosch Electrician", PermissionScope.None)),
            Row("T-40", "Permit Detail", "Xác nhận LOTO", ("Bosch PIC", PermissionScope.None),
                ("Bosch Electrician", electricianCanConfirm ? PermissionScope.All : PermissionScope.None)),
            Row("T-25", "Permit List", "Tự chuyển sang Expired", ("Bosch PIC", PermissionScope.None), ("Bosch Electrician", PermissionScope.None))
        };
        return JsonSerializer.Serialize(rows);
    }
}
