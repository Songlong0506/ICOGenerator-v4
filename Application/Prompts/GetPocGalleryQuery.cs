using ICOGenerator.Services.Poc;

namespace ICOGenerator.Application.Prompts;

/// <summary>
/// Trang gallery của design system POC (vỏ + mọi thành phần, mọi trạng thái), ghép từ nguồn
/// <c>Prompts/Design/poc-shell/</c> ngay lúc xem — sửa token/CSS là thấy ngay, không có bản dựng sẵn nào để lệch.
/// Null khi bản cài đặt thiếu nguồn vỏ.
/// </summary>
public class GetPocGalleryQuery
{
    private readonly IWebHostEnvironment _environment;

    public GetPocGalleryQuery(IWebHostEnvironment environment)
    {
        _environment = environment;
    }

    public string? Execute()
    {
        var directory = PocShell.DirectoryPath(_environment.ContentRootPath);
        return PocShell.Exists(directory) ? PocShell.ComposeGallery(directory) : null;
    }
}
