namespace ICOGenerator.Services.Requirements.Sources;

/// <summary>Một hình nhúng ứng viên của tài liệu Word/HTML: bytes ảnh, đuôi file, số pixel (0 = không đọc được), và dòng văn bản đứng NGAY TRƯỚC nó.</summary>
internal sealed record DocumentFigure(byte[] Bytes, string Extension, long Pixels, int LineIndex);

/// <summary>
/// Phần chung của việc bóc hình nhúng khỏi tài liệu (<see cref="WordDocumentTextExtractor"/>,
/// <see cref="HtmlDocumentTextExtractor"/>, <see cref="PdfFigureExtractor"/>): cùng một trần số hình, cùng một luật
/// chọn khi vượt trần, cùng một cách đặt tên file và chèn mốc <c>[Hình n]</c>. Mỗi bộ trích chỉ giữ phần riêng
/// của định dạng: tìm hình ở đâu và lọc hình nào đáng gửi.
/// </summary>
public static class DocumentFigures
{
    /// <summary>Tiền tố tên file hình trong thư mục của nguồn — <see cref="SourceContextBuilder"/> tìm theo nó.</summary>
    public const string FileNamePrefix = "figure-";

    /// <summary>
    /// Trần số hình lấy ra mỗi tài liệu — cũng là trần số ảnh gửi mỗi lượt gọi
    /// (<see cref="SourceContextBuilder.MaxImagesPerCall"/>), để một tài liệu đi kèm trọn hình.
    /// </summary>
    public const int MaxImages = 12;

    /// <summary>
    /// Giữ tối đa <see cref="MaxImages"/> phần tử: vượt trần thì GIỮ các hình lớn nhất theo <paramref name="size"/>
    /// (screenshot/sơ đồ thật thường lớn hơn hẳn hình minh hoạ phụ), rồi trả về đúng thứ tự tài liệu.
    /// </summary>
    public static IReadOnlyList<T> SelectLargest<T>(IReadOnlyList<T> candidates, Func<T, long> size)
    {
        if (candidates.Count <= MaxImages)
            return candidates;

        return candidates
            .Select((c, index) => (Candidate: c, Index: index))
            .OrderByDescending(x => size(x.Candidate))
            .Take(MaxImages)
            .OrderBy(x => x.Index)
            .Select(x => x.Candidate)
            .ToList();
    }

    /// <summary>
    /// Chọn hình (<see cref="SelectLargest{T}"/>), ghi <c>figure-{n}.{ext}</c> vào <paramref name="imageTargetDir"/>
    /// đánh số theo thứ tự tài liệu, và chèn mốc <c>[Hình n — {origin}, gửi kèm dưới dạng ảnh]</c> vào
    /// <paramref name="lines"/> ngay sau dòng của hình. Trả về số hình đã ghi.
    /// </summary>
    internal static int WriteAndInsertMarkers(
        IReadOnlyList<DocumentFigure> candidates, List<string> lines, string imageTargetDir, string origin)
    {
        if (candidates.Count == 0)
            return 0;

        var selected = SelectLargest(candidates, c => c.Pixels > 0 ? c.Pixels : c.Bytes.Length);

        var written = 0;
        var markers = new List<(int LineIndex, string Marker)>();
        foreach (var figure in selected)
        {
            try
            {
                var n = written + 1;
                File.WriteAllBytes(Path.Combine(imageTargetDir, $"{FileNamePrefix}{n}.{figure.Extension}"), figure.Bytes);
                markers.Add((figure.LineIndex, $"[Hình {n} — {origin}, gửi kèm dưới dạng ảnh]"));
                written++;
            }
            catch
            {
                // Ghi file lỗi (đĩa đầy…): bỏ qua hình đó, số thứ tự vẫn liền mạch theo số hình ĐÃ ghi.
            }
        }

        // markers đã theo thứ tự tài liệu (LineIndex không giảm). Chèn từ CUỐI lên để chỉ số các mốc phía trên
        // không lệch, và hai hình cùng một vị trí giữ đúng thứ tự [Hình 4] rồi [Hình 5].
        for (var i = markers.Count - 1; i >= 0; i--)
            lines.Insert(Math.Min(markers[i].LineIndex, lines.Count), markers[i].Marker);

        return written;
    }
}
