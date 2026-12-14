using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc;

/// <summary>
/// Điểm thiết kế của MỘT màn POC theo thang của senior designer (thứ bậc, căn lề, mật độ, nhất quán — mỗi tiêu
/// chí 1–5). Agent UI/UX chấm từng tiêu chí trên ảnh chụp; điểm tổng do code tính để con số không lệch với các
/// tiêu chí. Màn dưới <see cref="PassMark"/> thành một cảnh báo visual kèm điều cần sửa, để vòng sửa kế tiếp
/// nâng nó lên — bản demo đưa cho dev/BA phải đạt chuẩn ở MỌI màn, không chỉ "không vỡ".
/// </summary>
public sealed class PocDesignScore
{
    /// <summary>Điểm tổng dưới mức này ⇒ màn chưa đạt chuẩn production, báo thành cảnh báo.</summary>
    public const double PassMark = 3.5;

    public string Screen { get; set; } = "";
    public int Hierarchy { get; set; }
    public int Alignment { get; set; }
    public int Density { get; set; }
    public int Consistency { get; set; }
    public string Note { get; set; } = "";

    /// <summary>Trung bình bốn tiêu chí, làm tròn một chữ số thập phân.</summary>
    public double Overall => Math.Round((Hierarchy + Alignment + Density + Consistency) / 4.0, 1);

    public bool Passes => Overall >= PassMark;

    /// <summary>Đọc điểm model trả: kẹp từng tiêu chí về 1–5; dòng không có tên màn hoặc thiếu tiêu chí bị bỏ.</summary>
    public static PocDesignScore? From(PocVisualScore? raw)
    {
        if (raw == null || string.IsNullOrWhiteSpace(raw.Screen))
            return null;
        if (raw.Hierarchy <= 0 || raw.Alignment <= 0 || raw.Density <= 0 || raw.Consistency <= 0)
            return null;
        return new PocDesignScore
        {
            Screen = raw.Screen.Trim(),
            Hierarchy = Math.Clamp(raw.Hierarchy, 1, 5),
            Alignment = Math.Clamp(raw.Alignment, 1, 5),
            Density = Math.Clamp(raw.Density, 1, 5),
            Consistency = Math.Clamp(raw.Consistency, 1, 5),
            Note = (raw.Note ?? string.Empty).Trim()
        };
    }

    /// <summary>Một dòng của khối DESIGN SCORE trong báo cáo audit.</summary>
    public string Describe() =>
        FormattableString.Invariant($"[{Screen}] {Overall:0.0}/5 — hierarchy {Hierarchy}, alignment {Alignment}, density {Density}, consistency {Consistency}")
        + (Note.Length > 0 ? $": {Note}" : string.Empty);

    /// <summary>Cảnh báo visual cho một màn chưa đạt chuẩn (null khi đạt).</summary>
    public string? Warning() =>
        Passes ? null
        : FormattableString.Invariant($"[{Screen}] Design score {Overall:0.0}/5 is below the production bar ({PassMark:0.0}) — ")
          + FormattableString.Invariant($"hierarchy {Hierarchy}, alignment {Alignment}, density {Density}, consistency {Consistency}")
          + (Note.Length > 0 ? $". {Note}" : ".");
}
