namespace ICOGenerator.Services.Artifacts;

/// <summary>
/// Chuẩn bị <c>04_Implementation/</c> cho một lượt DỰNG MỚI bản demo: seed <c>poc-demo.html</c> từ
/// <c>poc-template.html</c> với vùng <c>POC_CONTENT</c> thu về một placeholder — agent chỉ sửa
/// vùng nội dung, không phải chép lại cả vỏ (đỡ token mỗi lượt; một ReplaceInFile tất định thay vì tái tạo
/// nguyên khối ~160 dòng vốn luôn trượt "Old text not found").
///
/// <para>
/// Dùng chung cho bước PocPreview của pipeline (<see cref="Workflows.AgentTaskWorker"/>) và cho biến thể
/// thử model (<see cref="Workflows.PocVariantRunner"/>) — hai đường phải seed y hệt nhau, nếu không bảng so
/// sánh model đang so hai điểm xuất phát khác nhau.
/// </para>
///
/// <para>
/// KHÔNG chép bản sao template vào workspace. Không ai đọc bản sao đó, còn agent ở vòng sửa (có
/// <c>SearchInFiles</c>/<c>ReadFile</c>) thì gặp nó như một file POC thứ hai: mọi lượt tìm trả kết quả trùng
/// từ một file không phải bản demo. Workspace cũ còn bản sao thì xoá ở lượt dựng mới kế tiếp.
/// </para>
/// </summary>
public static class PocDemoSeeder
{
    /// <summary>Đường dẫn template gốc, tính từ ContentRootPath (cùng gốc "Prompts" với PromptTemplateService).</summary>
    public static string TemplatePath(string contentRootPath) =>
        Path.Combine(contentRootPath, "Prompts", "Design", "poc-template.html");

    /// <summary>Tên bản sao template mà các phiên bản cũ chép vào <c>04_Implementation/</c>.</summary>
    public const string LegacyTemplateCopyName = "poc-template.html";

    /// <summary>
    /// Seed bản demo vào <paramref name="implementationDir"/>. Trả false khi không có
    /// template (cài đặt thiếu file) — bên gọi tự quyết định đó là lỗi hay bỏ qua.
    /// </summary>
    public static async Task<bool> SeedAsync(string templatePath, string implementationDir, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(templatePath))
            return false;

        Directory.CreateDirectory(implementationDir);
        File.Delete(Path.Combine(implementationDir, LegacyTemplateCopyName));

        var template = await File.ReadAllTextAsync(templatePath, cancellationToken);
        var seeded = PocTemplate.SeedFromTemplate(template);
        var demoPath = Path.Combine(implementationDir, "poc-demo.html");

        // Marker thiếu/hỏng: chép thô để không bao giờ mất file. Template hiện không còn khối comment hướng
        // dẫn agent trước <html>; StripDeveloperGuide vẫn chạy để một template lỡ thêm lại khối đó không bao
        // giờ lộ nó thành chữ trên trang (xem PocTemplate.StripDeveloperGuide).
        await File.WriteAllTextAsync(demoPath, PocTemplate.StripDeveloperGuide(seeded ?? template), cancellationToken);
        return true;
    }
}
