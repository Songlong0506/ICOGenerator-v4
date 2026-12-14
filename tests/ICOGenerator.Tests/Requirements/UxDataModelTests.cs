using ICOGenerator.Application.Requirements;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Gates;
using ICOGenerator.Services.Requirements.Spec;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Mô hình dữ liệu (UxObject.Fields) là "hợp đồng dữ liệu" mà spec §6e, form của POC và bước Architecture cùng
// đọc. Bộ test giữ các chốt tất định quanh nó: chuẩn hoá theo kiểu, gộp đề xuất không đè trường người dùng sửa,
// bảng dữ liệu người dùng lưu, cổng thiết kế và bảng §6e.
public class UxDataModelTests
{
    private static UxObject Ticket(params UxField[] fields)
    {
        var obj = new UxObject { Name = "Locker Ticket", States = { "Pending", "Done" }, Fields = fields.ToList() };
        UxDataModelBuilder.ApplyCounts(new[] { obj });
        return obj;
    }

    private static UxObject Area() => new() { Name = "Area", IsCatalog = true, Fields = { new UxField { Name = "Name", Required = true } } };

    // ==== Clean: chỉ giữ ràng buộc hợp kiểu ====

    [Fact]
    public void Clean_DropsConstraintsThatDoNotFitTheType()
    {
        var field = UxDataModelBuilder.Clean(new UxFieldDraft
        {
            Name = "Return Date", Type = "date", MaxLength = 50, Min = 1, Max = 9, Options = { "A", "B" }, Reference = "Area"
        }, new[] { Area() })!;

        Assert.Equal(UxFieldType.Date, field.Type);
        Assert.Null(field.MaxLength);
        Assert.Null(field.Min);
        Assert.Null(field.Max);
        Assert.Empty(field.Options);
        Assert.Equal("", field.Reference);
    }

    [Theory]
    [InlineData("string", UxFieldType.Text)]
    [InlineData("textarea", UxFieldType.LongText)]
    [InlineData("integer", UxFieldType.Number)]
    [InlineData("something odd", UxFieldType.Text)]
    public void NormalizeType_MapsAliasesAndFallsBackToText(string raw, string expected)
        => Assert.Equal(expected, UxDataModelBuilder.NormalizeType(raw));

    [Fact]
    public void Clean_SystemAndComputedFieldsAreNeverRequired()
    {
        var objects = Array.Empty<UxObjectDraft>();
        Assert.False(UxDataModelBuilder.Clean(new UxFieldDraft { Name = "Created At", Type = "datetime", Required = true, System = true }, objects)!.Required);
        Assert.False(UxDataModelBuilder.Clean(new UxFieldDraft { Name = "Total", Type = "money", Required = true, Formula = "Qty × Price" }, objects)!.Required);
    }

    [Fact]
    public void Clean_ReferenceTakesTheObjectNameAsTheBlueprintSpellsIt()
        => Assert.Equal("Area", UxDataModelBuilder.Clean(new UxFieldDraft { Name = "Area", Type = "reference", Reference = "area" }, new[] { Area() })!.Reference);

    [Fact]
    public void Clean_NamelessFieldIsDropped()
        => Assert.Null(UxDataModelBuilder.Clean(new UxFieldDraft { Name = "  " }, Array.Empty<UxObjectDraft>()));

    // ==== Merge: đề xuất của lượt mô hình dữ liệu ====

    [Fact]
    public void Merge_ReplacesInPlace_AppendsNew_AndKeepsWhatTheDraftDoesNotMention()
    {
        var obj = Ticket(new UxField { Name = "Reason", MaxLength = 100 }, new UxField { Name = "Note" });
        var objects = new List<UxObject> { obj };

        UxDataModelBuilder.Merge(objects, new UxDataModelDraft
        {
            Objects = { new UxObjectFieldsDraft { Object = "locker ticket", Fields = { new UxFieldDraft { Name = "Reason", MaxLength = 500 }, new UxFieldDraft { Name = "Area", Type = "text" } } } }
        });

        Assert.Equal(new[] { "Reason", "Note", "Area" }, obj.Fields.Select(f => f.Name));
        Assert.Equal(500, obj.Fields[0].MaxLength);
        Assert.Equal(3, obj.FieldCount);
    }

    [Fact]
    public void Merge_NeverOverwritesOrRemovesAFieldTheUserEdited()
    {
        var obj = Ticket(new UxField { Name = "Reason", MaxLength = 100, EditedByUser = true }, new UxField { Name = "Phone" });
        var objects = new List<UxObject> { obj };

        UxDataModelBuilder.Merge(objects, new UxDataModelDraft
        {
            Objects = { new UxObjectFieldsDraft { Object = "Locker Ticket", Fields = { new UxFieldDraft { Name = "Reason", MaxLength = 9 } }, Removed = { "Reason", "Phone" } } }
        });

        var reason = Assert.Single(obj.Fields);
        Assert.Equal(100, reason.MaxLength);
    }

    [Fact]
    public void Merge_DoesNotBringBackAFieldTheUserDeleted()
    {
        var obj = Ticket(new UxField { Name = "Reason" });
        obj.RemovedFields.Add("Phone");

        UxDataModelBuilder.Merge(new List<UxObject> { obj }, new UxDataModelDraft
        {
            Objects = { new UxObjectFieldsDraft { Object = "Locker Ticket", Fields = { new UxFieldDraft { Name = "phone" } } } }
        });

        Assert.Equal(new[] { "Reason" }, obj.Fields.Select(f => f.Name));
    }

    [Fact]
    public void Merge_FieldCountCountsOnlyInputFields()
    {
        var obj = new UxObject { Name = "Order" };
        UxDataModelBuilder.Merge(new List<UxObject> { obj }, new UxDataModelDraft
        {
            Objects =
            {
                new UxObjectFieldsDraft
                {
                    Object = "Order",
                    Fields =
                    {
                        new UxFieldDraft { Name = "Qty", Type = "number" },
                        new UxFieldDraft { Name = "Total", Type = "money", Formula = "Qty × Price" },
                        new UxFieldDraft { Name = "Created By", Type = "user", System = true }
                    }
                }
            }
        });

        Assert.Equal(1, obj.FieldCount);
    }

    // ==== Repair + Lint ====

    [Fact]
    public void Lint_ReportsEveryBrokenField()
    {
        var obj = Ticket(
            new UxField { Name = "Type", Type = UxFieldType.Enum, Options = { "Only" } },
            new UxField { Name = "Owner", Type = UxFieldType.Reference, Reference = "Ghost" },
            new UxField { Name = "Qty", Type = UxFieldType.Number, Min = 9, Max = 1 },
            new UxField { Name = "qty", Type = UxFieldType.Number });

        var codes = UxDataModelLint.Check(new[] { obj, new UxObject { Name = "Empty" } }).Select(f => f.Code).ToList();

        Assert.Contains(UxDataLintCode.EnumWithoutOptions, codes);
        Assert.Contains(UxDataLintCode.UnknownReference, codes);
        Assert.Contains(UxDataLintCode.InvalidRange, codes);
        Assert.Contains(UxDataLintCode.DuplicateField, codes);
        Assert.Contains(UxDataLintCode.ObjectWithoutFields, codes);
    }

    [Fact]
    public void Repair_LeavesNothingForTheLintToReport()
    {
        var objects = new List<UxObject>
        {
            Ticket(
                new UxField { Name = "Type", Type = UxFieldType.Enum, Options = { "Only" } },
                new UxField { Name = "Owner", Type = UxFieldType.Reference, Reference = "Ghost" },
                new UxField { Name = "Qty", Type = UxFieldType.Number, Min = 9, Max = 1 },
                new UxField { Name = "qty", Type = UxFieldType.Number })
        };

        UxDataModelBuilder.Repair(objects);

        Assert.Empty(UxDataModelLint.Check(objects));
        Assert.Equal((1m, 9m), (objects[0].Fields[2].Min!.Value, objects[0].Fields[2].Max!.Value));
    }

    // ==== ApplyUserEdit: bảng dữ liệu người dùng lưu ====

    [Fact]
    public void ApplyUserEdit_FlagsOnlyFieldsThatChanged_AndRemembersDeletedOnes()
    {
        var obj = Ticket(new UxField { Name = "Reason", MaxLength = 100 }, new UxField { Name = "Phone" }, new UxField { Name = "Note" });

        UxDataModelBuilder.ApplyUserEdit(obj, new List<UxField>
        {
            new() { Name = "Note" },
            new() { Name = "Reason", MaxLength = 200 },
            new() { Name = "Email" }
        });

        Assert.Equal(new[] { "Note", "Reason", "Email" }, obj.Fields.Select(f => f.Name));
        Assert.Equal(new[] { false, true, true }, obj.Fields.Select(f => f.EditedByUser));
        Assert.Equal(new[] { "Phone" }, obj.RemovedFields);
        Assert.Equal(3, obj.FieldCount);
    }

    [Fact]
    public void ApplyUserEdit_AddingBackADeletedNameClearsIt()
    {
        var obj = Ticket(new UxField { Name = "Reason" });
        obj.RemovedFields.Add("Phone");

        UxDataModelBuilder.ApplyUserEdit(obj, new List<UxField> { new() { Name = "Reason" }, new() { Name = "Phone" } });

        Assert.Empty(obj.RemovedFields);
    }

    // ==== Ngưỡng dạng form ====

    [Theory]
    [InlineData(5, 7, true)]   // vượt ngưỡng danh mục đơn giản (6)
    [InlineData(7, 9, true)]   // vượt ngưỡng modal (8)
    [InlineData(2, 4, false)]
    [InlineData(9, 20, false)]
    public void CrossesLayoutLimit_OnlyWhenASideOfALimitChanges(int from, int to, bool expected)
        => Assert.Equal(expected, UxDataModelBuilder.CrossesLayoutLimit(from, to));

    [Fact]
    public void LayoutShifted_UnknownLaidOutCountNeverShifts()
    {
        Assert.False(UxDataModelBuilder.LayoutShifted(new UxObject { FieldCount = 12, DesignedFieldCount = 0 }));
        Assert.True(UxDataModelBuilder.LayoutShifted(new UxObject { FieldCount = 12, DesignedFieldCount = 4 }));
    }

    // ==== Cổng thiết kế ====

    [Fact]
    public void Gate_AnObjectWithoutFieldsMeansTheDataModelIsMissing()
    {
        var bp = new UxBlueprint { Objects = { Ticket(new UxField { Name = "Reason" }), new UxObject { Name = "Area" } } };
        Assert.True(UxDesignGate.MissingDataModel(UxBlueprintBuilder.Serialize(bp)));

        bp.Objects[1].Fields.Add(new UxField { Name = "Name" });
        Assert.False(UxDesignGate.MissingDataModel(UxBlueprintBuilder.Serialize(bp)));
    }

    [Fact]
    public void Gate_FieldEditsThatChangeTheFormShapeNeedARedesign()
    {
        var obj = Ticket(new UxField { Name = "Reason" });
        obj.DesignedFieldCount = 1;
        var bp = new UxBlueprint { Objects = { obj } };
        Assert.False(UxDesignGate.NeedsRedesign(UxBlueprintBuilder.Serialize(bp), null, null));

        obj.FieldCount = 12;
        Assert.True(UxDesignGate.NeedsRedesign(UxBlueprintBuilder.Serialize(bp), null, null));
    }

    // ==== ConfirmDataModelUseCase.Apply ====

    private static UxBlueprint SavedBlueprint()
    {
        var ticket = Ticket(new UxField { Name = "Reason", MaxLength = 100 });
        ticket.DesignedFieldCount = 1;
        return new UxBlueprint { Objects = { ticket, Area() } };
    }

    [Fact]
    public void Confirm_SavesTheSubmittedFields_AndIgnoresUnknownObjects()
    {
        var bp = SavedBlueprint();

        var result = ConfirmDataModelUseCase.Apply(bp, new List<UxObjectFieldsDraft>
        {
            new() { Object = "Locker Ticket", Fields = { new UxFieldDraft { Name = "Reason", MaxLength = 100 }, new UxFieldDraft { Name = "Area", Type = "reference", Reference = "Area" } } },
            new() { Object = "Ghost", Fields = { new UxFieldDraft { Name = "X" } } }
        });

        Assert.Equal("", result.Error);
        Assert.Equal(new[] { "Reason", "Area" }, bp.Objects[0].Fields.Select(f => f.Name));
        Assert.Equal(new[] { false, true }, bp.Objects[0].Fields.Select(f => f.EditedByUser));
        Assert.Equal(2, bp.Objects.Count);
        Assert.Equal("", result.Notice);
    }

    [Fact]
    public void Confirm_RefusesBrokenFields_AndTouchesNothing()
    {
        var bp = SavedBlueprint();

        var result = ConfirmDataModelUseCase.Apply(bp, new List<UxObjectFieldsDraft>
        {
            new() { Object = "Locker Ticket", Fields = { new UxFieldDraft { Name = "Type", Type = "enum", Options = { "Only" } } } }
        });

        Assert.Equal(0, result.Fields);
        Assert.Contains("Type", result.Error);
        Assert.Equal(new[] { "Reason" }, bp.Objects[0].Fields.Select(f => f.Name));
    }

    [Fact]
    public void Confirm_RefusesAnObjectLeftWithoutFields()
    {
        var result = ConfirmDataModelUseCase.Apply(SavedBlueprint(), new List<UxObjectFieldsDraft> { new() { Object = "Locker Ticket" } });

        Assert.Equal(0, result.Fields);
        Assert.Contains("Locker Ticket", result.Error);
    }

    [Fact]
    public void Confirm_SaysWhenTheFormMustBeLaidOutAgain()
    {
        var bp = SavedBlueprint();
        var many = Enumerable.Range(1, 10).Select(i => new UxFieldDraft { Name = $"Field {i}" }).ToList();

        var result = ConfirmDataModelUseCase.Apply(bp, new List<UxObjectFieldsDraft> { new() { Object = "Locker Ticket", Fields = many } });

        Assert.Equal(10, bp.Objects[0].FieldCount);
        Assert.Contains("Locker Ticket", result.Notice);
    }

    // ==== §6e và khối spec ====

    [Fact]
    public void FieldCatalog_IsATablePerObject_WithEscapedPipes()
    {
        var bp = new UxBlueprint
        {
            Objects =
            {
                Ticket(
                    new UxField { Name = "Employee ID", Required = true, Unique = true, MaxLength = 10, Format = "EMP-0000", ErrorMessage = "Mã đã tồn tại | nhập lại" },
                    new UxField { Name = "Created At", Type = UxFieldType.DateTime, System = true },
                    new UxField { Name = "Total", Type = UxFieldType.Money, Formula = "Qty × Price" }),
                new UxObject { Name = "No Fields Yet" }
            }
        };

        var section = UxSpecSections.RenderFieldCatalogSection(bp);

        Assert.StartsWith(AiDesignSpecFormat.FieldCatalogHeading, section);
        Assert.Contains("### Locker Ticket", section);
        Assert.DoesNotContain("### No Fields Yet", section);
        Assert.Contains("| Employee ID | text | Yes | unique · max 10 chars · format: EMP-0000 | Mã đã tồn tại \\| nhập lại |", section);
        Assert.Contains("| Created At | datetime | Auto |", section);
        Assert.Contains("| Total | money | Computed | = Qty × Price |", section);
    }

    [Fact]
    public void SpecSections_InsertTheFieldCatalogBeforeSection7_Idempotently_WithoutCountingItAsAScreen()
    {
        const string spec = """
            ## 6. Screens To Generate
            ### 6.1. Ticket List
            - bảng phiếu
            ## 7. UI/UX Direction
            - sidebar trái
            """;
        var json = UxBlueprintBuilder.Serialize(new UxBlueprint { Objects = { Ticket(new UxField { Name = "Reason", Required = true }) } });

        var once = UxSpecSections.Apply(spec, json);
        var twice = UxSpecSections.Apply(once, json);

        Assert.Equal(once, twice);
        Assert.True(once.IndexOf(AiDesignSpecFormat.FieldCatalogHeading, StringComparison.Ordinal) < once.IndexOf("## 7. UI/UX Direction", StringComparison.Ordinal));
        Assert.Equal(new[] { "Ticket List" }, ICOGenerator.Services.Poc.PocSpec.Parse(once).Screens);
    }

    [Fact]
    public void FieldCatalog_IsEmptyWithoutAnyFields()
        => Assert.Equal("", UxSpecSections.RenderFieldCatalogSection(new UxBlueprint { Objects = { new UxObject { Name = "A" } } }));

    [Fact]
    public void FieldLine_CarriesTypeRequirementAndRules()
        => Assert.Equal("Request Type (enum, required, options: New / Broken)",
            UxBlueprintRenderer.FieldLine(new UxField { Name = "Request Type", Type = UxFieldType.Enum, Required = true, Options = { "New", "Broken" } }));

    // ==== Tab Trực quan ====

    [Fact]
    public void BriefVisual_ListsOnlyObjectsThatHaveFields()
    {
        var bp = new UxBlueprint { Objects = { Ticket(new UxField { Name = "Reason" }), new UxObject { Name = "Area" } } };

        var vm = GetBriefVisualQuery.Build(null, UxBlueprintBuilder.Serialize(bp));

        var obj = Assert.Single(vm.Objects);
        Assert.Equal("Locker Ticket", obj.Name);
        Assert.False(vm.IsEmpty);
    }
}
