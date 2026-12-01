using ICOGenerator.Application.Usage;
using ICOGenerator.Services.Organization;
using Xunit;

namespace ICOGenerator.Tests.Usage;

// Bảng cây tab "By Department" (Department → Org Unit → Project) thay cho toggle Org Unit | Department cũ.
// Các test chốt chỗ đứng của từng project và bất biến "dòng cha = tổng các con" — người xem đọc số ở dòng
// department như con số roll-up, nên lệch một xu với các dòng con là bảng mất tin cậy.
public class DepartmentUsageTreeTests
{
    private static readonly OrgChart Chart = new(new[]
    {
        new OrgUnitNode("D", "HcP/HRL", null, null, IsDepartment: true),
        new OrgUnitNode("M", "HcP/HRL1", "D", null, IsDepartment: false),
        // Đơn vị lồng hai tầng dưới department: cây chỉ ba cấp nên vẫn đứng ngay dưới department.
        new OrgUnitNode("L", "HcP/HRL1-A", "M", null, IsDepartment: false),
        // Chuỗi cấp trên trỏ ra ngoài dữ liệu: không có department ⇒ tự làm gốc.
        new OrgUnitNode("X", "HcP/ORPHAN", "GONE", null, IsDepartment: false),
    });

    [Fact]
    public void Projects_Are_Placed_Under_Department_OrgUnit_Or_Root_By_Rule()
    {
        var tree = GetUsageOverviewQuery.BuildDepartmentTree(new List<(string, string?, long, decimal)>
        {
            ("Direct", "D", 100, 1m),      // gắn thẳng department
            ("Mid1", "M", 200, 2m),
            ("Mid2", "M", 300, 3m),
            ("Deep", "L", 50, 0.5m),
            ("Orphan", "X", 70, 0.7m),
            ("NoUnit", null, 900, 9m),     // chưa gắn đơn vị — luôn đứng cuối dù đắt nhất
            ("Stale", "DELETED", 10, 0.1m) // mã không còn trong HR ⇒ cùng nhóm chưa gắn
        }, Chart);

        Assert.Equal(new[] { UsageTreeNodeKind.Department, UsageTreeNodeKind.OrgUnit, UsageTreeNodeKind.Unassigned }, tree.Select(n => n.Kind));

        var dept = tree[0];
        Assert.Equal("HcP/HRL", dept.Name);
        Assert.Equal(4, dept.ProjectCount);
        Assert.Equal(650, dept.TotalTokens);
        Assert.Equal(6.5m, dept.Cost);
        // Nhóm Org Unit đứng trước, project gắn thẳng đứng sau; trong mỗi loại xếp theo Cost giảm dần.
        Assert.Equal(new[] { "HcP/HRL1", "HcP/HRL1-A", "Direct" }, dept.Children.Select(c => c.Name));
        Assert.Equal(new[] { "Mid2", "Mid1" }, dept.Children[0].Children.Select(c => c.Name));
        Assert.All(dept.Children[0].Children, p => Assert.Equal(UsageTreeNodeKind.Project, p.Kind));

        var orphan = tree[1];
        Assert.Equal("X", orphan.Code);
        Assert.Equal("Orphan", Assert.Single(orphan.Children).Name);

        var unassigned = tree[2];
        Assert.Null(unassigned.Code);
        Assert.Equal(new[] { "NoUnit", "Stale" }, unassigned.Children.Select(c => c.Name));
    }

    [Fact]
    public void Every_Group_Row_Equals_The_Sum_Of_Its_Children()
    {
        var tree = GetUsageOverviewQuery.BuildDepartmentTree(new List<(string, string?, long, decimal)>
        {
            ("A", "M", 123, 0.0123m), ("B", "L", 456, 0.0456m), ("C", "D", 789, 0.0789m), ("E", "X", 1, 0.0001m)
        }, Chart);

        void Check(UsageTreeNode node)
        {
            if (node.Children.Count == 0) return;
            Assert.Equal(node.Children.Sum(c => c.Cost), node.Cost);
            Assert.Equal(node.Children.Sum(c => c.TotalTokens), node.TotalTokens);
            Assert.Equal(node.Children.Sum(c => c.ProjectCount), node.ProjectCount);
            foreach (var child in node.Children) Check(child);
        }

        foreach (var root in tree) Check(root);
        // Không project nào bị rơi khỏi cây.
        Assert.Equal(0.1369m, tree.Sum(r => r.Cost));
        Assert.Equal(4, tree.Sum(r => r.ProjectCount));
    }

    [Fact]
    public void Empty_Input_Gives_Empty_Tree()
        => Assert.Empty(GetUsageOverviewQuery.BuildDepartmentTree(new List<(string, string?, long, decimal)>(), Chart));
}
