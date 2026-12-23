using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Mail.Api.Data.Configurations;

public sealed class EmailAttemptConfiguration : IEntityTypeConfiguration<EmailAttempt>
{
    public void Configure(EntityTypeBuilder<EmailAttempt> builder)
    {
        builder.ToTable("EmailAttempt", t =>
        {
            t.HasCheckConstraint("CK_EmailAttempt_Result", "[Result] IN ('Sent', 'PartiallySent', 'TransientError', 'PermanentError')");
        });
        builder.HasKey(x => x.EmailAttemptId).HasName("PK_EmailAttempt");
        builder.Property(x => x.StartedAt).HasPrecision(3);
        builder.Property(x => x.Result)
            .HasMaxLength(20)
            .IsUnicode(false)
            .HasConversion<string>();
        builder.Property(x => x.ErrorCode).HasMaxLength(50).IsUnicode(false);
        builder.Property(x => x.ErrorMessage).HasMaxLength(2000);
        builder.Property(x => x.SmtpStatus).HasMaxLength(100);
        builder.HasOne(x => x.Email)
            .WithMany(x => x.AttemptsLog)
            .HasForeignKey(x => x.EmailId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_EmailAttempt_EmailMessage");
        builder.HasIndex(x => x.EmailId).HasDatabaseName("IX_EmailAttempt_EmailId");
        builder.HasIndex(x => x.StartedAt).HasDatabaseName("IX_EmailAttempt_StartedAt");
    }
}
