using ICOGenerator.Data;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Identity;
using ICOGenerator.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Projects;

public class GetProjectListQuery
{
    private readonly AppDbContext _db;
    private readonly WorkspacePathResolver _workspacePathResolver;
    private readonly UserDisplayNameResolver _displayNames;
    private readonly ProjectStatusResolver _statuses;

    public GetProjectListQuery(
        AppDbContext db,
        WorkspacePathResolver workspacePathResolver,
        UserDisplayNameResolver displayNames,
        ProjectStatusResolver statuses)
    {
        _db = db;
        _workspacePathResolver = workspacePathResolver;
        _displayNames = displayNames;
        _statuses = statuses;
    }

    public const int DefaultPageSize = 10;

    public async Task<ProjectListPage> ExecuteAsync(
        int page = 1,
        int pageSize = DefaultPageSize,
        string? username = null,
        bool canViewAll = false,
        IReadOnlyList<string>? orgUnitCodes = null)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = DefaultPageSize;

        IQueryable<Domain.Project> projects = _db.Projects.AsNoTracking();

        // Người không có quyền ProjectsViewAll (User thường) chỉ thấy project do chính mình tạo. Project
        // "không có chủ" (CreatedByUsername == null, tạo trước khi có tính năng này) không hiện cho họ.
        if (!canViewAll)
            projects = projects.Where(x => x.CreatedByUsername != null && x.CreatedByUsername == username);

        // Bộ lọc của trang: theo đơn vị yêu cầu (OrgUnitCode, chọn nhiều). Bỏ mã rỗng và trùng; danh sách
        // rỗng coi như không lọc. Áp trước khi phân trang để tổng số & số trang khớp với kết quả đã lọc.
        // Nhiều mã ⇒ dự án khớp BẤT KỲ mã nào (IN).
        var normalizedOrgUnitCodes = (orgUnitCodes ?? Enumerable.Empty<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (normalizedOrgUnitCodes.Count > 0)
            projects = projects.Where(x => x.OrgUnitCode != null && normalizedOrgUnitCodes.Contains(x.OrgUnitCode));

        var baseQuery = projects.OrderByDescending(x => x.CreatedAt);

        var totalCount = await baseQuery.CountAsync();

        // Lấy status của workflow run MỚI NHẤT bằng subquery ở DB thay vì Include toàn bộ
        // WorkflowRuns về RAM — tránh kéo dữ liệu thừa với project chạy nhiều lần.
        var rows = await baseQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(project => new
            {
                // Chỉ các cột trang danh sách cần — entity đầy đủ kéo theo ~8 cột nvarchar(max) (bản đồ bao
                // phủ, flow map, UX blueprint…) và giải mã GitAccessToken cho mỗi dòng mà view không dùng.
                Project = new Domain.Project
                {
                    Id = project.Id,
                    Name = project.Name,
                    Description = project.Description,
                    OrgUnitCode = project.OrgUnitCode,
                    CreatedAt = project.CreatedAt,
                    CreatedByUsername = project.CreatedByUsername
                },
                LatestWorkflowStatus = project.WorkflowRuns
                    .OrderByDescending(w => w.CreatedAt)
                    .Select(w => (WorkflowRunStatus?)w.Status)
                    .FirstOrDefault()
            })
            .ToListAsync();

        // Một lượt quét nhẹ bảng OrgUnits (~vài trăm dòng) phục vụ cả hai nhu cầu của trang: tra tên đơn
        // vị cho các project đang hiển thị và danh sách chọn của modal New Project. Mã trùng (dữ liệu
        // đồng bộ lỗi) lấy bản đầu để không vỡ dropdown.
        var orgUnits = (await _db.OrgUnits.AsNoTracking()
                .Where(u => !u.IsDelete && u.OrgUnitCode != null && u.OrgUnitCode != ""
                            && u.DisplayName != null && u.DisplayName != "")
                .Select(u => new { u.OrgUnitCode, u.DisplayName })
                .ToListAsync())
            .GroupBy(u => u.OrgUnitCode!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(u => new OrgUnitOption(u.OrgUnitCode!, u.DisplayName!))
            // Dropdown giờ là danh sách phẳng có ô tìm kiếm (không phân cấp Department/OrgUnit),
            // nên chỉ cần xếp theo tên cho dễ tra.
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var orgUnitNameByCode = orgUnits.ToDictionary(o => o.Code, o => o.Name, StringComparer.OrdinalIgnoreCase);

        // Tên hiển thị người tạo: chỉ tra các username đang hiện trên trang (một truy vấn gộp).
        var displayNameByUsername = await _displayNames.ResolveManyAsync(
            rows.Select(r => r.Project.CreatedByUsername));

        // Chặng của các dự án đang hiện trên trang (một truy vấn gộp, suy dưới DB) — xem ProjectStatusResolver.
        var statusByProjectId = await _statuses.ResolveManyAsync(rows.Select(r => r.Project.Id));

        var items = rows
            .Select(row =>
            {
                var hasRunningWorkflow = row.LatestWorkflowStatus is not null
                    and not WorkflowRunStatus.Completed
                    and not WorkflowRunStatus.Failed
                    and not WorkflowRunStatus.Canceled;

                var projectKey = WorkspacePathResolver.GetWorkspaceFolder(row.Project.Id, row.Project.Name);

                return new ProjectListItem(
                    row.Project,
                    // Dự án luôn có mặt trong dict (vừa đọc lên từ cùng bảng); fallback chỉ để không ném
                    // NRE nếu ai đó xoá dự án đúng giữa hai truy vấn.
                    statusByProjectId.GetValueOrDefault(
                        row.Project.Id,
                        new ProjectStatusRow(row.Project.Id, ProjectStatus.New, false)),
                    File.Exists(_workspacePathResolver.GetMockupPath(projectKey)),
                    hasRunningWorkflow,
                    row.Project.OrgUnitCode != null
                        ? orgUnitNameByCode.GetValueOrDefault(row.Project.OrgUnitCode)
                        : null,
                    string.IsNullOrWhiteSpace(row.Project.CreatedByUsername)
                        ? null
                        : _displayNames.Resolve(displayNameByUsername, row.Project.CreatedByUsername));
            })
            .ToList();

        return new ProjectListPage(items, page, pageSize, totalCount, orgUnits, normalizedOrgUnitCodes);
    }
}
