using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Khối MẶC ĐỊNH của một màn theo pattern của nó — dùng khi đặc tả không liệt kê khối nào cho màn đó. Nhờ vậy
/// bản demo đầu tiên (gieo trước khi model chạy) đã đủ mọi màn của thiết kế, và model chỉ cần ghi đè những màn
/// cần nhiều hơn mặc định (nhóm trường của trang chi tiết, các thẻ số của dashboard…).
/// </summary>
public static class PocSpecDefaults
{
    public static List<PocBlock> BlocksFor(PocSpecModel model, UxScreen screen)
    {
        var obj = model.Object(screen.Object);
        return screen.Pattern switch
        {
            UxPattern.Dashboard => Dashboard(model, screen),
            UxPattern.Report => Report(model, obj),
            UxPattern.ListDetail when obj != null => One(PocBlockType.ListDetail, obj),
            UxPattern.Detail when obj != null => One(PocBlockType.Detail, obj),
            UxPattern.Form when obj != null => One(PocBlockType.Form, obj),
            UxPattern.Wizard when obj != null => One(PocBlockType.Wizard, obj),
            UxPattern.Board when obj != null => One(PocBlockType.Board, obj),
            UxPattern.Calendar when obj != null => One(PocBlockType.Calendar, obj),
            UxPattern.Library when obj != null => One(PocBlockType.Library, obj),
            UxPattern.MasterData => MasterData(model, screen, obj),
            _ when obj != null => One(PocBlockType.Table, obj),
            _ => new List<PocBlock>()
        };
    }

    private static List<PocBlock> One(string type, UxObject obj) =>
        new() { new PocBlock { Type = type, Object = obj.Name } };

    private static List<PocBlock> MasterData(PocSpecModel model, UxScreen screen, UxObject? obj)
    {
        var objects = screen.Tabs.Select(model.Object).OfType<UxObject>().Select(o => o.Name).ToList();
        if (objects.Count == 0)
            objects = model.Blueprint.Objects.Where(o => o.IsCatalog).Select(o => o.Name).ToList();
        if (objects.Count == 0 && obj != null)
            objects.Add(obj.Name);
        return new List<PocBlock> { new() { Type = PocBlockType.Tabs, Objects = objects } };
    }

    // Dashboard: tổng số + số theo từng trạng thái đáng chú ý của đối tượng chính, và biểu đồ phân bổ trạng thái.
    private static List<PocBlock> Dashboard(PocSpecModel model, UxScreen screen)
    {
        var obj = model.Object(screen.Object)
                  ?? model.Blueprint.Objects.FirstOrDefault(o => o.States.Count > 0 && !o.IsCatalog)
                  ?? model.Blueprint.Objects.FirstOrDefault(o => !o.IsCatalog);
        if (obj == null)
            return new List<PocBlock>();
        var blocks = new List<PocBlock>();
        var kpis = new PocBlock { Type = PocBlockType.Kpis };
        kpis.Items.Add(new PocKpi { Label = "Total " + obj.Name.ToLowerInvariant() + "s", Icon = "collection", Object = obj.Name, Aggregate = "count" });
        var status = PocSpecModel.StatusField(obj);
        if (status != null)
        {
            var states = status.Options.Count > 0 ? status.Options : obj.States;
            foreach (var state in states.Where(s => PocStatusTone.Of(s) != PocStatusTone.Secondary).Take(3))
                kpis.Items.Add(new PocKpi
                {
                    Label = state,
                    Icon = PocStatusTone.Of(state) switch
                    {
                        PocStatusTone.Success => "check-circle",
                        PocStatusTone.Danger => "x-circle",
                        PocStatusTone.Warning => "hourglass-split",
                        _ => "arrow-repeat"
                    },
                    Tone = PocStatusTone.Of(state) switch
                    {
                        PocStatusTone.Success => "good",
                        PocStatusTone.Danger => "bad",
                        PocStatusTone.Warning => "warn",
                        _ => ""
                    },
                    Object = obj.Name,
                    Where = new Dictionary<string, string> { [status.Name] = state },
                    Aggregate = "count"
                });
        }
        blocks.Add(kpis);
        if (status != null)
            blocks.Add(new PocBlock
            {
                Type = PocBlockType.Chart, Chart = "donut", Object = obj.Name, GroupBy = status.Name,
                Aggregate = "count", Title = obj.Name + "s by status", Width = 6
            });
        return blocks;
    }

    private static List<PocBlock> Report(PocSpecModel model, UxObject? obj)
    {
        if (obj == null)
            return new List<PocBlock>();
        var blocks = new List<PocBlock>();
        var group = PocSpecModel.StatusField(obj) ?? obj.Fields.FirstOrDefault(f => f.Type is UxFieldType.Enum or UxFieldType.Reference);
        if (group != null)
            blocks.Add(new PocBlock
            {
                Type = PocBlockType.Chart, Chart = "bar", Object = obj.Name, GroupBy = group.Name,
                Aggregate = "count", Title = obj.Name + "s by " + group.Name.ToLowerInvariant(), Width = 12
            });
        blocks.Add(new PocBlock { Type = PocBlockType.Table, Object = obj.Name });
        return blocks;
    }
}
