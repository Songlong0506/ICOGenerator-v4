using ICOGenerator.Localization;
using ICOGenerator.Data;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Organization;
using Microsoft.EntityFrameworkCore;
using ICOGenerator.Services.Llm.Cost;

namespace ICOGenerator.Application.Usage;

// Bốn vế chi phí của biểu đồ "Monthly cost" — cùng bốn phần rời nhau (và cùng bốn màu) với thanh token
// ở cột Total Tokens (token-usage.js): đọc cache / ghi cache / input trả đủ giá / output. Cộng lại đúng bằng
// Cost. Cột cao theo $ nên đoạn "cache read" thường rất mỏng dù chiếm phần lớn token — đó chính là phần
// cache tiết kiệm được.
public record MonthlyUsageItem(int Year, int Month, long PromptTokens, long CachedPromptTokens, long CacheWritePromptTokens, long CompletionTokens, long TotalTokens, int CallCount, decimal CacheReadCost, decimal CacheWriteCost, decimal UncachedInputCost, decimal OutputCost, decimal Cost);

// OrgUnitName: đơn vị (orgUnit) mà project gắn trực tiếp — KHÔNG roll-up lên phòng ban.
// Project chưa gắn đơn vị → "(Chưa gắn đơn vị)".
// CachedPromptTokens / CacheWritePromptTokens: như ModelUsageItem — dựng thanh xếp chồng ở cột Total Tokens.
public record ProjectUsageItem(Guid ProjectId, string ProjectName, string OrgUnitName, long PromptTokens, long CachedPromptTokens, long CacheWritePromptTokens, long CompletionTokens, long TotalTokens, DateTime? LastCallAt, decimal Cost)
{
    public double CacheHitPercent => PromptTokens <= 0 ? 0 : Math.Round(CachedPromptTokens * 100d / PromptTokens, 1);
}

// Loại một dòng trong bảng cây tab "By Department" — quyết định badge ở cột Type và dòng có mở ra được không.
// Unassigned = nhóm project chưa gắn đơn vị (hoặc mã đơn vị không còn trong dữ liệu HR). Không lưu DB.
public enum UsageTreeNodeKind { Department, OrgUnit, Project, Unassigned }

// Một dòng của bảng cây tab "By Department", tối đa ba cấp: Department → Org Unit → Project.
// - Gốc là department gần nhất chứa đơn vị của project (OrgChart.FindDepartment), số liệu đã ROLL-UP.
// - Cấp giữa là đơn vị project gắn TRỰC TIẾP; đơn vị lồng nhiều tầng dưới department vẫn đứng ngay dưới
//   department (cây chỉ có ba cấp). Project gắn thẳng vào department thì đứng ngay dưới department.
// - Đơn vị mà chuỗi cấp trên không dẫn tới department nào thì tự làm gốc (Kind = OrgUnit) — bảng phải cộng
//   ĐỦ chi phí, thà hiện một nhóm lẻ còn hơn giấu đi.
// Bất biến: TotalTokens/Cost của một dòng = tổng của các con; ProjectCount = số project trong nhánh.
public record UsageTreeNode(UsageTreeNodeKind Kind, string? Code, string Name, int ProjectCount, long TotalTokens, decimal Cost, IReadOnlyList<UsageTreeNode> Children);

// CachedPromptTokens: phần PromptTokens được provider đọc lại từ cache (đã NẰM TRONG PromptTokens).
// CacheWritePromptTokens: phần PromptTokens vừa GHI vào cache — cũng nằm trong PromptTokens, rời với phần đọc;
// hai số này cùng PromptTokens/CompletionTokens dựng thanh xếp chồng ở cột Total Tokens (token-usage.js).
// Mỗi dòng là MỘT cặp (ModelId, Endpoint) — cùng model gọi qua hai endpoint là hai dòng, để biết mỗi endpoint
// tốn bao nhiêu (đơn giá cũng theo đúng cặp đó, xem ModelPriceBook.PriceFor).
// Endpoint: URL đầy đủ ghi trong log lúc gọi; null = log cũ, ghi trước khi log lưu endpoint (đơn giá khi đó lùi
// về bản AiModel khai trước của ModelId).
// CacheHitPercent là thước đo đáng nhìn nhất của tối ưu prompt: prefix ổn định thì số này lên, chi phí xuống.
// CachedInputPricePerMillionTokens = 0 ⇒ chưa khai báo giá cache ⇒ Cost tính phần cache theo giá input đầy đủ.
public record ModelUsageItem(
    string ModelId,
    long PromptTokens,
    long CachedPromptTokens,
    long CacheWritePromptTokens,
    long CompletionTokens,
    long TotalTokens,
    string? Endpoint,
    decimal InputPricePerMillionTokens,
    decimal CachedInputPricePerMillionTokens,
    decimal OutputPricePerMillionTokens,
    bool HasPrice,
    decimal Cost)
{
    public double CacheHitPercent => PromptTokens <= 0 ? 0 : Math.Round(CachedPromptTokens * 100d / PromptTokens, 1);
}

// TotalTokens: chỉ dùng làm mẫu số cho các % ở bảng project/department. Các tổng khác (prompt/completion/
// cost, token & chi phí tháng hiện tại) từng có ở đây nhưng không section nào của view đọc tới — bỏ đi.
public record UsageOverviewVm(
    long TotalTokens,
    bool HasAnyPricing,
    IReadOnlyList<MonthlyUsageItem> MonthlyUsage,
    IReadOnlyList<ModelUsageItem> ModelUsage,
    IReadOnlyList<ProjectUsageItem> ProjectUsage,
    // Bảng cây tab "By Department" (Department → Org Unit → Project), xem UsageTreeNode.
    IReadOnlyList<UsageTreeNode> DepartmentTree,
    // Bộ lọc năm cho biểu đồ "Monthly cost". Dropdown chỉ cho chọn năm (không còn "12 tháng gần nhất"),
    // nên SelectedYear luôn có giá trị và query trả trọn 12 tháng (01–12) của năm đó (view tự bỏ các tháng trống ở đầu năm).
    // SelectedYearTokens / SelectedYearCost: tổng token & chi phí của năm đang chọn (gộp vào card biểu đồ).
    // AvailableYears: các năm có dữ liệu (giảm dần).
    int SelectedYear,
    long SelectedYearTokens,
    decimal SelectedYearCost,
    IReadOnlyList<int> AvailableYears);

public class GetUsageOverviewQuery
{
    private const int MonthsToShow = 12;

    private readonly AppDbContext _db;
    private readonly OrgChartProvider _orgChart;

    public GetUsageOverviewQuery(AppDbContext db, OrgChartProvider orgChart)
    {
        _db = db;
        _orgChart = orgChart;
    }

    public async Task<UsageOverviewVm> ExecuteAsync(int? year = null)
    {
        // Bảng giá theo ModelId — cùng một nguồn với bảng chất lượng và BudgetGuard, nên trần ngân sách
        // luôn tính ra đúng con số hiển thị ở màn hình này (xem ModelPriceBook).
        var prices = await ModelPriceBook.LoadAsync(_db);

        decimal CostFor(string? modelId, string? endpoint, long prompt, long cached, long completion)
            => prices.CostFor(modelId, prompt, cached, completion, endpoint);

        // Tách chi phí một nhóm lời gọi thành bốn vế cho biểu đồ theo tháng (trục $). Mọi vế đều đi qua
        // CostFor nên dùng đúng đơn giá (kể cả giá cache rơi về giá input khi chưa khai báo). LlmCost.Usd tuyến
        // tính nên: phần input = CostFor(prompt, cached, 0); phần đọc cache = CostFor(c, c, 0) (toàn bộ c token
        // tính giá cache); phần còn lại của input trả đủ giá input, chia tiếp theo token giữa ghi cache (ghi
        // cache không có phụ phí — LlmCost không tách giá riêng) và uncached. Bốn vế cộng lại đúng bằng CostFor.
        (decimal CacheRead, decimal CacheWrite, decimal Uncached, decimal Output) CostParts(
            string? modelId, string? endpoint, long prompt, long cached, long cacheWrite, long completion)
        {
            var billablePrompt = Math.Max(prompt, 0);
            var c = Math.Clamp(cached, 0, billablePrompt);
            var cw = Math.Clamp(cacheWrite, 0, billablePrompt - c);
            var inputCost = CostFor(modelId, endpoint, billablePrompt, c, 0);
            var cacheReadCost = CostFor(modelId, endpoint, c, c, 0);
            var cacheWriteCost = CostFor(modelId, endpoint, cw, 0, 0);
            return (cacheReadCost, cacheWriteCost, inputCost - cacheReadCost - cacheWriteCost, CostFor(modelId, endpoint, 0, 0, completion));
        }

        var now = DateTime.UtcNow;

        // One pass over the whole call-log table, aggregated at the finest grain every section below
        // needs — project + run + month + model + endpoint. Each section re-aggregates this in memory: sums, counts
        // and maxes all compose, and per-token cost is linear in (prompt, completion) for a fixed model,
        // so summing CostFor over these rows equals computing it on the coarser groups. One table scan
        // instead of four. ModelId/ProjectName are bounded columns (≤ nvarchar(200)).
        var logRaw = await _db.AgentModelCallLogs
            .AsNoTracking()
            .GroupBy(x => new
            {
                x.ProjectId,
                ProjectName = x.Project!.Name,
                ProjectOrgUnitCode = x.Project!.OrgUnitCode,
                x.WorkflowRunId,
                x.CreatedAt.Year,
                x.CreatedAt.Month,
                x.ModelId,
                x.Endpoint
            })
            .Select(g => new
            {
                g.Key.ProjectId,
                g.Key.ProjectName,
                g.Key.ProjectOrgUnitCode,
                g.Key.WorkflowRunId,
                g.Key.Year,
                g.Key.Month,
                g.Key.ModelId,
                g.Key.Endpoint,
                PromptTokens = g.Sum(x => (long)x.PromptTokens),
                CachedPromptTokens = g.Sum(x => (long)x.CachedPromptTokens),
                CacheWritePromptTokens = g.Sum(x => (long)x.CacheWritePromptTokens),
                CompletionTokens = g.Sum(x => (long)x.CompletionTokens),
                TotalTokens = g.Sum(x => (long)x.TotalTokens),
                CallCount = g.Count(),
                LastCalledAt = g.Max(x => (DateTime?)x.CreatedAt)
            })
            .ToListAsync();

        // ----- Theo (model, endpoint) (toàn thời gian); cũng là nguồn cộng ra tổng token + tổng chi phí -----
        // So khớp không phân biệt hoa thường — cùng cách ModelPriceBook tra đơn giá.
        var models = logRaw
            .GroupBy(x => (ModelId: x.ModelId ?? string.Empty, Endpoint: (x.Endpoint ?? string.Empty).Trim()), ModelEndpointKeyComparer.Instance)
            .Select(g =>
            {
                var modelId = g.Key.ModelId;
                var endpoint = string.IsNullOrEmpty(g.Key.Endpoint) ? null : g.Key.Endpoint;
                var promptTokens = g.Sum(x => x.PromptTokens);
                var cachedPromptTokens = g.Sum(x => x.CachedPromptTokens);
                var cacheWritePromptTokens = g.Sum(x => x.CacheWritePromptTokens);
                var completionTokens = g.Sum(x => x.CompletionTokens);
                var totalTokens = g.Sum(x => x.TotalTokens);
                var price = prices.PriceFor(modelId, endpoint);
                return new ModelUsageItem(
                    string.IsNullOrWhiteSpace(modelId) ? "(unknown)" : modelId,
                    promptTokens,
                    cachedPromptTokens,
                    cacheWritePromptTokens,
                    completionTokens,
                    totalTokens,
                    endpoint,
                    price.Input,
                    price.CachedInput,
                    price.Output,
                    prices.HasPrice(modelId, endpoint),
                    CostFor(modelId, endpoint, promptTokens, cachedPromptTokens, completionTokens));
            })
            .OrderByDescending(x => x.Cost)
            .ThenByDescending(x => x.TotalTokens)
            .ToList();

        var totalTokens = models.Sum(x => x.TotalTokens);

        // Các năm có dữ liệu, để đổ vào dropdown chọn năm; luôn kèm năm hiện tại dù chưa có log nào.
        var availableYears = logRaw.Select(x => x.Year)
            .Append(now.Year)
            .Distinct()
            .OrderByDescending(y => y)
            .ToList();

        // year hợp lệ khi có trong danh sách năm; ngược lại (null hoặc năm lạ) → mặc định về năm hiện tại.
        var selectedYear = year is int y && availableYears.Contains(y) ? y : now.Year;

        // ----- Theo tháng -----
        // Luôn hiện trọn 01–12 của năm đang chọn.
        var firstMonth = new DateTime(selectedYear, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // rows ngoài cửa sổ tự bị loại vì vòng lặp chỉ duyệt 12 tháng.
        var monthly = Enumerable.Range(0, MonthsToShow)
            .Select(offset =>
            {
                var month = firstMonth.AddMonths(offset);
                var rows = logRaw.Where(x => x.Year == month.Year && x.Month == month.Month).ToList();
                var parts = rows
                    .Select(x => CostParts(x.ModelId, x.Endpoint, x.PromptTokens, x.CachedPromptTokens, x.CacheWritePromptTokens, x.CompletionTokens))
                    .ToList();
                var cacheReadCost = parts.Sum(p => p.CacheRead);
                var cacheWriteCost = parts.Sum(p => p.CacheWrite);
                var uncachedCost = parts.Sum(p => p.Uncached);
                var outputCost = parts.Sum(p => p.Output);
                return new MonthlyUsageItem(
                    month.Year,
                    month.Month,
                    rows.Sum(x => x.PromptTokens),
                    rows.Sum(x => x.CachedPromptTokens),
                    rows.Sum(x => x.CacheWritePromptTokens),
                    rows.Sum(x => x.CompletionTokens),
                    rows.Sum(x => x.TotalTokens),
                    rows.Sum(x => x.CallCount),
                    cacheReadCost,
                    cacheWriteCost,
                    uncachedCost,
                    outputCost,
                    cacheReadCost + cacheWriteCost + uncachedCost + outputCost);
            })
            .ToList();

        // Tổng token & chi phí của NĂM ĐANG CHỌN — cộng thẳng từ 12 tháng vừa dựng (gộp vào card biểu đồ).
        var selectedYearTokens = monthly.Sum(x => x.TotalTokens);
        var selectedYearCost = monthly.Sum(x => x.Cost);

        // Nạp cây OrgUnits một lần: giải tên đơn vị cho bảng project và dựng bảng cây tab "By Department".
        var chart = await _orgChart.GetAsync();
        var resolveOrgUnit = BuildOrgUnitResolver(chart);

        // ----- Theo project (gộp lại từ logRaw) -----
        // Mỗi project chỉ gắn một OrgUnitCode nên lấy bản đầu của nhóm là đủ để giải ra đơn vị.
        var projectGroups = logRaw
            .GroupBy(x => new { x.ProjectId, x.ProjectName })
            .Select(g => new
            {
                g.Key.ProjectId,
                g.Key.ProjectName,
                g.First().ProjectOrgUnitCode,
                Item = new ProjectUsageItem(
                    g.Key.ProjectId,
                    g.Key.ProjectName,
                    resolveOrgUnit(g.First().ProjectOrgUnitCode).Name,
                    g.Sum(x => x.PromptTokens),
                    g.Sum(x => x.CachedPromptTokens),
                    g.Sum(x => x.CacheWritePromptTokens),
                    g.Sum(x => x.CompletionTokens),
                    g.Sum(x => x.TotalTokens),
                    g.Max(x => x.LastCalledAt),
                    g.Sum(x => CostFor(x.ModelId, x.Endpoint, x.PromptTokens, x.CachedPromptTokens, x.CompletionTokens)))
            })
            .ToList();

        var projects = projectGroups
            .Select(x => x.Item)
            .OrderByDescending(x => x.TotalTokens)
            .ToList();

        // ----- Bảng cây Department → Org Unit → Project -----
        var departmentTree = BuildDepartmentTree(
            projectGroups.Select(x => (x.ProjectName, x.ProjectOrgUnitCode, x.Item.TotalTokens, x.Item.Cost)).ToList(),
            chart);

        var hasAnyPricing = prices.HasAnyPricing;

        return new UsageOverviewVm(
            totalTokens,
            hasAnyPricing,
            monthly,
            models,
            projects,
            departmentTree,
            selectedYear,
            selectedYearTokens,
            selectedYearCost,
            availableYears);
    }

    // Dựng hàm giải ĐƠN VỊ TRỰC TIẾP: lấy chính orgUnit mà project gắn (không roll-up lên phòng ban).
    // Mã không còn tồn tại hoặc project chưa gắn đơn vị rơi vào nhóm "(Chưa gắn đơn vị)".
    private static Func<string?, (string? Code, string Name)> BuildOrgUnitResolver(OrgChart chart)
    {
        return orgUnitCode =>
        {
            var unit = chart.Find(orgUnitCode);
            return unit == null ? (null, Loc.T("GetUsageOverviewQuery.BuildOrgUnitResolver")) : (unit.Code, unit.DisplayName);
        };
    }

    // Dựng bảng cây tab "By Department" từ các project đã cộng dồn (mỗi project một dòng). Xếp chỗ từng project
    // theo luật ở UsageTreeNode rồi cộng ngược lên — tổng của dòng cha luôn bằng tổng các con vì cùng cộng từ
    // một danh sách project. Mỗi cấp: nhóm (Org Unit) đứng trước, project gắn thẳng đứng sau, cùng xếp theo
    // Cost rồi Total Tokens giảm dần (như danh sách thư mục: thư mục trước, tệp sau). Nhóm chưa gắn đơn vị luôn
    // đứng cuối.
    // Chỗ của một project trong cây: gốc (department / đơn vị lẻ / nhóm chưa gắn) + đơn vị cấp giữa (null = đứng
    // thẳng dưới gốc) + dòng project.
    private sealed record TreePlacement(UsageTreeNodeKind RootKind, string? RootCode, string RootName, OrgUnitNode? Mid, UsageTreeNode Leaf);

    internal static IReadOnlyList<UsageTreeNode> BuildDepartmentTree(
        IReadOnlyList<(string ProjectName, string? OrgUnitCode, long TotalTokens, decimal Cost)> projects,
        OrgChart chart)
    {
        var placed = projects.Select(p =>
        {
            var leaf = new UsageTreeNode(UsageTreeNodeKind.Project, null, p.ProjectName, 1, p.TotalTokens, p.Cost, Array.Empty<UsageTreeNode>());
            var unit = chart.Find(p.OrgUnitCode);
            if (unit == null)
                return new TreePlacement(UsageTreeNodeKind.Unassigned, null, Loc.T("GetUsageOverviewQuery.BuildDepartmentResolver"), null, leaf);

            var department = chart.FindDepartment(unit.Code);
            if (department == null)
                return new TreePlacement(UsageTreeNodeKind.OrgUnit, unit.Code, unit.DisplayName, null, leaf);

            var mid = string.Equals(department.Code, unit.Code, StringComparison.OrdinalIgnoreCase) ? null : unit;
            return new TreePlacement(UsageTreeNodeKind.Department, department.Code, department.DisplayName, mid, leaf);
        }).ToList();

        static IReadOnlyList<UsageTreeNode> Ordered(IEnumerable<UsageTreeNode> nodes) => nodes
            .OrderBy(n => n.Kind == UsageTreeNodeKind.Project ? 1 : 0)
            .ThenByDescending(n => n.Cost)
            .ThenByDescending(n => n.TotalTokens)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        static UsageTreeNode Group(UsageTreeNodeKind kind, string? code, string name, IReadOnlyList<UsageTreeNode> children) =>
            new(kind, code, name,
                children.Sum(c => c.ProjectCount),
                children.Sum(c => c.TotalTokens),
                children.Sum(c => c.Cost),
                Ordered(children));

        var roots = placed
            .GroupBy(x => x.RootCode ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(rootGroup =>
            {
                var root = rootGroup.First();
                var orgUnits = rootGroup
                    .Where(x => x.Mid != null)
                    .GroupBy(x => x.Mid!.Code, StringComparer.OrdinalIgnoreCase)
                    .Select(g => Group(UsageTreeNodeKind.OrgUnit, g.First().Mid!.Code, g.First().Mid!.DisplayName, g.Select(x => x.Leaf).ToList()));
                var direct = rootGroup.Where(x => x.Mid == null).Select(x => x.Leaf);
                return Group(root.RootKind, root.RootCode, root.RootName, orgUnits.Concat(direct).ToList());
            })
            .ToList();

        return roots
            .OrderBy(n => n.Kind == UsageTreeNodeKind.Unassigned ? 1 : 0)
            .ThenByDescending(n => n.Cost)
            .ThenByDescending(n => n.TotalTokens)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private sealed class ModelEndpointKeyComparer : IEqualityComparer<(string ModelId, string Endpoint)>
    {
        public static readonly ModelEndpointKeyComparer Instance = new();

        public bool Equals((string ModelId, string Endpoint) x, (string ModelId, string Endpoint) y)
            => StringComparer.OrdinalIgnoreCase.Equals(x.ModelId, y.ModelId)
               && StringComparer.OrdinalIgnoreCase.Equals(x.Endpoint, y.Endpoint);

        public int GetHashCode((string ModelId, string Endpoint) obj)
            => HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ModelId),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Endpoint));
    }
}
