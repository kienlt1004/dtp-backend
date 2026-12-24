using Domain.DataModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class SystemSettingConfiguration :IEntityTypeConfiguration<SystemSetting>
{
    public void Configure(EntityTypeBuilder<SystemSetting> builder)
    {
        builder.Property(o => o.SettingCode)
            .HasConversion<string>();
        builder.Property(o => o.SettingKey)
            .HasConversion<string>();

        builder.HasData(
            Default("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e01", SettingKey.FreeCancellationPeriod),
            Default("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e02", SettingKey.NonRefundablePeriod),
            Default("0b1f6f0e-6a53-4f0f-9d0a-6c1b0f7a5e03", SettingKey.CancelFee));
    }

    private static SystemSetting Default(string id, SettingKey key) => new()
    {
        Id = new Guid(id),
        SettingCode = SettingCode.Refund,
        SettingKey = key,
        SettingValue = SystemSetting.DefaultValue(key)
    };
}