using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Sensors.Api.Data;

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
    public void Configure(EntityTypeBuilder<Device> builder)
    {
        builder.Property(device => device.Name).HasMaxLength(Device.NameMaxLength);
        builder.Property(device => device.Site).HasMaxLength(Device.SiteMaxLength);
        builder.Property(device => device.Kind).HasMaxLength(Device.KindMaxLength);
        builder.HasIndex(device => device.Name).IsUnique();
        builder.HasMany(device => device.Metrics).WithOne().HasForeignKey(metric => metric.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DeviceMetricConfiguration : IEntityTypeConfiguration<DeviceMetric>
{
    public void Configure(EntityTypeBuilder<DeviceMetric> builder)
    {
        builder.HasKey(metric => new { metric.DeviceId, metric.Name });
        builder.Property(metric => metric.Name).HasMaxLength(DeviceMetric.NameMaxLength);
        builder.Property(metric => metric.Unit).HasMaxLength(DeviceMetric.UnitMaxLength);
    }
}

internal sealed class DeviceKeyConfiguration : IEntityTypeConfiguration<DeviceKey>
{
    public void Configure(EntityTypeBuilder<DeviceKey> builder)
    {
        builder.Property(key => key.LookupId).HasMaxLength(32);
        builder.HasIndex(key => key.LookupId).IsUnique();
        builder.HasIndex(key => key.DeviceId);
        builder.HasOne<Device>().WithMany().HasForeignKey(key => key.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AlertRuleConfiguration : IEntityTypeConfiguration<AlertRule>
{
    public void Configure(EntityTypeBuilder<AlertRule> builder)
    {
        builder.Property(rule => rule.Metric).HasMaxLength(DeviceMetric.NameMaxLength);
        builder.Property(rule => rule.Kind).HasConversion<string>().HasMaxLength(16);
        builder.HasIndex(rule => rule.DeviceId);
        builder.HasOne<Device>().WithMany().HasForeignKey(rule => rule.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AlertRuleStateConfiguration : IEntityTypeConfiguration<AlertRuleState>
{
    public void Configure(EntityTypeBuilder<AlertRuleState> builder)
    {
        builder.HasKey(state => state.RuleId);
        builder.HasOne<AlertRule>().WithOne().HasForeignKey<AlertRuleState>(state => state.RuleId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AlertConfiguration : IEntityTypeConfiguration<Alert>
{
    public void Configure(EntityTypeBuilder<Alert> builder)
    {
        builder.Property(alert => alert.Metric).HasMaxLength(DeviceMetric.NameMaxLength);
        builder.Property(alert => alert.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(alert => alert.AcknowledgedBy).HasMaxLength(450);
        // The last guard against two open alerts for one rule, should two evaluators ever run at once.
        builder.HasIndex(alert => alert.RuleId).IsUnique().HasFilter("\"ClosedAt\" IS NULL").HasDatabaseName("IX_Alerts_OneOpenPerRule");
        builder.HasIndex(alert => new { alert.DeviceId, alert.OpenedAt });
        builder.HasIndex(alert => alert.OpenedAt);
        builder.HasOne<AlertRule>().WithMany().HasForeignKey(alert => alert.RuleId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Device>().WithMany().HasForeignKey(alert => alert.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}
