using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace Mail.Api.Data;

public sealed class MailDbContext(DbContextOptions<MailDbContext> options) : DbContext(options)
{
    public DbSet<ApiClient> ApiClients => Set<ApiClient>();
    public DbSet<EmailTemplate> EmailTemplates => Set<EmailTemplate>();
    public DbSet<EmailMessage> EmailMessages => Set<EmailMessage>();
    public DbSet<EmailRecipient> EmailRecipients => Set<EmailRecipient>();
    public DbSet<EmailAttachment> EmailAttachments => Set<EmailAttachment>();
    public DbSet<EmailAttempt> EmailAttempts => Set<EmailAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("mail");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(MailDbContext).Assembly);
        modelBuilder.HasDbFunction(typeof(MailDbContext).GetMethod(nameof(JsonValue), [typeof(string), typeof(string)])!)
            .HasTranslation(args => new SqlFunctionExpression("JSON_VALUE", args, nullable: true,
                argumentsPropagateNullability: [true, false], typeof(string), null));
    }

    public static string? JsonValue(string? json, string path) => throw new NotSupportedException();
}
