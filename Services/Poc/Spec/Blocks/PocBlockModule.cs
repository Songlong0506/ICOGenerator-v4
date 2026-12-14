using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// MỘT LOẠI KHỐI của bản demo, trọn trong một lớp: mô tả (<see cref="Info"/> — tên, khối có cần đối tượng không,
/// dòng hướng dẫn cho agent, thành phần UI tương ứng, tài nguyên shell), luật riêng (<see cref="Validate"/>), cách dựng
/// HTML (<see cref="Render"/>), thứ đã dựng (<see cref="Shape"/>) và đoạn đặc tả bàn giao (<see cref="WriteHandoff"/>).
///
/// Thêm một loại khối = thêm một lớp con và đăng ký nó trong <see cref="PocBlockCatalog"/>; validator, bộ dựng, prompt,
/// bố cục mặc định và đặc tả bàn giao tự nhận khối mới — không có <c>switch</c> theo loại khối nào phải sửa thêm.
/// </summary>
internal abstract class PocBlockModule
{
    public abstract PocBlockInfo Info { get; }

    /// <summary>
    /// Khoá neo của khối (<c>data-poc-block</c>, cũng là id của phần tử chính): <c>&lt;màn&gt;-&lt;id&gt;</c> khi đặc tả
    /// đặt id, không thì id tự đặt theo <see cref="PocBlockInfo.IdKind"/> + thứ tự.
    /// </summary>
    public virtual string Key(PocBlock block, PocScreenContext ctx) =>
        block.Id.Trim().Length > 0 ? $"{ctx.Slug}-{PocSpecModel.Slug(block.Id)}" : ctx.NextId(Info.IdKind);

    /// <summary>Luật riêng của loại khối (luật chung đã chạy trong <see cref="PocSpecValidator"/>).</summary>
    public virtual void Validate(PocBlockCheck check)
    {
    }

    /// <summary>
    /// HTML của khối. <paramref name="target"/> là đối tượng đã giải (luôn có với khối <see cref="PocBlockInfo.ObjectBound"/>).
    /// Chuỗi rỗng ⇒ khối không dựng gì (không neo, không vào đặc tả bàn giao).
    /// </summary>
    public abstract string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id);

    /// <summary>Thứ khối đã dựng ra — nguồn của đặc tả bàn giao và ghi chú review.</summary>
    public virtual PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) => PocBlockShape.None;

    /// <summary>Các dòng riêng của khối trong đặc tả bàn giao (dưới dòng tên khối, trên dòng "Object:").</summary>
    public virtual void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
    }
}

/// <summary>Khối trình bày MỘT đối tượng: bộ dựng chỉ gọi khi đã có đối tượng.</summary>
internal abstract class PocObjectBlockModule : PocBlockModule
{
    public sealed override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id) =>
        target == null ? string.Empty : RenderObject(kit, block, target, ctx, id);

    protected abstract string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id);
}
