using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Sources;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

public class SpreadsheetTextExtractorTests
{
    [Theory]
    [InlineData("data.xlsx", null, true)]
    [InlineData("data.csv", "text/plain", true)]                 // .csv nhận theo đuôi dù contentType lạ
    [InlineData("book.xlsm", null, true)]
    [InlineData("photo.png", "image/png", false)]
    [InlineData("doc.pdf", "application/pdf", false)]
    [InlineData("noext", "text/csv", true)]                      // nhận theo contentType text/csv
    public void IsSpreadsheet(string fileName, string? contentType, bool expected)
    {
        Assert.Equal(expected, SpreadsheetTextExtractor.IsSpreadsheet(contentType, fileName));
    }

    [Fact]
    public void ExtractCsv_PreservesHeadersAndRows_RespectingQuotes()
    {
        var csv = "Tên,Phòng ban,Lương\r\n"
                + "Nguyễn Văn A,Kỹ thuật,\"1,000\"\r\n"
                + "Trần Thị B,\"Kế toán, Tài chính\",2000\r\n";
        var bytes = System.Text.Encoding.UTF8.GetBytes(csv);

        var text = SpreadsheetTextExtractor.Extract(bytes, "luong.csv");

        Assert.NotNull(text);
        Assert.Contains("Tên | Phòng ban | Lương", text);
        Assert.Contains("Nguyễn Văn A | Kỹ thuật | 1,000", text);       // dấu phẩy trong ô có nháy được giữ
        Assert.Contains("Trần Thị B | Kế toán, Tài chính | 2000", text); // ô có phẩy trong nháy không bị tách
    }

    [Fact]
    public void ExtractCsv_StripsUtf8Bom()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(System.Text.Encoding.UTF8.GetBytes("Cột A,Cột B\n1,2")).ToArray();

        var text = SpreadsheetTextExtractor.Extract(bytes, "x.csv");

        Assert.NotNull(text);
        // Không còn ký tự BOM lẫn vào ô đầu — soi đúng dòng tiêu đề, vì trước nó còn khối "Tổng: …".
        Assert.Contains(text!.Split('\n').Select(l => l.Trim()), l => l == "Cột A | Cột B");
        Assert.DoesNotContain('﻿', text!);
    }

    // Bảng shared string lớn (mỗi ô một chuỗi riêng): mọi ô vẫn đọc đúng chữ theo chỉ số. Trước đây mỗi ô duyệt lại bảng từ đầu (O(ô × chuỗi)) — 6.000 dòng
    // kiểu này mất cỡ chục giây; giờ đọc một lượt.
    [Fact]
    public void ExtractXlsx_LargeSharedStringTable_ReadsEveryCellByIndex()
    {
        var rows = new List<string[]> { new[] { "Mã", "Tên", "Ghi chú" } };
        for (var i = 0; i < 6000; i++)
            rows.Add(new[] { $"M{i:D5}", $"Tên {i}", $"Ghi chú {i}" });
        var bytes = BuildXlsx("Dữ liệu", rows.ToArray());

        var text = SpreadsheetTextExtractor.Extract(bytes, "lon.xlsx");

        Assert.NotNull(text);
        Assert.Contains("Mã | Tên | Ghi chú", text);
        Assert.Contains("M00000 | Tên 0 | Ghi chú 0", text);
        Assert.Contains("6000", text);
    }

    [Fact]
    public void ExtractXlsx_SharedStringIndexPastTheTable_KeepsTheRawValue()
    {
        var bytes = BuildXlsx("S", new[] { "A", "B" }, new[] { "x", "y" });
        using var ms = new MemoryStream();
        ms.Write(bytes);
        using (var doc = SpreadsheetDocument.Open(ms, true))
        {
            var worksheet = doc.WorkbookPart!.WorksheetParts.First().Worksheet!;
            worksheet.Descendants<Cell>().Last().CellValue = new CellValue("999");
            worksheet.Save();
        }

        var text = SpreadsheetTextExtractor.Extract(ms.ToArray(), "s.xlsx");

        Assert.NotNull(text);
        Assert.Contains("A | B", text);
        // Chỉ số không có trong bảng ⇒ giữ nguyên giá trị thô của ô, như trước giờ.
        Assert.Contains("x | 999", text);
    }

    [Fact]
    public void ExtractXlsx_ReadsSheetNameHeadersAndSharedStrings()
    {
        var bytes = BuildXlsx("Nhân viên",
            new[] { "Tên", "Phòng", "Điểm" },
            new[] { "An", "Kỹ thuật", "80" });

        var text = SpreadsheetTextExtractor.Extract(bytes, "nhan-vien.xlsx");

        Assert.NotNull(text);
        Assert.Contains("Sheet: Nhân viên", text);
        Assert.Contains("Tên | Phòng | Điểm", text);
        Assert.Contains("An | Kỹ thuật | 80", text);
    }

    [Fact]
    public void Extract_ReturnsNullForGarbage()
    {
        Assert.Null(SpreadsheetTextExtractor.Extract(new byte[] { 1, 2, 3, 4 }, "broken.xlsx"));
    }

    // Danh mục của một cột phải tính trên CẢ bảng, không phải trên mấy chục dòng đầu.
    //
    // Ca thật (file kế hoạch đào tạo 262 dòng): 29 dòng đầu chỉ chứa Assignment Type "REQ"/"MAN" nên bản
    // đọc lại của BA bỏ sót "OPT" — đúng giá trị mã hóa "khóa học TỰ CHỌN" mà người dùng đã nói ngay câu
    // đầu tiên. Cùng cửa sổ đó, cột Required Date trống sạch trong khi phía dưới có dòng mang hạn hoàn
    // thành, nên bản đọc kết luận cột này "đang để trống" rồi dựng một mục "Chỗ chưa chắc" trên tiền đề sai.
    [Fact]
    public void ExtractXlsx_ProfilesEveryColumnOverTheWholeSheet_NotJustTheSampleRows()
    {
        var rows = new List<string[]> { new[] { "Nhân viên", "Loại", "Hạn" } };
        for (var i = 0; i < 40; i++)                                   // 40 dòng đầu: chỉ REQ, Hạn trống
            rows.Add(new[] { $"NV{i}", "REQ", "" });
        rows.Add(new[] { "NV40", "OPT", "31/Dec/2025" });              // dòng thứ 41 — ngoài cửa sổ mẫu

        var text = SpreadsheetTextExtractor.Extract(BuildXlsx("KH", rows.ToArray()), "kh.xlsx")!;

        // OPT nằm ngoài các dòng mẫu nhưng vẫn phải có mặt trong thống kê, kèm số dòng.
        Assert.Contains("Loại: có giá trị 41/41 · ĐỦ 2 giá trị: REQ (40), OPT (1)", text);
        // Cột thưa không được phép bị kể thành "để trống".
        Assert.Contains("Hạn: có giá trị 1/41", text);
        // Và bản đọc phải được cảnh báo rằng phần bảng chỉ là dòng đầu.
        Assert.Contains(SpreadsheetTextExtractor.DataRowsHeading, text);
    }

    // SourceContextBuilder cắt text mỗi nguồn ở MaxTextCharsPerFile và GIỮ PHẦN ĐẦU, nên thứ đặt cuối là
    // thứ rơi ra trước. Danh mục cột không suy lại được từ dòng mẫu, còn dòng mẫu thì mất vài dòng vẫn còn
    // dùng được — nên thống kê phải đứng trước, kể cả với bảng rộng ăn hết ngân sách bằng vài chục dòng.
    [Fact]
    public void ExtractXlsx_PutsColumnStatsBeforeSampleRows_SoTruncationDropsTheCheaperHalf()
    {
        var rows = new List<string[]> { new[] { "Mã", "Loại" } };
        for (var i = 0; i < 35; i++)
            rows.Add(new[] { $"M{i}", i % 2 == 0 ? "A" : "B" });

        var text = SpreadsheetTextExtractor.Extract(BuildXlsx("S", rows.ToArray()), "s.xlsx")!;

        Assert.True(text.IndexOf(SpreadsheetTextExtractor.ColumnStatsHeading, StringComparison.Ordinal)
                    < text.IndexOf(SpreadsheetTextExtractor.DataRowsHeading, StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractXlsx_FlagsColumnsThatCarryNoInformation()
    {
        var text = SpreadsheetTextExtractor.Extract(BuildXlsx("S",
            new[] { "Tên", "Tên đệm", "Đang dùng" },
            new[] { "An", "", "Yes" },
            new[] { "Bình", "", "Yes" })!, "s.xlsx")!;

        Assert.Contains("Tên đệm: TRỐNG ở toàn bộ 2 dòng", text);
        Assert.Contains("Đang dùng: có giá trị 2/2 · CHỈ MỘT giá trị duy nhất: Yes", text);
    }

    // OpenXML BỎ HẲN phần tử của ô rỗng, nên đọc tuần tự row.Elements<Cell>() thì mọi ô sau một chỗ trống
    // bị trượt sang trái. Ca thật: dòng thiếu ô "Active User" làm tên người rơi vào cột đó, và bản đọc lại
    // của BA đi báo với người dùng rằng "dữ liệu bị lệch giữa hàng tiêu đề và các giá trị" — bảng gốc không
    // lệch chút nào, chỉ phần text ta dựng ra mới lệch. Người dùng không có cách nào phân xử được điều đó.
    [Fact]
    public void ExtractXlsx_PlacesCellsByReference_SoSparseRowsDoNotShiftColumns()
    {
        var bytes = BuildXlsxWithGaps();

        var text = SpreadsheetTextExtractor.Extract(bytes, "thua.xlsx")!;

        // Dòng thiếu ô ở cột B: giá trị cột C phải ở lại cột C, không trượt vào chỗ của B.
        Assert.Contains("An |  | Kỹ thuật", text);
        Assert.Contains("Phòng: có giá trị 1/1", text);
        Assert.Contains("Đang dùng: TRỐNG ở toàn bộ 1 dòng", text);
    }

    // Biểu mẫu do người làm nghiệp vụ dựng gần như luôn mở đầu bằng một dòng banner MỘT Ô, rồi "Created by"
    // / "Updated on", rồi mới tới hàng tiêu đề thật. Lấy "dòng có chữ đầu tiên" làm tiêu đề gây HAI hỏng
    // cùng lúc, và cái thứ hai im lặng:
    //   1. tên cột rỗng ⇒ bảng cột bày cho người dùng toàn "(cột 1)", "(cột 2)"… trong khi file có sẵn
    //      "Org Unit", "Job title", "Job Grade" — họ không thể phân xử một cái tên không có trong file nào;
    //   2. bề rộng bảng bị chốt theo dòng banner một ô ⇒ MỌI cột từ B trở đi biến mất khỏi bản đọc.
    // Ca thật: StandardJDTemplate.xlsx, sheet "JD Database_Master" 12 cột chỉ còn lại 1.
    [Fact]
    public void ExtractXlsx_FindsTheRealHeaderRow_BelowBannerAndMetadataRows()
    {
        var bytes = BuildXlsxWithCells(
            new Row(Text("A1", "HcP_JD Database 2023")),                 // banner một ô
            new Row(Text("A2", "Created by"), Text("B2", "HcP/HRL")),
            new Row(Text("A3", "Updated on"), Text("B3", "46118")),
            new Row(Text("A6", "Org Unit"), Text("B6", "Job title"), Text("C6", "Job Grade")),
            new Row(Text("A8", "C/AUP13-VN"), Text("B8", "Manager - Security"), Text("C8", "PC10")),
            new Row(Text("A9", "C/AUP13-VN"), Text("B9", "Engineer - FCM"), Text("C9", "PC7")));

        var text = SpreadsheetTextExtractor.Extract(bytes, "jd.xlsx")!;

        Assert.Contains("Org Unit | Job title | Job Grade", text);
        Assert.Contains("Job Grade: có giá trị 2/2", text);
        Assert.DoesNotContain("(cột ", text);                            // không còn cột nào vô danh
        Assert.Contains("Tổng: 2 dòng dữ liệu, 3 cột.", text);           // banner KHÔNG bị đếm là dòng dữ liệu
    }

    // Các dòng trước hàng tiêu đề không phải rác: chúng nói file này là bản gì, của ai, kỳ nào. Bỏ hẳn thì
    // BA mất bối cảnh; để nguyên như cũ thì chúng đội lốt tên cột. Nên: giữ lại, gắn nhãn đúng thân phận.
    [Fact]
    public void ExtractXlsx_KeepsRowsAboveTheHeader_LabelledAsPreamble()
    {
        var bytes = BuildXlsxWithCells(
            new Row(Text("A1", "HcP_JD Database 2023")),
            new Row(Text("A2", "Created by"), Text("B2", "HcP/HRL")),
            new Row(Text("A4", "Org Unit"), Text("B4", "Job title"), Text("C4", "Job Grade")),
            new Row(Text("A5", "C/AUP13-VN"), Text("B5", "Manager - Security"), Text("C5", "PC10")));

        var text = SpreadsheetTextExtractor.Extract(bytes, "jd.xlsx")!;

        Assert.Contains(SpreadsheetTextExtractor.PreambleHeading, text);
        Assert.Contains("HcP_JD Database 2023", text);
        Assert.Contains("Created by | HcP/HRL", text);
    }

    // Hàng tiêu đề thắng hàng GỢI Ý nằm ngay dưới nó ("Please choose from drop down…") nhờ luật hoà điểm
    // lấy dòng TRÊN — nếu không thì bảng cột mang tên "Automatically filled" cho ba cột khác nhau.
    [Fact]
    public void ExtractXlsx_PrefersTheHeaderRowOverTheHintRowBelowIt()
    {
        var bytes = BuildXlsxWithCells(
            new Row(Text("A1", "Department"), Text("B1", "Job Grade"), Text("C1", "Job Code")),
            new Row(Text("A2", "Chọn từ danh sách"), Text("B2", "Tự động điền"), Text("C2", "Tự động điền")),
            new Row(Text("A3", "HcP/MSE1"), Text("B3", "PC1"), Text("C3", "MSE1-001")),
            new Row(Text("A4", "HcP/MSE1"), Text("B4", "PC2"), Text("C4", "MSE1-002")));

        var text = SpreadsheetTextExtractor.Extract(bytes, "jd.xlsx")!;

        Assert.Contains("Department | Job Grade | Job Code", text);
    }

    // Cột chỉ có DỮ LIỆU mà không có tiêu đề (bảng phụ dán cạnh, ô tiêu đề gộp) vẫn phải ra bản đọc dưới
    // tên "(cột n)": cắt bề rộng theo riêng hàng tiêu đề thì dữ liệu của chúng biến mất không dấu vết, mà
    // im lặng mất dữ liệu tệ hơn hẳn một cái tên tạm mà người dùng gọi lại được ở bảng cột.
    [Fact]
    public void ExtractXlsx_KeepsColumnsThatHaveDataButNoHeader()
    {
        var bytes = BuildXlsxWithCells(
            new Row(Text("A1", "JD code"), Text("B1", "Position title"), Text("C1", "PC level")),
            new Row(Text("A2", "HcP-001"), Text("B2", "Worker"), Text("C2", "PC1"), Text("D2", "MSE1")),
            new Row(Text("A3", "HcP-002"), Text("B3", "Operator"), Text("C3", "PC2"), Text("D3", "MSE2")));

        var text = SpreadsheetTextExtractor.Extract(bytes, "jd.xlsx")!;

        Assert.Contains("Tổng: 2 dòng dữ liệu, 4 cột.", text);
        Assert.Contains("(cột 4): có giá trị 2/2", text);
    }

    // Dòng trống xen giữa bảng (rất hay gặp ngay dưới hàng tiêu đề) không phải bản ghi: đếm nó vào thì mọi
    // tỉ lệ "có giá trị n/m" của khối thống kê lệch, và nó chiếm một suất trong 29 dòng mẫu.
    [Fact]
    public void ExtractXlsx_SkipsBlankRowsInsideTheTable()
    {
        var bytes = BuildXlsxWithCells(
            new Row(Text("A1", "Mã"), Text("B1", "Tên")),
            new Row(Text("A2", ""), Text("B2", "")),
            new Row(Text("A3", "M1"), Text("B3", "An")));

        var text = SpreadsheetTextExtractor.Extract(bytes, "s.xlsx")!;

        Assert.Contains("Tổng: 1 dòng dữ liệu, 2 cột.", text);
        Assert.Contains("Tên: có giá trị 1/1", text);
    }

    // Ca thật: file quản lý tủ locker hơn chục sheet. Text mỗi nguồn bị cắt ở MaxTextCharsPerFile và GIỮ
    // PHẦN ĐẦU, nên với bố cục cũ (sheet 1 trọn vẹn, rồi sheet 2…) BA chỉ thấy vài sheet đầu và kể lại "2.092
    // dòng tủ khu vực giày và 1.368 dòng tủ nam" trong khi tệp có khoảng 4.460 tủ ở bảy khu vực. Tổng quan
    // mỗi sheet một dòng phải đứng ĐẦU text, và thống kê của MỌI sheet đứng trước dòng mẫu của sheet đầu.
    [Fact]
    public void ExtractXlsx_MultiSheet_ListsEverySheetUpFront_AndPutsAllStatsBeforeAnySampleRows()
    {
        var bytes = BuildWorkbook(
            ("Shoe", false, Locker("S", 60)),
            ("Male", false, Locker("M", 40)),
            ("Visitor", true, Locker("V", 5)));

        var text = SpreadsheetTextExtractor.Extract(bytes, "locker.xlsx")!;

        Assert.StartsWith(SpreadsheetTextExtractor.WorkbookOverviewHeading + ": 3 sheet có dữ liệu, tổng 105 dòng dữ liệu", text);
        Assert.Contains("- Shoe: 60 dòng · 3 cột: Số tủ, Mã NV, Trạng thái", text);
        Assert.Contains("- Visitor (sheet ẩn): 5 dòng", text);

        var lastStats = text.LastIndexOf(SpreadsheetTextExtractor.ColumnStatsHeading, StringComparison.Ordinal);
        var firstRows = text.IndexOf(SpreadsheetTextExtractor.DataRowsHeading, StringComparison.Ordinal);
        Assert.True(lastStats < firstRows, "thống kê của sheet cuối phải đứng trước dòng mẫu của sheet đầu");

        // Bảng cột vẫn đọc được tên cột thật từ khối thống kê của từng sheet.
        Assert.Equal(new[] { "Số tủ", "Mã NV", "Trạng thái" }, SourceColumnMapBuilder.ReadColumnNames(text));
    }

    // Các phát hiện đắt nhất của một tệp quản lý bằng tay nằm ở chỗ NỐI giữa các sheet: một nhân viên giữ
    // tủ ở hai khu. Model chỉ thấy vài dòng mẫu của mỗi sheet nên không tự so được — máy phải so hộ.
    [Fact]
    public void ExtractXlsx_MultiSheet_ReportsKeyValuesThatAppearInMoreThanOneSheet()
    {
        var male = Locker("M", 40);
        male[5][1] = "S-NV3"; // nhân viên S-NV3 giữ tủ ở cả khu giày lẫn khu nam

        var text = SpreadsheetTextExtractor.Extract(BuildWorkbook(("Shoe", false, Locker("S", 60)), ("Male", false, male)), "l.xlsx")!;

        Assert.Contains("Mã NV (ở Shoe, Male): 1 giá trị có mặt ở hơn một sheet · vd: S-NV3 (Shoe, Male)", text);
        // Cột danh mục trùng qua sheet là hiển nhiên — không được nêu.
        Assert.DoesNotContain("Trạng thái (ở", text);
    }

    // Trùng số tủ / một người hai tủ: mỗi giá trị chỉ lặp hai lần nên chìm dưới top 5 "hay gặp nhất". Ô lỗi
    // công thức (#VALUE! ở sheet SUMMARY) là dữ kiện về chất lượng tệp, phải nêu riêng.
    [Fact]
    public void ExtractXlsx_FlagsRepeatedKeysAndFormulaErrors()
    {
        var rows = Locker("S", 30);
        rows[3][0] = "S-1";       // số tủ S-1 xuất hiện hai lần
        rows[7][2] = "#VALUE!";

        var text = SpreadsheetTextExtractor.Extract(BuildWorkbook(("Shoe", false, rows)), "l.xlsx")!;

        Assert.Contains("1 giá trị lặp ở hơn một dòng", text);
        Assert.Contains("1 ô lỗi công thức (#VALUE!)", text);
        // Một sheet thì không có khối tổng quan — nó trùng khít với dòng "Tổng:".
        Assert.DoesNotContain(SpreadsheetTextExtractor.WorkbookOverviewHeading, text);
    }

    // Ô inline string (<is><t>…</t></is>, không có <v>) — cách nhiều bộ xuất file ngoài Excel ghi chữ. Đọc
    // mỗi <v> thì cả sheet thành ô rỗng và file bị coi là "không đọc được gì".
    [Fact]
    public void ExtractXlsx_ReadsInlineStringCells()
    {
        static Cell Inline(string reference, string value) => new()
        {
            CellReference = reference,
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text(value))
        };

        var bytes = BuildXlsxWithCells(
            new Row(Inline("A1", "Số tủ"), Inline("B1", "Trạng thái")),
            new Row(Inline("A2", "S-1"), Inline("B2", "available")));

        var text = SpreadsheetTextExtractor.Extract(bytes, "inline.xlsx")!;

        Assert.Contains("Số tủ | Trạng thái", text);
        Assert.Contains("S-1 | available", text);
    }

    // Bảng locker giả: Số tủ (khóa), Mã NV (khóa), Trạng thái (danh mục).
    private static string[][] Locker(string prefix, int count)
    {
        var rows = new List<string[]> { new[] { "Số tủ", "Mã NV", "Trạng thái" } };
        for (var i = 0; i < count; i++)
            rows.Add(new[] { $"{prefix}-{i}", $"{prefix}-NV{i}", i % 3 == 0 ? "available" : "in use" });
        return rows.ToArray();
    }

    // .xlsx nhiều sheet, ô inline string (đủ cho đường đọc theo CellReference vắng mặt).
    private static byte[] BuildWorkbook(params (string Name, bool Hidden, string[][] Rows)[] sheets)
    {
        using var ms = new MemoryStream();
        using (var doc = SpreadsheetDocument.Create(ms, DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var sheetList = workbookPart.Workbook.AppendChild(new Sheets());
            uint id = 1;
            foreach (var (name, hidden, rows) in sheets)
            {
                var sheetData = new SheetData();
                foreach (var row in rows)
                {
                    var r = new Row();
                    foreach (var cell in row)
                        r.AppendChild(new Cell { DataType = CellValues.String, CellValue = new CellValue(cell) });
                    sheetData.AppendChild(r);
                }
                var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
                worksheetPart.Worksheet = new Worksheet(sheetData);
                var sheet = new Sheet { Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = id++, Name = name };
                if (hidden)
                    sheet.State = SheetStateValues.Hidden;
                sheetList.AppendChild(sheet);
            }
            workbookPart.Workbook.Save();
        }
        return ms.ToArray();
    }

    private static Cell Text(string reference, string value) => new()
    {
        CellReference = reference,
        DataType = CellValues.String,
        CellValue = new CellValue(value)
    };

    private static byte[] BuildXlsxWithCells(params Row[] rows)
    {
        using var ms = new MemoryStream();
        using (var doc = SpreadsheetDocument.Create(ms, DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();

            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData(rows));

            workbookPart.Workbook.AppendChild(new Sheets()).AppendChild(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "S"
            });
            workbookPart.Workbook.Save();
        }
        return ms.ToArray();
    }

    // Dựng .xlsx có ô rỗng bị LƯỢC BỎ (đúng cách Excel xuất file thật): hàng dữ liệu chỉ có ô A2 và C2.
    private static byte[] BuildXlsxWithGaps()
    {
        using var ms = new MemoryStream();
        using (var doc = SpreadsheetDocument.Create(ms, DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();

            var sheetData = new SheetData(
                new Row(Text("A1", "Tên"), Text("B1", "Đang dùng"), Text("C1", "Phòng")),
                new Row(Text("A2", "An"), Text("C2", "Kỹ thuật")));   // B2 bị lược bỏ

            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(sheetData);

            workbookPart.Workbook.AppendChild(new Sheets()).AppendChild(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Thưa"
            });
            workbookPart.Workbook.Save();
        }
        return ms.ToArray();
    }

    // Dựng một .xlsx tối giản (mọi ô là shared string) để test bám đúng đường đọc SharedStringTable.
    private static byte[] BuildXlsx(string sheetName, params string[][] rows)
    {
        using var ms = new MemoryStream();
        using (var doc = SpreadsheetDocument.Create(ms, DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();

            var sharedPart = workbookPart.AddNewPart<SharedStringTablePart>();
            sharedPart.SharedStringTable = new SharedStringTable();
            var index = new Dictionary<string, int>();
            int Intern(string s)
            {
                if (index.TryGetValue(s, out var i)) return i;
                sharedPart.SharedStringTable.AppendChild(new SharedStringItem(new Text(s)));
                index[s] = index.Count;
                return index[s];
            }

            var sheetData = new SheetData();
            foreach (var row in rows)
            {
                var r = new Row();
                foreach (var cell in row)
                    r.AppendChild(new Cell { DataType = CellValues.SharedString, CellValue = new CellValue(Intern(cell).ToString()) });
                sheetData.AppendChild(r);
            }

            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(sheetData);

            var sheets = workbookPart.Workbook.AppendChild(new Sheets());
            sheets.AppendChild(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = sheetName
            });
            workbookPart.Workbook.Save();
        }
        return ms.ToArray();
    }
}
