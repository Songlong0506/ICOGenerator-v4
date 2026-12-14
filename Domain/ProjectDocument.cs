namespace ICOGenerator.Domain;

public class ProjectDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ProjectId { get; set; }
    public Project Project { get; set; } = default!;

    public Guid? AgentId { get; set; }
    public Agent? Agent { get; set; }

    public string Folder { get; set; } = "01_Requirement";

    /// <summary>Tên phiên bản của bản nháp. Mọi bản khác (<c>V{n}</c>) đều là bản đã duyệt.</summary>
    public const string DraftVersion = "draft";

    /// <summary>
    /// <see cref="DraftVersion"/> = bản nháp chưa duyệt; <c>V{n}</c> = bản đã duyệt. Cột này là cờ duyệt DUY NHẤT:
    /// "draft" chỉ đổi thành "V{n}" lúc duyệt (<c>ApproveRequirementUseCase</c>), tài liệu sinh thẳng vào bản
    /// đã duyệt thì ghi luôn "V{n}". Hỏi "đã duyệt chưa" = <c>VersionName != DraftVersion</c> — viết thẳng như
    /// vậy trong truy vấn để EF dịch được xuống SQL.
    /// </summary>
    public string VersionName { get; set; } = DraftVersion;

    public string FileName { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;
    public string? FilePath { get; set; }
    public int TokenUsed { get; set; }

    /// <summary>
    /// Ảnh chụp <c>Project.FlowMap</c> (bảng luồng) đúng lúc soạn bản Product Brief này — nguồn của mục «Luồng sử
    /// dụng điển hình» ở tab "Trực quan" của popup Brief. Chỉ Product Brief có; tài liệu khác để null.
    /// <para>
    /// Vì sao không đọc thẳng <c>Project.FlowMap</c>: cột đó là bản SỐNG, bị ráp lại mỗi lần bấm "Write
    /// Requirement" — mở lại V1 sau này sẽ vẽ luồng của hiện tại chứ không phải luồng mà V1 kể. Approve chỉ đổi
    /// <see cref="VersionName"/> của chính dòng này nên ảnh chụp tự đi theo lên <c>V{n}</c>. null = bản soạn trước
    /// khi có tab Trực quan ⇒ popup chỉ có tab Văn bản. Xem docs/requirement-flow.md, mục "Tab Trực quan".
    /// </para>
    /// </summary>
    public string? FlowMapSnapshot { get; set; }

    /// <summary>
    /// Ảnh chụp <c>Project.UxBlueprint</c> (bản thiết kế UX) đúng lúc soạn tài liệu này. Với Product Brief: nguồn
    /// của mục «Các màn hình chính» ở tab "Trực quan", cùng lý do và vòng đời với <see cref="FlowMapSnapshot"/>.
    /// Với AI Design Spec: đúng bản thiết kế đã chèn vào §5/§6c/§6d/§6e của spec đó — bước POC dựng màn hình
    /// từ nó (<c>PocBlueprintSource</c>), để bản demo khớp chữ của spec nó đi kèm.
    /// </summary>
    public string? UxBlueprintSnapshot { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Lịch sử nội dung: một revision mỗi lần Content bị ghi/ghi đè (xem ProjectDocumentRevision).</summary>
    public List<ProjectDocumentRevision> Revisions { get; set; } = new();
}
