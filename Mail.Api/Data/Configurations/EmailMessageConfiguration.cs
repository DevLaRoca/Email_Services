using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Mail.Api.Data.Configurations;

public sealed class EmailMessageConfiguration : IEntityTypeConfiguration<EmailMessage>
{
    public void Configure(EntityTypeBuilder<EmailMessage> builder)
    {
        builder.ToTable("EmailMessage", t =>
        {
            t.HasCheckConstraint("CK_EmailMessage_Status", "[Status] IN ('Queued', 'Sending', 'Sent', 'PartiallySent', 'Failed', 'Cancelled')");
            t.HasCheckConstraint("CK_EmailMessage_Priority", "[Priority] IN (0, 1, 2)");
            t.HasCheckConstraint("CK_EmailMessage_Layout", "[Layout] IN ('corporativo', 'ninguno')");
            t.HasCheckConstraint("CK_EmailMessage_Metadata", "[Metadata] IS NULL OR ISJSON([Metadata]) = 1");
        });
        builder.HasKey(x => x.EmailId).HasName("PK_EmailMessage");
        builder.Property(x => x.EmailId).HasDefaultValueSql("NEWSEQUENTIALID()").ValueGeneratedOnAdd();
        builder.Property(x => x.SourceApp).HasMaxLength(100);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(200);
        builder.Property(x => x.FromAddress).HasMaxLength(320);
        builder.Property(x => x.FromName).HasMaxLength(200);
        builder.Property(x => x.Subject).HasMaxLength(400);
        builder.Property(x => x.Body).HasColumnType("nvarchar(max)");
        builder.Property(x => x.Layout)
            .HasMaxLength(20)
            .IsUnicode(false)
            .HasConversion(v => v.ToString().ToLowerInvariant(), v => Enum.Parse<EmailLayout>(v, true))
            .HasDefaultValue(EmailLayout.Corporativo);
        builder.Property(x => x.Signature).HasMaxLength(200);
        builder.Property(x => x.Sensitive).HasDefaultValue(false);
        builder.Property(x => x.Status)
            .HasMaxLength(20)
            .IsUnicode(false)
            .HasConversion<string>()
            .HasDefaultValue(EmailStatus.Queued);
        builder.Property(x => x.Priority).HasColumnType("tinyint").HasDefaultValue(EmailPriority.Normal).HasSentinel(EmailPriority.Normal);
        builder.Property(x => x.Attempts).HasDefaultValue(0);
        builder.Property(x => x.NextAttemptAt).HasPrecision(3).HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(x => x.SendingStartedAt).HasPrecision(3);
        builder.Property(x => x.SentAt).HasPrecision(3);
        builder.Property(x => x.CreatedAt).HasPrecision(3).HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(x => x.CorrelationId).HasMaxLength(100);
        builder.Property(x => x.LastErrorCode).HasMaxLength(50).IsUnicode(false);
        builder.Property(x => x.LastErrorMessage).HasMaxLength(2000);
        builder.Property(x => x.TestModeActive).HasDefaultValue(false);
        builder.Property(x => x.Metadata).HasColumnType("nvarchar(max)");
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasOne(x => x.ApiClient)
            .WithMany()
            .HasForeignKey(x => x.ApiClientId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_EmailMessage_ApiClient");
        builder.HasOne(x => x.Template)
            .WithMany()
            .HasForeignKey(x => x.TemplateId)
            .OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("FK_EmailMessage_EmailTemplate");
        builder.HasIndex(x => new { x.SourceApp, x.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("UQ_EmailMessage_SourceApp_IdempotencyKey");
        builder.HasIndex(x => new { x.Status, x.Priority, x.NextAttemptAt }).HasDatabaseName("IX_EmailMessage_Queue");
        builder.HasIndex(x => x.CreatedAt).HasDatabaseName("IX_EmailMessage_CreatedAt");
        builder.HasIndex(x => new { x.SourceApp, x.CreatedAt })
            .IncludeProperties(x => x.Status)
            .HasDatabaseName("IX_EmailMessage_SourceApp_CreatedAt");
    }
}
