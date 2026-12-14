namespace ICOGenerator.Services.Poc;

/// <summary>
/// Chuẩn bị <c>04_Implementation/</c> cho một lượt DỰNG MỚI bản demo: seed <c>poc-demo.html</c> từ
/// vỏ POC (ghép từ <c>Prompts/Design/poc-shell/</c> — xem <see cref="PocShell"/>) với vùng <c>POC_CONTENT</c> thu về một placeholder — agent chỉ sửa
/// vùng nội dung, không phải chép lại cả vỏ (đỡ token mỗi lượt; một ReplaceInFile tất định thay vì tái tạo
/// nguyên khối ~160 dòng vốn luôn trượt "Old text not found").
///
/// <para>
/// Dùng chung cho bước PocPreview của pipeline (<see cref="Workflows.TaskHandlers.AgentRunTaskHandler"/>) và cho biến thể
/// thử model (<see cref="Poc.PocVariantRunner"/>) — hai đường phải seed y hệt nhau, nếu không bảng so
/// sánh model đang so hai điểm xuất phát khác nhau.
/// </para>
///
/// <para>
/// KHÔNG chép bản sao template vào workspace. Không ai đọc bản sao đó, còn agent ở vòng sửa (có
/// <c>SearchInFiles</c>/<c>ReadFile</c>) sẽ gặp nó như một file POC thứ hai: mọi lượt tìm trả kết quả trùng
/// từ một file không phải bản demo.
/// </para>
/// </summary>
public static class PocDemoSeeder
{
    /// <summary>Thư mục nguồn vỏ POC, tính từ ContentRootPath (cùng gốc "Prompts" với PromptTemplateService).</summary>
    public static string ShellDirectory(string contentRootPath) => PocShell.DirectoryPath(contentRootPath);

    /// <summary>
    /// Seed bản demo vào <paramref name="implementationDir"/>. Trả false khi không có
    /// nguồn vỏ POC (cài đặt thiếu thư mục) — bên gọi tự quyết định đó là lỗi hay bỏ qua.
    /// </summary>
    public static async Task<bool> SeedAsync(string shellDirectory, string implementationDir, CancellationToken cancellationToken = default)
    {
        if (!PocShell.Exists(shellDirectory))
            return false;

        Directory.CreateDirectory(implementationDir);

        var template = PocShell.Compose(shellDirectory);
        var seeded = PocTemplate.SeedFromTemplate(template);
        var demoPath = Path.Combine(implementationDir, "poc-demo.html");

        // Marker thiếu/hỏng: chép thô để không bao giờ mất file.
        await File.WriteAllTextAsync(demoPath, seeded ?? template, cancellationToken);
        return true;
    }
}
