using ICOGenerator.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ICOGenerator.Tests.Organization;

// Công tắc của job đồng bộ là EmployeeApi:SyncCron: có lịch thì chạy, rỗng (hoặc thiếu cả section) thì tắt.
// Kiểm cả kiểu ghi đè rỗng mà dev/CI dùng (EmployeeApi__SyncCron= đè lên lịch trong appsettings.json).
public class EmployeeApiSettingsTests
{
    private static EmployeeApiSettings Bind(params (string Key, string? Value)[] layers)
    {
        var builder = new ConfigurationBuilder();
        foreach (var (key, value) in layers)
            builder.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value });
        return builder.Build().GetSection(EmployeeApiSettings.SectionName).Get<EmployeeApiSettings>()
            ?? new EmployeeApiSettings();
    }

    [Fact]
    public void Missing_section_is_disabled()
        => Assert.False(Bind().IsEnabled);

    [Fact]
    public void Cron_set_is_enabled()
        => Assert.True(Bind(("EmployeeApi:SyncCron", "0 11 * * *")).IsEnabled);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_override_disables(string overrideValue)
        => Assert.False(Bind(("EmployeeApi:SyncCron", "0 11 * * *"), ("EmployeeApi:SyncCron", overrideValue)).IsEnabled);
}
