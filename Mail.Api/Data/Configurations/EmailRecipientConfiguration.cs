using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Mail.Api.Data.Configurations;

public sealed class EmailRecipientConfiguration : IEntityTypeConfiguration<EmailRecipient>
{
    public void Configure(EntityTypeBuilder<EmailRecipient> builder)
    {
        builder.ToTable("EmailRecipient", t =>
        {
            t.HasCheckConstraint("CK_EmailRecipient_Kind", "[Kind] IN ('to', 'cc', 'bcc')");
            t.HasCheckConstraint("CK_EmailRecipient_Status", "[Status] IN ('Pending', 'Sent', 'Invalid', 'Rejected')");
        });
        builder.HasKey(x => x.EmailRecipientId).HasName("PK_EmailRecipient");
        builder.Property(x => x.Address).HasMaxLength(320);
        builder.Property(x => x.Kind)
            .HasMaxLength(3)
            .IsUnicode(false)
            .HasConversion(v => v.ToString().ToLowerInvariant(), v => Enum.Parse<RecipientKind>(v, true));
        builder.Property(x => x.Status)
            .HasMaxLength(20)
            .IsUnicode(false)
            .HasConversion<string>()
            .HasDefaultValue(RecipientStatus.Pending);
        builder.Property(x => x.SmtpStatus).HasMaxLength(100);
        builder.HasOne(x => x.Email)
            .WithMany(x => x.Recipients)
            .HasForeignKey(x => x.EmailId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_EmailRecipient_EmailMessage");
        builder.HasIndex(x => x.EmailId).HasDatabaseName("IX_EmailRecipient_EmailId");
        builder.HasIndex(x => x.Address).HasDatabaseName("IX_EmailRecipient_Address");
    }
}
