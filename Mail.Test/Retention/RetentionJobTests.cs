using Mail.Api.Data;
using Mail.Api.Domain;
using Mail.Api.Retention;
using Mail.Test.Db;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Mail.Test.Retention;

public sealed class RetentionJobTests
{
    private const string Skip = "LocalDB no disponible";
    [Fact]
    public async Task Limpieza_AplicaLasReglasYEsIdempotente()
    {
        await using var db = new LocalDbFixture();
        await db.InitializeAsync();
        Assert.SkipUnless(db.Available, Skip);

        var sent31 = await SeedAsync(db, EmailStatus.Sent, 31, withReport: true);
        var failed31 = await SeedAsync(db, EmailStatus.Failed, 31);
        var failed366 = await SeedAsync(db, EmailStatus.Failed, 366);
        var sent29 = await SeedAsync(db, EmailStatus.Sent, 29);
        var queued40 = await SeedAsync(db, EmailStatus.Queued, 40);
        var sent366 = await SeedAsync(db, EmailStatus.Sent, 366);

        var result = await RunAsync(db);

        Assert.Equal(new RetentionResult(BodiesPurged: 2, AttachmentsPurged: 3, RecordsDeleted: 2), result);

        var purged = await LoadAsync(db, sent31);
        Assert.Null(purged.Body);
        Assert.All(purged.Attachments, a => Assert.NotNull(a.PurgedAt));

        var keptFailed = await LoadAsync(db, failed31);
        Assert.NotNull(keptFailed.Body);
        Assert.All(keptFailed.Attachments, a => Assert.Null(a.PurgedAt));

        Assert.Null(await FindAsync(db, failed366));
        Assert.Null(await FindAsync(db, sent366));
        Assert.Equal(0, await CountChildrenAsync(db, failed366) + await CountChildrenAsync(db, sent366));

        var recent = await LoadAsync(db, sent29);
        Assert.NotNull(recent.Body);
        Assert.All(recent.Attachments, a => Assert.Null(a.PurgedAt));

        var queued = await LoadAsync(db, queued40);
        Assert.NotNull(queued.Body);
        Assert.Equal(EmailStatus.Queued, queued.Status);

        Assert.Equal(new RetentionResult(0, 0, 0), await RunAsync(db));
    }

    private static async Task<RetentionResult> RunAsync(LocalDbFixture db)
    {
        await using var context = NewContext(db);
        var job = new RetentionJob(context, Options.Create(new RetentionOptions { BatchSize = 2 }), TimeProvider.System);
        return await job.RunAsync(TestContext.Current.CancellationToken);
    }

    private static MailDbContext NewContext(LocalDbFixture db) => new(
        new DbContextOptionsBuilder<MailDbContext>()
            .UseSqlServer(db.ConnectionString, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail"))
            .Options);

    private static async Task<Guid> SeedAsync(LocalDbFixture db, EmailStatus status, int ageDays, bool withReport = false)
    {
        var id = Guid.NewGuid();
        var email = new EmailMessage
        {
            EmailId = id,
            SourceApp = "tareas-programadas",
            ApiClientId = 1,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            Subject = "Asunto",
            Body = "<p>Hola</p>",
            Status = status,
            NextAttemptAt = DateTime.UtcNow,
            Recipients = [new EmailRecipient { Address = "a@dominio.com", Kind = RecipientKind.To }],
            AttemptsLog = [new EmailAttempt { StartedAt = DateTime.UtcNow, ElapsedMs = 5, Result = AttemptResult.Sent }],
            Attachments =
            [
                new EmailAttachment
                {
                    FileName = "doc.pdf",
                    ContentType = "application/pdf",
                    StorageKind = AttachmentStorageKind.FileService,
                    StorageRef = Guid.NewGuid().ToString("D"),
                    Sha256 = new string('b', 64),
                },
            ],
        };
        if (withReport)
        {
            email.Attachments.Add(new EmailAttachment
            {
                FileName = "r.pdf",
                ContentType = "application/pdf",
                StorageKind = AttachmentStorageKind.FileService,
                StorageRef = Guid.NewGuid().ToString("D"),
                Sha256 = new string('a', 64),
            });
        }

        await using (var context = NewContext(db))
        {
            context.EmailMessages.Add(email);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await db.ExecuteAsync($"UPDATE mail.EmailMessage SET CreatedAt = DATEADD(day, -{ageDays}, SYSUTCDATETIME()) WHERE EmailId = '{id}'");
        return id;
    }

    private static async Task<EmailMessage> LoadAsync(LocalDbFixture db, Guid id)
    {
        await using var context = NewContext(db);
        return await context.EmailMessages.Include(e => e.Attachments).AsNoTracking()
            .SingleAsync(e => e.EmailId == id, TestContext.Current.CancellationToken);
    }

    private static async Task<EmailMessage?> FindAsync(LocalDbFixture db, Guid id)
    {
        await using var context = NewContext(db);
        return await context.EmailMessages.AsNoTracking().SingleOrDefaultAsync(e => e.EmailId == id, TestContext.Current.CancellationToken);
    }

    private static async Task<int> CountChildrenAsync(LocalDbFixture db, Guid id)
    {
        await using var context = NewContext(db);
        var ct = TestContext.Current.CancellationToken;
        return await context.EmailRecipients.CountAsync(r => r.EmailId == id, ct)
            + await context.EmailAttempts.CountAsync(a => a.EmailId == id, ct)
            + await context.EmailAttachments.CountAsync(a => a.EmailId == id, ct);
    }
}
