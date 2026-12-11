using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Mail.Api.Data.Configurations;

public sealed class EmailTemplateConfiguration : IEntityTypeConfiguration<EmailTemplate>
{
    public void Configure(EntityTypeBuilder<EmailTemplate> builder)
    {
        builder.ToTable("EmailTemplate");
        builder.HasKey(x => x.TemplateId).HasName("PK_EmailTemplate");
        builder.Property(x => x.Key).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(200);
        builder.Property(x => x.Subject).HasMaxLength(400);
        builder.Property(x => x.Html).HasColumnType("nvarchar(max)");
        builder.Property(x => x.DefaultTo).HasMaxLength(1000);
        builder.Property(x => x.DefaultCc).HasMaxLength(1000);
        builder.Property(x => x.DefaultBcc).HasMaxLength(1000);
        builder.Property(x => x.Active).HasDefaultValue(true).HasSentinel(true);
        builder.Property(x => x.CreatedAt).HasPrecision(3).HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(x => x.CreatedBy).HasMaxLength(100);
        builder.Property(x => x.UpdatedAt).HasPrecision(3);
        builder.Property(x => x.UpdatedBy).HasMaxLength(100);
        builder.HasIndex(x => x.Key).IsUnique().HasDatabaseName("UQ_EmailTemplate_Key");
        builder.HasIndex(x => x.LegacyTemplateId)
            .IsUnique()
            .HasFilter("[LegacyTemplateId] IS NOT NULL")
            .HasDatabaseName("UX_EmailTemplate_LegacyTemplateId");
    }
}
