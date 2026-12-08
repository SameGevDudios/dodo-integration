using DodoReportDelivery.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DodoReportDelivery.Infrastructure.Persistence.Configurations;

public sealed class DeliveryRunConfiguration : IEntityTypeConfiguration<DeliveryRun>
{
    public void Configure(EntityTypeBuilder<DeliveryRun> builder)
    {
        builder.ToTable("delivery_runs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ReportName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.PayloadHash).HasMaxLength(64).IsRequired();
        builder.Property(x => x.SourceFileName).HasMaxLength(255).IsRequired();
        builder.Property(x => x.OutputFileName).HasMaxLength(255).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();

        builder.HasIndex(x => x.PayloadHash);
        builder.HasIndex(x => x.ReportName);
        builder.HasIndex(x => x.CreatedAtUtc);

        builder.HasMany(x => x.Attempts)
            .WithOne(x => x.DeliveryRun)
            .HasForeignKey(x => x.DeliveryRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class DeliveryAttemptConfiguration : IEntityTypeConfiguration<DeliveryAttempt>
{
    public void Configure(EntityTypeBuilder<DeliveryAttempt> builder)
    {
        builder.ToTable("delivery_attempts");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecipientId).HasMaxLength(100).IsRequired();
        builder.Property(x => x.RecipientRole).HasMaxLength(150);
        builder.Property(x => x.Channel).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Destination).HasMaxLength(255).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ExternalMessageId).HasMaxLength(128);
        builder.Property(x => x.ErrorCode).HasMaxLength(64);
        builder.Property(x => x.ErrorMessage).HasMaxLength(2000);

        builder.HasIndex(x => new { x.DeliveryRunId, x.RecipientId, x.Channel });
    }
}
