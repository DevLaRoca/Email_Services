using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Mail.Api.Data.Configurations;

public sealed class EmailAttachmentConfiguration : IEntityTypeConfiguration<EmailAttachment>
{
    public void Configure(EntityTypeBuilder<EmailAttachment> builder)
    {
        builder.ToTable("EmailAttachment", t =>
        {
            t.HasCheckConstraint("CK_EmailAttachment_StorageKind", "[StorageKind] IN ('disk', 'fileservice')");
            t.HasCheckConstraint("CK_EmailAttachment_Inline", "[Inline] = 0 OR [ContentId] IS NOT NULL");
        });
        builder.HasKey(x => x.EmailAttachmentId).HasName("PK_EmailAttachment");
        builder.Property(x => x.FileName).HasMaxLength(260);
        builder.Property(x => x.ContentType).HasMaxLength(150);
        builder.Property(x => x.Inline).HasDefaultValue(false);
        builder.Property(x => x.ContentId).HasMaxLength(100);
        builder.Property(x => x.StorageKind)
            .HasMaxLength(20)
            .IsUnicode(false)
            .HasConversion(v => v.ToString().ToLowerInvariant(), v => Enum.Parse<AttachmentStorageKind>(v, true));
        builder.Property(x => x.StorageRef).HasMaxLength(500);
        builder.Property(x => x.Sha256).HasColumnType("char(64)").IsUnicode(false);
        builder.Property(x => x.ExpiresAt).HasPrecision(3);
        builder.Property(x => x.PurgedAt).HasPrecision(3);
        builder.HasOne(x => x.Email)
            .WithMany(x => x.Attachments)
            .HasForeignKey(x => x.EmailId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_EmailAttachment_EmailMessage");
        builder.HasIndex(x => x.EmailId).HasDatabaseName("IX_EmailAttachment_EmailId");
    }
}
