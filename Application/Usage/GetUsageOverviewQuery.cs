using ICOGenerator.Localization;
using ICOGenerator.Data;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Organization;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Usage;

// Bốn vế chi phí của biểu đồ "Tokens per month" — cùng bốn phần rời nhau (và cùng bốn màu) với thanh token
// ở cột Total Tokens (token-usage.js): đọc cache / ghi cache / input trả đủ giá / output. Cộng lại đúng bằng
// Cost. Cột cao theo $ nên đoạn "cache read" thường rất mỏng dù chiếm phần lớn token — đó chính là phần
// cache tiết kiệm được.
public record MonthlyUsageItem(int Year, int Month, long PromptTokens, long CachedPromptTokens, long CacheWritePromptTokens, long CompletionTokens, long TotalTokens, int CallCount, decimal CacheReadCost, decimal CacheWriteCost, decimal UncachedInputCost, decimal OutputCost, decimal Cost);

// OrgUnitName: đơn vị (orgUnit) mà project gắn trực tiếp — KHÔNG roll-up lên phòng ban.
// Project chưa gắn đơn vị → "(Chưa gắn đơn vị)".
// CachedPromptTokens / CacheWritePromptTokens: như ModelUsageItem — dựng thanh xếp chồng ở cột Total Tokens.
public record ProjectUsageItem(Guid ProjectId, string ProjectName, string OrgUnitName, long PromptTokens, long CachedPromptTokens, long CacheWritePromptTokens, long CompletionTokens, long TotalTokens, int CallCount, DateTime? LastCallAt, decimal Cost)
{
    public double CacheHitPercent => PromptTokens <= 0 ? 0 : Math.Round(CachedPromptTokens * 100d / PromptTokens, 1);
}

// Một dòng tab "By Department": project gắn orgUnit con được ROLL-UP về department gần nhất (đi ngược
// TargetResponsible trên bảng OrgUnits). DepartmentCode null = nhóm project chưa gắn đơn vị.
public record DepartmentUsageItem(string? DepartmentCode, string DepartmentName, int ProjectCount, long TotalTokens, int CallCount, decimal Cost);

// Một dòng tab "By Department" khi xem theo Org Unit: project gộp theo đơn vị gắn TRỰC TIẾP (không
// roll-up lên phòng ban). Code null = nhóm project chưa gắn đơn vị. Cùng shape với DepartmentUsageItem để
// view render chung một bảng, chỉ khác cách gom nhóm.
public record OrgUnitUsageItem(string? OrgUnitCode, string OrgUnitName, int ProjectCount, long TotalTokens, int CallCount, decimal Cost);

// CachedPromptTokens: phần PromptTokens được provider đọc lại từ cache (đã NẰM TRONG PromptTokens).
// CacheWritePromptTokens: phần PromptTokens vừa GHI vào cache — cũng nằm trong PromptTokens, rời với phần đọc;
// hai số này cùng PromptTokens/CompletionTokens dựng thanh xếp chồng ở cột Total Tokens (token-usage.js).
// Endpoints: endpoint (URL đầy đủ) của các bản ghi AiModel mang ModelId này, theo thứ tự khai báo. Log chỉ lưu
// ModelId nên không biết lời gọi nào đi endpoint nào — cùng ModelId khai trên hai endpoint thì liệt kê cả hai;
// rỗng = model đã bị xóa khỏi màn AI Models.
// CacheHitPercent là thước đo đáng nhìn nhất của tối ưu prompt: prefix ổn định thì số này lên, chi phí xuống.
// CachedInputPricePerMillionTokens = 0 ⇒ chưa khai báo giá cache ⇒ Cost tính phần cache theo giá input đầy đủ.
public record ModelUsageItem(
    string ModelId,
    long PromptTokens,
    long CachedPromptTokens,
    long CacheWritePromptTokens,
    long CompletionTokens,
    long TotalTokens,
    int CallCount,
    IReadOnlyList<string> Endpoints,
    decimal InputPricePerMillionTokens,
    decimal CachedInputPricePerMillionTokens,
    decimal OutputPricePerMillionTokens,
    bool HasPrice,
    decimal Cost)
{
    public double CacheHitPercent => PromptTokens <= 0 ? 0 : Math.Round(CachedPromptTokens * 100d / PromptTokens, 1);
}

// TotalTokens: chỉ dùng làm mẫu số cho các % ở bảng project/department. Các tổng khác (prompt/completion/
// calls/cost, token & chi phí tháng hiện tại) từng có ở đây nhưng không section nào của view đọc tới — bỏ đi.
public record UsageOverviewVm(
    long TotalTokens,
    bool HasAnyPricing,
    IReadOnlyList<MonthlyUsageItem> MonthlyUsage,
    IReadOnlyList<ModelUsageItem> ModelUsage,
    IReadOnlyList<ProjectUsageItem> ProjectUsage,
    IReadOnlyList<DepartmentUsageItem> DepartmentUsage,
    // Cùng dữ liệu tab "By Department" nhưng gom theo đơn vị gắn trực tiếp (không roll-up). View hiện
    // OrgUnitUsage làm mặc định và cho toggle sang DepartmentUsage.
    IReadOnlyList<OrgUnitUsageItem> OrgUnitUsage,
    // Bộ lọc năm cho biểu đồ "Tokens per month". Dropdown chỉ cho chọn năm (không còn "12 tháng gần nhất"),
    // nên SelectedYear luôn có giá trị và biểu đồ hiện trọn 12 tháng (01–12) của năm đó.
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

        decimal CostFor(string? modelId, long prompt, long cached, long completion)
            => prices.CostFor(modelId, prompt, cached, completion);

        // Tách chi phí một nhóm lời gọi thành bốn vế cho biểu đồ theo tháng (trục $). Mọi vế đều đi qua
        // CostFor nên dùng đúng đơn giá (kể cả giá cache rơi về giá input khi chưa khai báo). LlmCost.Usd tuyến
        // tính nên: phần input = CostFor(prompt, cached, 0); phần đọc cache = CostFor(c, c, 0) (toàn bộ c token
        // tính giá cache); phần còn lại của input trả đủ giá input, chia tiếp theo token giữa ghi cache (ghi
        // cache không có phụ phí — LlmCost không tách giá riêng) và uncached. Bốn vế cộng lại đúng bằng CostFor.
        (decimal CacheRead, decimal CacheWrite, decimal Uncached, decimal Output) CostParts(
            string? modelId, long prompt, long cached, long cacheWrite, long completion)
        {
            var billablePrompt = Math.Max(prompt, 0);
            var c = Math.Clamp(cached, 0, billablePrompt);
            var cw = Math.Clamp(cacheWrite, 0, billablePrompt - c);
            var inputCost = CostFor(modelId, billablePrompt, c, 0);
            var cacheReadCost = CostFor(modelId, c, c, 0);
            var cacheWriteCost = CostFor(modelId, cw, 0, 0);
            return (cacheReadCost, cacheWriteCost, inputCost - cacheReadCost - cacheWriteCost, CostFor(modelId, 0, 0, completion));
        }

        var now = DateTime.UtcNow;

        // One pass over the whole call-log table, aggregated at the finest grain every section below
        // needs — project + run + month + model. Each section re-aggregates this in memory: sums, counts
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
                x.ModelId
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
                PromptTokens = g.Sum(x => (long)x.PromptTokens),
                CachedPromptTokens = g.Sum(x => (long)x.CachedPromptTokens),
                CacheWritePromptTokens = g.Sum(x => (long)x.CacheWritePromptTokens),
                CompletionTokens = g.Sum(x => (long)x.CompletionTokens),
                TotalTokens = g.Sum(x => (long)x.TotalTokens),
                CallCount = g.Count(),
                LastCalledAt = g.Max(x => (DateTime?)x.CreatedAt)
            })
            .ToListAsync();

        // Endpoint theo ModelId cho cột Endpoint — cùng cách so khớp với ModelPriceBook (không phân biệt hoa
        // thường) và cùng thứ tự (bản khai trước đứng đầu, cũng là bản quyết định đơn giá).
        var endpointsByModel = (await _db.AiModels
                .AsNoTracking()
                .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
                .Select(m => new { m.ModelId, m.Endpoint })
                .ToListAsync())
            .Where(m => !string.IsNullOrWhiteSpace(m.Endpoint))
            .GroupBy(m => m.ModelId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.Select(m => m.Endpoint.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                StringComparer.OrdinalIgnoreCase);

        // ----- Theo model (toàn thời gian); cũng là nguồn cộng ra tổng token + tổng chi phí -----
        var models = logRaw
            .GroupBy(x => new { x.ModelId })
            .Select(g =>
            {
                var modelId = g.Key.ModelId;
                var promptTokens = g.Sum(x => x.PromptTokens);
                var cachedPromptTokens = g.Sum(x => x.CachedPromptTokens);
                var cacheWritePromptTokens = g.Sum(x => x.CacheWritePromptTokens);
                var completionTokens = g.Sum(x => x.CompletionTokens);
                var totalTokens = g.Sum(x => x.TotalTokens);
                var callCount = g.Sum(x => x.CallCount);
                var price = prices.PriceFor(modelId);
                return new ModelUsageItem(
                    string.IsNullOrWhiteSpace(modelId) ? "(unknown)" : modelId,
                    promptTokens,
                    cachedPromptTokens,
                    cacheWritePromptTokens,
                    completionTokens,
                    totalTokens,
                    callCount,
                    endpointsByModel.TryGetValue(modelId ?? string.Empty, out var endpoints) ? endpoints : Array.Empty<string>(),
                    price.Input,
                    price.CachedInput,
                    price.Output,
                    prices.HasPrice(modelId),
                    CostFor(modelId, promptTokens, cachedPromptTokens, completionTokens));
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
                    .Select(x => CostParts(x.ModelId, x.PromptTokens, x.CachedPromptTokens, x.CacheWritePromptTokens, x.CompletionTokens))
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

        // Nạp bảng OrgUnits một lần rồi dựng hai bộ giải: (1) roll-up về phòng ban gần nhất, (2) giải trực
        // tiếp orgUnit của project (không roll-up). Dùng chung cho bảng project và bảng tab "By Department".
        var chart = await _orgChart.GetAsync();
        var resolveDepartment = BuildDepartmentResolver(chart);
        var resolveOrgUnit = BuildOrgUnitResolver(chart);

        // ----- Theo project (gộp lại từ logRaw) -----
        // Mỗi project chỉ gắn một OrgUnitCode nên lấy bản đầu của nhóm là đủ để giải ra đơn vị.
        var projects = logRaw
            .GroupBy(x => new { x.ProjectId, x.ProjectName })
            .Select(g => new ProjectUsageItem(
                g.Key.ProjectId,
                g.Key.ProjectName,
                resolveOrgUnit(g.First().ProjectOrgUnitCode).Name,
                g.Sum(x => x.PromptTokens),
                g.Sum(x => x.CachedPromptTokens),
                g.Sum(x => x.CacheWritePromptTokens),
                g.Sum(x => x.CompletionTokens),
                g.Sum(x => x.TotalTokens),
                g.Sum(x => x.CallCount),
                g.Max(x => x.LastCalledAt),
                g.Sum(x => CostFor(x.ModelId, x.PromptTokens, x.CachedPromptTokens, x.CompletionTokens))))
            .OrderByDescending(x => x.TotalTokens)
            .ToList();

        // Chi phí đã quy đổi ở mức project + orgUnit — chung cho cả hai cách gom nhóm (phòng ban / đơn vị).
        var costRows = logRaw
            .Select(x => (x.ProjectId, x.ProjectOrgUnitCode, x.TotalTokens, x.CallCount, Cost: CostFor(x.ModelId, x.PromptTokens, x.CachedPromptTokens, x.CompletionTokens)))
            .ToList();

        // ----- Theo phòng ban: roll-up orgUnit con của project về department gần nhất -----
        var departments = BuildDepartmentUsage(costRows, resolveDepartment);

        // ----- Theo đơn vị: gom theo orgUnit gắn trực tiếp (mặc định của bảng tab "By Department") -----
        var orgUnits = BuildOrgUnitUsage(costRows, resolveOrgUnit);

        var hasAnyPricing = prices.HasAnyPricing;

        return new UsageOverviewVm(
            totalTokens,
            hasAnyPricing,
            monthly,
            models,
            projects,
            departments,
            orgUnits,
            selectedYear,
            selectedYearTokens,
            selectedYearCost,
            availableYears);
    }

    // Một dòng OrgUnits đã nạp vào RAM (dựng map cha-con để giải phòng ban / đơn vị).
    // Dựng hàm giải ĐƠN VỊ CẤP PHÒNG BAN: project thường gắn một orgUnit con (line/nhóm), nên roll-up về
    // department gần nhất (OrgChart.FindDepartment). Không tìm được department trên đường đi (chuỗi cấp
    // trên trỏ ra ngoài dữ liệu) thì giữ chính orgUnit đó làm nhóm — bảng Usage phải cộng ĐỦ chi phí, thà
    // hiện một nhóm lẻ còn hơn giấu nó đi; mã không còn tồn tại hoặc project chưa gắn đơn vị rơi vào nhóm
    // "(Chưa gắn đơn vị)".
    private static Func<string?, (string? Code, string Name)> BuildDepartmentResolver(OrgChart chart)
    {
        return orgUnitCode =>
        {
            var unit = chart.Find(orgUnitCode);
            if (unit == null)
                return (null, Loc.T("GetUsageOverviewQuery.BuildDepartmentResolver"));

            var resolved = chart.FindDepartment(orgUnitCode) ?? unit;
            return (resolved.Code, resolved.DisplayName);
        };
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

    // Gom chi phí theo đơn vị gắn trực tiếp (không roll-up) — dùng cho bảng tab "By Department" khi
    // xem theo Org Unit.
    private static IReadOnlyList<OrgUnitUsageItem> BuildOrgUnitUsage(
        IReadOnlyList<(Guid ProjectId, string? OrgUnitCode, long TotalTokens, int CallCount, decimal Cost)> rows,
        Func<string?, (string? Code, string Name)> resolveOrgUnit)
    {
        if (rows.Count == 0)
            return Array.Empty<OrgUnitUsageItem>();

        return rows
            .GroupBy(r => resolveOrgUnit(r.OrgUnitCode))
            .Select(g => new OrgUnitUsageItem(
                g.Key.Code,
                g.Key.Name,
                g.Select(r => r.ProjectId).Distinct().Count(),
                g.Sum(r => r.TotalTokens),
                g.Sum(r => r.CallCount),
                g.Sum(r => r.Cost)))
            .OrderByDescending(x => x.TotalTokens)
            .ToList();
    }

    // Gom chi phí về phòng ban dùng hàm giải đã dựng sẵn (chia sẻ với bảng project).
    private static IReadOnlyList<DepartmentUsageItem> BuildDepartmentUsage(
        IReadOnlyList<(Guid ProjectId, string? OrgUnitCode, long TotalTokens, int CallCount, decimal Cost)> rows,
        Func<string?, (string? Code, string Name)> resolveDepartment)
    {
        if (rows.Count == 0)
            return Array.Empty<DepartmentUsageItem>();

        return rows
            .GroupBy(r => resolveDepartment(r.OrgUnitCode))
            .Select(g => new DepartmentUsageItem(
                g.Key.Code,
                g.Key.Name,
                g.Select(r => r.ProjectId).Distinct().Count(),
                g.Sum(r => r.TotalTokens),
                g.Sum(r => r.CallCount),
                g.Sum(r => r.Cost)))
            .OrderByDescending(x => x.TotalTokens)
            .ToList();
    }
}
