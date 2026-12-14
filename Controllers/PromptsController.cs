using ICOGenerator.Localization;
using ICOGenerator.Application.Prompts;
using ICOGenerator.Domain.Enums;
using Microsoft.AspNetCore.Mvc;
using ICOGenerator.Web.Filters;

namespace ICOGenerator.Controllers;

// Xem/sửa nội dung template prompt theo PHIÊN BẢN (bảng PromptTemplateVersions) — sửa prompt không cần
// deploy, rollback một cú nhấp, diff giữa các phiên bản. Danh sách prompt được truy cập từ trang Agents
// (gộp theo role của agent); controller này lo phần chi tiết/lịch sử. Quyền đi theo Agents.
[RequirePermission(AppPermission.AgentsView)]
public class PromptsController : Controller
{
    private readonly GetPromptDetailQuery _getDetail;
    private readonly GetPromptVersionDiffQuery _getDiff;
    private readonly SavePromptVersionUseCase _saveVersion;
    private readonly ActivatePromptVersionUseCase _activateVersion;
    private readonly RevertPromptToFileUseCase _revertToFile;
    private readonly GetPromptVersionDownloadQuery _getDownload;
    private readonly GetPocGalleryQuery _getPocGallery;

    public PromptsController(
        GetPromptDetailQuery getDetail,
        GetPromptVersionDiffQuery getDiff,
        SavePromptVersionUseCase saveVersion,
        ActivatePromptVersionUseCase activateVersion,
        RevertPromptToFileUseCase revertToFile,
        GetPromptVersionDownloadQuery getDownload,
        GetPocGalleryQuery getPocGallery)
    {
        _getDetail = getDetail;
        _getDiff = getDiff;
        _saveVersion = saveVersion;
        _activateVersion = activateVersion;
        _revertToFile = revertToFile;
        _getDownload = getDownload;
        _getPocGallery = getPocGallery;
    }

    // Gallery của design system POC: mọi thành phần/trạng thái mà POC sinh ra được dùng — để BA/dev đối chiếu
    // và để người sửa token thấy ngay tác động. Phục vụ như mọi trang POC (CSP sandbox).
    [HttpGet]
    public IActionResult PocGallery()
    {
        var html = _getPocGallery.Execute();
        return html == null ? NotFound("POC design system source not found.") : PocDemoResponse.FromHtml(this, html);
    }

    [HttpGet]
    public async Task<IActionResult> Detail(string key)
    {
        var vm = await _getDetail.ExecuteAsync(key, HttpContext.RequestAborted);
        if (vm == null)
            return NotFound("Prompt template not found.");

        return View(vm);
    }

    // from/to: số phiên bản DB, 0 = nội dung file trong repo.
    [HttpGet]
    public async Task<IActionResult> Diff(string key, int from, int to)
    {
        var vm = await _getDiff.ExecuteAsync(key, from, to, HttpContext.RequestAborted);
        if (vm == null)
            return NotFound("Prompt version not found.");

        return View(vm);
    }

    // Xuất một phiên bản DB ra file .md (đồng bộ ngược bản đã "chín" về repo / mang sang môi trường khác).
    [HttpGet]
    public async Task<IActionResult> Download(string key, int version)
    {
        var vm = await _getDownload.ExecuteAsync(key, version, HttpContext.RequestAborted);
        if (vm == null)
            return NotFound("Prompt version not found.");

        return File(System.Text.Encoding.UTF8.GetBytes(vm.Content), "text/markdown", vm.FileName);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.AgentsManage)]
    public async Task<IActionResult> Save(string key, string? content, string? changeNote)
    {
        var result = await _saveVersion.ExecuteAsync(key, content, changeNote, User.Identity?.Name);

        TempData["Error"] = result switch
        {
            SavePromptVersionResult.InvalidInput => Loc.T("PromptsController.Save"),
            SavePromptVersionResult.UnknownPromptKey => Loc.T("PromptsController.Save.2"),
            _ => null
        };
        TempData["Info"] = result == SavePromptVersionResult.NoChange
            ? Loc.T("PromptsController.Save.3")
            : null;
        if (result == SavePromptVersionResult.Saved)
            TempData["Saved"] = true;

        return result == SavePromptVersionResult.UnknownPromptKey
            ? RedirectToAction("Index", "Agents")
            : RedirectToAction(nameof(Detail), new { key });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.AgentsManage)]
    public async Task<IActionResult> Activate(Guid id)
    {
        var promptKey = await _activateVersion.ExecuteAsync(id);
        if (promptKey == null)
            return NotFound("Prompt version not found.");

        TempData["Saved"] = true;
        return RedirectToAction(nameof(Detail), new { key = promptKey });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.AgentsManage)]
    public async Task<IActionResult> RevertToFile(string key)
    {
        await _revertToFile.ExecuteAsync(key);
        TempData["Saved"] = true;
        return RedirectToAction(nameof(Detail), new { key });
    }
}
