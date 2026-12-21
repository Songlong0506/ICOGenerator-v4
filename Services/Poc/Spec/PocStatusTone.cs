namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Màu badge của một TRẠNG THÁI theo nghĩa của nó — cùng một trạng thái cùng một màu trên mọi màn, mọi bản demo
/// (luật "TRẠNG THÁI" của prompt POC, giờ là code thay vì lời dặn): xong/đã duyệt/đang hiệu lực = success, đang chờ
/// ai đó = warning, bị từ chối/quá hạn/lỗi = danger, đang thực hiện = info, nháp/ngừng/đã đóng = secondary.
/// Khớp theo từ khoá vì tên trạng thái do bản thiết kế đặt tự do ("Pending HR Review", "Chờ duyệt"…).
/// </summary>
public static class PocStatusTone
{
    public const string Success = "success";
    public const string Warning = "warning";
    public const string Danger = "danger";
    public const string Info = "info";
    public const string Secondary = "secondary";

    // Thứ tự có nghĩa: "Not Approved" phải rơi vào danger trước khi "approved" kéo nó về success.
    private static readonly (string Tone, string[] Keys)[] Rules =
    [
        // Hiện trường (andon, máy, line): dừng / hỏng / leo thang là đỏ, đổi mã là chờ — ca E2E "MES Pushbelt": line
        // "Stopped" và "Escalated" ra badge xám như một bản nháp.
        (Danger, ["reject", "declin", "denied", "overdue", "late", "fail", "error", "cancel", "not approved", "blocked", "expired", "từ chối", "quá hạn", "huỷ", "hủy", "lỗi",
                  "stopped", "breakdown", "escalat", "fault", "alarm", "dừng", "hỏng"]),
        (Secondary, ["draft", "inactive", "archiv", "retired", "closed", "obsolete", "withdrawn", "on hold", "nháp", "ngừng", "đóng", "lưu trữ"]),
        (Warning, ["pending", "wait", "submitted", "review", "await", "request", "to approve", "open", "new", "chờ", "đã gửi", "mới",
                   "changeover", "setup", "idle", "paused"]),
        (Info, ["progress", "processing", "ongoing", "in use", "scheduled", "assigned", "running", "đang"]),
        (Success, ["approv", "done", "complete", "active", "effective", "available", "published", "resolved", "paid", "confirmed", "signed", "accepted", "hoàn", "đã duyệt", "hiệu lực", "xong"])
    ];

    public static string Of(string? state)
    {
        var s = (state ?? string.Empty).Trim().ToLowerInvariant();
        if (s.Length == 0)
            return Secondary;
        foreach (var (tone, keys) in Rules)
            if (keys.Any(k => s.Contains(k, StringComparison.Ordinal)))
                return tone;
        return Secondary;
    }
}
