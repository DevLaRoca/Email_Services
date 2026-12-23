using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Mail.Api.Data.Configurations;

public sealed class ApiClientConfiguration : IEntityTypeConfiguration<ApiClient>
{
    public void Configure(EntityTypeBuilder<ApiClient> builder)
    {
        builder.ToTable("ApiClient");
        builder.HasKey(x => x.ApiClientId).HasName("PK_ApiClient");
        builder.Property(x => x.SourceApp).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(200);
        builder.Property(x => x.KeyHash).HasColumnType("varbinary(32)");
        builder.Property(x => x.CanSend).HasDefaultValue(true).HasSentinel(true);
        builder.Property(x => x.CanAdmin).HasDefaultValue(false);
        builder.Property(x => x.FromAddress).HasMaxLength(320);
        builder.Property(x => x.FromName).HasMaxLength(200);
        builder.Property(x => x.Active).HasDefaultValue(true).HasSentinel(true);
        builder.Property(x => x.ExpiresAt).HasPrecision(3);
        builder.Property(x => x.CreatedAt).HasPrecision(3).HasDefaultValueSql("SYSUTCDATETIME()");
        builder.HasIndex(x => x.KeyHash).IsUnique().HasDatabaseName("UQ_ApiClient_KeyHash");
        builder.HasIndex(x => x.SourceApp).HasDatabaseName("IX_ApiClient_SourceApp");
    }
}
