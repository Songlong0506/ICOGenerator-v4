namespace ICOGenerator.Services.Common;

/// <summary>
/// Dọn file/thư mục tạm theo kiểu "cố gắng": dọn là việc phụ, không được làm hỏng thao tác chính đã thành công
/// (file đang bị khoá, cờ read-only trên Windows…). Lỗi nuốt im lặng — file mồ côi tệ hơn một lần ném ngoại lệ ít.
/// </summary>
public static class SafeFile
{
    /// <summary>Xoá file nếu có; mọi lỗi đều bỏ qua.</summary>
    public static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Dọn dẹp best-effort.
        }
    }

    /// <summary>Xoá cả cây thư mục nếu có; mọi lỗi đều bỏ qua.</summary>
    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Dọn dẹp best-effort.
        }
    }
}
