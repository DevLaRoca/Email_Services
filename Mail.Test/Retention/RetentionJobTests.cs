using Mail.Api.Data;
using Mail.Api.Domain;
using Mail.Api.Retention;
using Mail.Api.Storage;
using Mail.Test.Db;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Mail.Test.Retention;

public sealed class RetentionJobTests : IDisposable
{
    private const string Skip = "LocalDB no disponible";
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mail-retention-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }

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

        var orphanOld = WriteFile("orphan/old.bin", TimeSpan.FromDays(2));
        var orphanNew = WriteFile("orphan/new.bin", TimeSpan.FromHours(1));

        var result = await RunAsync(db);

        Assert.Equal(new RetentionResult(BodiesPurged: 2, AttachmentsPurged: 3, RecordsDeleted: 2, OrphanFilesDeleted: 1), result);

        var purged = await LoadAsync(db, sent31.Id);
        Assert.Null(purged.Body);
        Assert.All(purged.Attachments, a => Assert.NotNull(a.PurgedAt));
        Assert.False(File.Exists(FullPath(sent31.File)));

        var keptFailed = await LoadAsync(db, failed31.Id);
        Assert.NotNull(keptFailed.Body);
        Assert.All(keptFailed.Attachments, a => Assert.Null(a.PurgedAt));
        Assert.True(File.Exists(FullPath(failed31.File)));

        Assert.Null(await FindAsync(db, failed366.Id));
        Assert.False(File.Exists(FullPath(failed366.File)));
        Assert.Null(await FindAsync(db, sent366.Id));
        Assert.False(File.Exists(FullPath(sent366.File)));
        Assert.Equal(0, await CountChildrenAsync(db, failed366.Id) + await CountChildrenAsync(db, sent366.Id));

        var recent = await LoadAsync(db, sent29.Id);
        Assert.NotNull(recent.Body);
        Assert.All(recent.Attachments, a => Assert.Null(a.PurgedAt));
        Assert.True(File.Exists(FullPath(sent29.File)));

        var queued = await LoadAsync(db, queued40.Id);
        Assert.NotNull(queued.Body);
        Assert.Equal(EmailStatus.Queued, queued.Status);
        Assert.True(File.Exists(FullPath(queued40.File)));

        Assert.False(File.Exists(orphanOld));
        Assert.True(File.Exists(orphanNew));
        Assert.True(Directory.Exists(folder));

        Assert.Equal(new RetentionResult(0, 0, 0, 0), await RunAsync(db));
    }

    private string FullPath(string relative) => Path.Combine(folder, relative);

    private string WriteFile(string relative, TimeSpan age)
    {
        var full = FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "contenido");
        File.SetLastWriteTimeUtc(full, DateTime.UtcNow - age);
        return full;
    }

    private async Task<RetentionResult> RunAsync(LocalDbFixture db)
    {
        await using var context = NewContext(db);
        var job = new RetentionJob(
            context,
            new DiskAttachmentStore(Options.Create(new AttachmentsOptions { Path = folder })),
            Options.Create(new RetentionOptions { BatchSize = 2 }),
            TimeProvider.System,
            NullLogger<RetentionJob>.Instance);
        return await job.RunAsync(TestContext.Current.CancellationToken);
    }

    private static MailDbContext NewContext(LocalDbFixture db) => new(
        new DbContextOptionsBuilder<MailDbContext>()
            .UseSqlServer(db.ConnectionString, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail"))
            .Options);

    private async Task<(Guid Id, string File)> SeedAsync(LocalDbFixture db, EmailStatus status, int ageDays, bool withReport = false)
    {
        var id = Guid.NewGuid();
        var relative = $"2026/01/{id:N}/00-doc.pdf";
        WriteFile(relative, TimeSpan.FromDays(ageDays + 1));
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
                    StorageKind = AttachmentStorageKind.Disk,
                    StorageRef = relative,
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
        return (id, relative);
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
