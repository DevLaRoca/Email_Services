using Mail.Api.Data;
using System.Diagnostics.Metrics;
using Mail.Api.Domain;
using Mail.Api.Observability;
using Mail.Api.Sending;
using Mail.Api.Storage;
using Mail.Test.Db;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using SmtpSendResult = Mail.Api.Sending.SmtpSendResult;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Mail.Test.Sending;

[Collection("db")]
public sealed class EmailDispatcherTests(LocalDbFixture db) : IDisposable
{
    private const string Skip = "LocalDB no disponible";
    private readonly Mail.Test.Storage.FakeFileServiceClient fileService = new();
    private readonly Mail.Test.Storage.FakeMeterFactory meters = new();
    private readonly FakeTime time = new(DateTime.UtcNow);

    public void Dispose()
    {
        meters.Dispose();
    }

    [Fact]
    public async Task Queued_SeEnvia_ConRemitenteDelApiClient()
    {
        Assert.SkipUnless(db.Available, Skip);
        await db.ExecuteAsync("UPDATE mail.ApiClient SET FromAddress = 'portal@dominio.com', FromName = 'Portal' WHERE ApiClientId = 4");
        var id = await SeedAsync(apiClientId: 4);
        var sender = new FakeSmtpSender();

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Sent, email.Status);
        Assert.NotNull(email.SentAt);
        Assert.Equal("portal@dominio.com", email.FromAddress);
        Assert.Equal("portal@dominio.com", Assert.Single(sender.Sent).From);
        Assert.All(email.Recipients, r => Assert.Equal(RecipientStatus.Sent, r.Status));
        Assert.Equal(AttemptResult.Sent, Assert.Single(email.AttemptsLog).Result);
        Assert.Null(email.LastErrorCode);
    }

    [Fact]
    public async Task Metricas_SentIncrementaMailSent_YTransitorioNoIncrementaMailFailed()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new TestMeterFactory();
        using var metrics = new MailMetrics(factory);
        using var probe = new CounterProbe(factory);

        await ProcessAsync(await SeedAsync(), new FakeSmtpSender(), metrics: metrics);
        await ProcessAsync(await SeedAsync(attempts: 1), new FakeSmtpSender().EnqueueThrow(new TimeoutException("lento")), metrics: metrics);

        Assert.Equal(1, probe.Total("mail_sent"));
        Assert.Equal("tareas-programadas", Assert.Single(probe.Measurements, m => m.Name == "mail_sent").Tags["sourceApp"]);
        Assert.Equal(0, probe.Total("mail_failed"));
    }

    [Fact]
    public async Task Metricas_FalloPermanenteIncrementaMailFailedConCodigo()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new TestMeterFactory();
        using var metrics = new MailMetrics(factory);
        using var probe = new CounterProbe(factory);

        await ProcessAsync(await SeedAsync(attempts: 6), new FakeSmtpSender().EnqueueThrow(new IOException("cae")), metrics: metrics);

        var failed = Assert.Single(probe.Measurements, m => m.Name == "mail_failed");
        Assert.Equal(SendCodes.Connection, failed.Tags["errorCode"]);
        Assert.Equal("tareas-programadas", failed.Tags["sourceApp"]);
        Assert.Equal(0, probe.Total("mail_sent"));
    }

    [Fact]
    public async Task SinRemitenteEnApiClient_UsaElDeSmtp()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync();
        var sender = new FakeSmtpSender();

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Sent, email.Status);
        Assert.Equal("noreply@dominio.com", email.FromAddress);
        Assert.Equal("noreply@dominio.com", Assert.Single(sender.Sent).From);
    }

    [Fact]
    public async Task DestinatarioRechazado_QuedaPartiallySent()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync();
        var sender = new FakeSmtpSender().Enqueue(new SmtpSendResult([new RejectedRecipient("b@dominio.com", 550, "no existe")], "250 OK"));

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.PartiallySent, email.Status);
        Assert.Equal(SendCodes.Rejected, email.LastErrorCode);
        Assert.Equal(RecipientStatus.Rejected, email.Recipients.Single(r => r.Address == "b@dominio.com").Status);
        Assert.Equal(RecipientStatus.Sent, email.Recipients.Single(r => r.Address == "a@dominio.com").Status);
        Assert.Equal(AttemptResult.PartiallySent, Assert.Single(email.AttemptsLog).Result);
    }

    [Fact]
    public async Task TransitorioEnIntento1_VuelveAQueuedConDemora()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync(attempts: 1);
        var sender = new FakeSmtpSender().EnqueueThrow(new TimeoutException("lento"));

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Queued, email.Status);
        // La columna es datetime2(3): se compara con tolerancia de milisegundos.
        Assert.Equal(time.GetUtcNow().UtcDateTime.AddMinutes(1), email.NextAttemptAt, TimeSpan.FromMilliseconds(2));
        Assert.Equal(SendCodes.Timeout, email.LastErrorCode);
        Assert.Equal(AttemptResult.TransientError, Assert.Single(email.AttemptsLog).Result);
    }

    [Fact]
    public async Task TransitorioEnIntento6_QuedaFailed()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync(attempts: 6);
        var sender = new FakeSmtpSender().EnqueueThrow(new IOException("cae"));

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Failed, email.Status);
        Assert.Null(email.SendingStartedAt);
        Assert.Equal(SendCodes.Connection, email.LastErrorCode);
        Assert.Equal(AttemptResult.PermanentError, Assert.Single(email.AttemptsLog).Result);
    }

    [Fact]
    public async Task ErrorNoClasificado_FallaDeInmediato()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync(attempts: 1);
        var sender = new FakeSmtpSender().EnqueueThrow(new InvalidOperationException("raro"));

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Failed, email.Status);
        Assert.Null(email.SendingStartedAt);
        Assert.Equal(SendCodes.Error, email.LastErrorCode);
    }

    [Fact]
    public async Task Autenticacion_FallaConMensajePublico()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync(attempts: 1);
        var sender = new FakeSmtpSender().EnqueueThrow(new AuthenticationException("clave de smtp.interno incorrecta"));

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Failed, email.Status);
        Assert.Null(email.SendingStartedAt);
        Assert.Equal(SendCodes.Auth, email.LastErrorCode);
        Assert.Equal(SendCodes.PublicMessage(SendCodes.Auth), email.LastErrorMessage);
        Assert.DoesNotContain("smtp.interno", email.LastErrorMessage, StringComparison.Ordinal);
        Assert.Contains("smtp.interno", Assert.Single(email.AttemptsLog).ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sensitive_BorraElCuerpoAlEnviarse()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync(sensitive: true);

        await ProcessAsync(id, new FakeSmtpSender());

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Sent, email.Status);
        Assert.Null(email.Body);
    }

    [Fact]
    public async Task ModoPrueba_RedirigeSinCopiasYMarcaElAsunto()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync();
        var sender = new FakeSmtpSender();

        await ProcessAsync(id, sender, redirectTo: "qa@dominio.com");

        var mail = Assert.Single(sender.Sent);
        Assert.Equal(["qa@dominio.com"], mail.To);
        Assert.Empty(mail.Cc);
        Assert.Empty(mail.Bcc);
        Assert.Equal("[PRUEBA] Asunto", mail.Subject);
        var email = await LoadAsync(id);
        Assert.True(email.TestModeActive);
        Assert.Equal(EmailStatus.Sent, email.Status);
        Assert.All(email.Recipients, r => Assert.Equal("modo prueba: redirigido", r.SmtpStatus));
    }

    private static EmailAttachment FileServiceAttachment(Guid id, byte[] content, string? sha256 = null) => new()
    {
        FileName = "r.pdf",
        ContentType = "application/pdf",
        StorageKind = AttachmentStorageKind.FileService,
        StorageRef = id.ToString("D"),
        Sha256 = sha256 ?? Mail.Test.Storage.FakeFileServiceClient.Sha256Of(content),
    };

    [Fact]
    public async Task AdjuntoFileServiceInexistente_FallaConAttachmentNotFound()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync(customize: e => e.Attachments.Add(FileServiceAttachment(Guid.NewGuid(), [1])));
        var sender = new FakeSmtpSender();

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Failed, email.Status);
        Assert.Null(email.SendingStartedAt);
        Assert.Equal(SendCodes.AttachmentNotFound, email.LastErrorCode);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task AdjuntoFileServiceEncontrado_SeEnvia()
    {
        Assert.SkipUnless(db.Available, Skip);
        byte[] content = [1, 2, 3];
        var fileId = fileService.AddFile(content);
        var id = await SeedAsync(customize: e => e.Attachments.Add(FileServiceAttachment(fileId, content)));
        var sender = new FakeSmtpSender();

        await ProcessAsync(id, sender);

        Assert.Equal(EmailStatus.Sent, (await LoadAsync(id)).Status);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task AdjuntoSubidoDesdeBase64_SeEnviaConElContenidoIntegro()
    {
        Assert.SkipUnless(db.Available, Skip);
        byte[] content = [9, 8, 7, 6];
        var sha256 = Mail.Test.Storage.FakeFileServiceClient.Sha256Of(content);
        var uploaded = await fileService.UploadAsync(
            new FileUploadRequest("r.pdf", "application/pdf", content, sha256, "key-1", "tareas-programadas", null), TestContext.Current.CancellationToken);
        var id = await SeedAsync(customize: e => e.Attachments.Add(FileServiceAttachment(uploaded.FileId, content)));
        var sender = new FakeSmtpSender();

        await ProcessAsync(id, sender);

        Assert.Equal(EmailStatus.Sent, (await LoadAsync(id)).Status);
        Assert.Single(sender.Sent);
        Assert.Equal(uploaded.FileId, Assert.Single(fileService.OpenCalls));
    }

    [Fact]
    public async Task AdjuntoFileServiceCaido_VuelveAQueued()
    {
        Assert.SkipUnless(db.Available, Skip);
        fileService.OpenFailure = new FileServiceException(FileServiceError.Unavailable, 503, null, "caído");
        var id = await SeedAsync(attempts: 1, customize: e => e.Attachments.Add(FileServiceAttachment(Guid.NewGuid(), [1])));
        var sender = new FakeSmtpSender();

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Queued, email.Status);
        Assert.Equal(SendCodes.AttachmentUnavailable, email.LastErrorCode);
        Assert.Equal(time.GetUtcNow().UtcDateTime.AddMinutes(1), email.NextAttemptAt, TimeSpan.FromMilliseconds(2));
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task AdjuntoFileServiceCorrupto_FallaConAttachmentCorrupt_SinLlamarAlSmtp()
    {
        Assert.SkipUnless(db.Available, Skip);
        byte[] content = [1, 2, 3];
        var fileId = fileService.AddFile(content);
        var id = await SeedAsync(customize: e => e.Attachments.Add(FileServiceAttachment(fileId, content, new string('0', 64))));
        var sender = new FakeSmtpSender();

        await ProcessAsync(id, sender);

        var email = await LoadAsync(id);
        Assert.Equal(EmailStatus.Failed, email.Status);
        Assert.Equal(SendCodes.AttachmentCorrupt, email.LastErrorCode);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task RecuperadoPorOtraInstanciaAntesDeEnviar_NoSeEnvia()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync();
        var sender = new FakeSmtpSender();
        await using var cache = NewCache();
        var otherInstance = new RecoverBeforeFirstSave(db.ConnectionString, id);
        await using var context = new MailDbContext(
            new DbContextOptionsBuilder<MailDbContext>()
                .UseSqlServer(db.ConnectionString, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail"))
                .AddInterceptors(otherInstance)
                .Options);

        await NewDispatcher(context, sender).ProcessAsync(id, cache, TestContext.Current.CancellationToken);

        var email = await LoadAsync(id);
        Assert.Empty(sender.Sent);
        Assert.Equal(EmailStatus.Queued, email.Status);
        Assert.Empty(email.AttemptsLog);
    }

    [Fact]
    public async Task ErrorDeBdAlRenovarReclamo_NoMarcaFailed_QuedaSending()
    {
        Assert.SkipUnless(db.Available, Skip);
        var id = await SeedAsync();
        var sender = new FakeSmtpSender();
        await using var cache = NewCache();
        await using var context = new MailDbContext(
            new DbContextOptionsBuilder<MailDbContext>()
                .UseSqlServer(db.ConnectionString, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail"))
                .AddInterceptors(new FailFirstSave())
                .Options);

        await Assert.ThrowsAsync<DbUpdateException>(
            () => NewDispatcher(context, sender).ProcessAsync(id, cache, TestContext.Current.CancellationToken));

        var email = await LoadAsync(id);
        Assert.Empty(sender.Sent);
        Assert.Equal(EmailStatus.Sending, email.Status);
        Assert.Null(email.LastErrorCode);
        Assert.Empty(email.AttemptsLog);
    }

    [Fact]
    public async Task Huerfanos_SoloSeRecuperanLosVencidos()
    {
        Assert.SkipUnless(db.Available, Skip);
        var old = await SeedAsync(sendingStartedAt: time.GetUtcNow().UtcDateTime.AddMinutes(-11));
        var recent = await SeedAsync(sendingStartedAt: time.GetUtcNow().UtcDateTime.AddMinutes(-2));
        await using var context = NewContext();

        var count = await NewDispatcher(context, new FakeSmtpSender()).RecoverOrphansAsync(TestContext.Current.CancellationToken);

        Assert.True(count >= 1);
        Assert.Equal(EmailStatus.Queued, (await LoadAsync(old)).Status);
        Assert.Equal(EmailStatus.Sending, (await LoadAsync(recent)).Status);
    }

    [Fact]
    public async Task ClaimBatch_EnParalelo_NoRepiteIds()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        for (var i = 0; i < 40; i++)
        {
            await SeedAsync(own, status: EmailStatus.Queued, nextAttemptAt: DateTime.UtcNow.AddMinutes(-1));
        }

        await using var first = NewContext(own);
        await using var second = NewContext(own);
        var one = NewDispatcher(first, new FakeSmtpSender(), batchSize: 20);
        var two = NewDispatcher(second, new FakeSmtpSender(), batchSize: 20);
        var results = await Task.WhenAll(
            Task.Run(() => one.ClaimBatchAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken),
            Task.Run(() => two.ClaimBatchAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken));

        Assert.NotEmpty(results[0].Concat(results[1]));
        Assert.Empty(results[0].Intersect(results[1]));
    }

    [Fact]
    public async Task ClaimBatch_PrioridadAltaVaPrimero()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        var normalOld = await SeedAsync(own, status: EmailStatus.Queued, nextAttemptAt: DateTime.UtcNow.AddHours(-1));
        var high = await SeedAsync(own, status: EmailStatus.Queued, priority: EmailPriority.High, nextAttemptAt: DateTime.UtcNow.AddMinutes(-1));
        await using var context = NewContext(own);

        var claimed = await NewDispatcher(context, new FakeSmtpSender(), batchSize: 1).ClaimBatchAsync(TestContext.Current.CancellationToken);

        Assert.Equal(high, Assert.Single(claimed));
        Assert.NotEqual(normalOld, claimed[0]);
    }

    [Fact]
    public async Task ClaimBatch_LimiteGlobal_DescuentaIntentosRecientes()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        await SeedQueuedAsync(own, 10);
        await SeedAttemptsAsync(own, 3, DateTime.UtcNow);
        await using var context = NewContext(own);

        var claimed = await NewDispatcher(context, new FakeSmtpSender(), batchSize: 20, maxPerMinute: 5).ClaimBatchAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, claimed.Count);
    }

    [Fact]
    public async Task ClaimBatch_LimiteGlobal_SendingMasIntentosAgotanElCupo()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        await SeedQueuedAsync(own, 10);
        await SeedAsync(own, status: EmailStatus.Sending);
        await SeedAsync(own, status: EmailStatus.Sending);
        await SeedAttemptsAsync(own, 3, DateTime.UtcNow);
        await using var context = NewContext(own);

        var claimed = await NewDispatcher(context, new FakeSmtpSender(), batchSize: 20, maxPerMinute: 5).ClaimBatchAsync(TestContext.Current.CancellationToken);

        Assert.Empty(claimed);
    }

    [Fact]
    public async Task ClaimBatch_LimiteGlobal_IntentosViejosNoCuentan()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        await SeedQueuedAsync(own, 10);
        await SeedAttemptsAsync(own, 3, DateTime.UtcNow.AddSeconds(-90));
        await using var context = NewContext(own);

        var claimed = await NewDispatcher(context, new FakeSmtpSender(), batchSize: 20, maxPerMinute: 5).ClaimBatchAsync(TestContext.Current.CancellationToken);

        Assert.Equal(5, claimed.Count);
    }

    [Fact]
    public async Task ClaimBatch_LimiteGlobal_DosDispatchersEnParalelo_ReclamanExactamenteElLimite()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        await SeedQueuedAsync(own, 10);
        await using var first = NewContext(own);
        await using var second = NewContext(own);
        var one = NewDispatcher(first, new FakeSmtpSender(), batchSize: 20, maxPerMinute: 5);
        var two = NewDispatcher(second, new FakeSmtpSender(), batchSize: 20, maxPerMinute: 5);

        var results = await Task.WhenAll(
            Task.Run(() => one.ClaimBatchAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken),
            Task.Run(() => two.ClaimBatchAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken));

        var all = results[0].Concat(results[1]).ToList();
        Assert.Equal(5, all.Count);
        Assert.Equal(5, all.Distinct().Count());
    }

    [Fact]
    public async Task ClaimBatch_SinLimite_ReclamaHastaBatchSize()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        await SeedQueuedAsync(own, 10);
        await SeedAttemptsAsync(own, 3, DateTime.UtcNow);
        await using var context = NewContext(own);

        var claimed = await NewDispatcher(context, new FakeSmtpSender(), batchSize: 8, maxPerMinute: 0).ClaimBatchAsync(TestContext.Current.CancellationToken);

        Assert.Equal(8, claimed.Count);
    }

    private async Task SeedQueuedAsync(LocalDbFixture fixture, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await SeedAsync(fixture, status: EmailStatus.Queued, nextAttemptAt: DateTime.UtcNow.AddMinutes(-1));
        }
    }

    private async Task SeedAttemptsAsync(LocalDbFixture fixture, int count, DateTime startedAt)
    {
        var emailId = await SeedAsync(fixture, status: EmailStatus.Sent);
        await using var context = NewContext(fixture);
        for (var i = 0; i < count; i++)
        {
            context.Set<EmailAttempt>().Add(new EmailAttempt { EmailId = emailId, StartedAt = startedAt, Result = AttemptResult.Sent });
        }

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<LocalDbFixture> OwnDbAsync()
    {
        var own = new LocalDbFixture();
        await own.InitializeAsync();
        return own;
    }

    private MailDbContext NewContext(LocalDbFixture? fixture = null) => new(
        new DbContextOptionsBuilder<MailDbContext>()
            .UseSqlServer((fixture ?? db).ConnectionString, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail"))
            .Options);

    private EmailDispatcher NewDispatcher(MailDbContext context, FakeSmtpSender sender, string redirectTo = "", int batchSize = 20, MailMetrics? metrics = null, int maxPerMinute = 0) => new(
        context,
        sender,
        new MimeMessageFactory(Options.Create(new LayoutOptions())),
        new SendThrottle(Options.Create(new SendingOptions { MaxPerMinute = maxPerMinute })),
        Options.Create(new SmtpOptions { FromAddress = "noreply@dominio.com", FromName = "Correo" }),
        Options.Create(new SendingOptions { BatchSize = batchSize, OrphanMinutes = 10, MaxPerMinute = maxPerMinute }),
        Options.Create(new TestModeOptions { RedirectTo = redirectTo }),
        new TestEnvironment(),
        time,
        metrics ?? new MailMetrics(new TestMeterFactory()),
        NullLogger<EmailDispatcher>.Instance);

    private FileServiceBatchCache NewCache() => new(fileService, Options.Create(new FileServiceOptions()), new MailMetrics(meters), NullLogger<FileServiceBatchCache>.Instance);

    private async Task ProcessAsync(Guid id, FakeSmtpSender sender, string redirectTo = "", MailMetrics? metrics = null)
    {
        await using var context = NewContext();
        await using var cache = NewCache();
        await NewDispatcher(context, sender, redirectTo, metrics: metrics).ProcessAsync(id, cache, TestContext.Current.CancellationToken);
    }

    private async Task<EmailMessage> LoadAsync(Guid id)
    {
        await using var context = NewContext();
        return await context.EmailMessages.Include(e => e.Recipients).Include(e => e.AttemptsLog)
            .AsNoTracking().SingleAsync(e => e.EmailId == id, TestContext.Current.CancellationToken);
    }

    private async Task<Guid> SeedAsync(
        LocalDbFixture? fixture = null,
        int apiClientId = 1,
        EmailStatus status = EmailStatus.Sending,
        int attempts = 1,
        bool sensitive = false,
        EmailPriority priority = EmailPriority.Normal,
        DateTime? nextAttemptAt = null,
        DateTime? sendingStartedAt = null,
        Action<EmailMessage>? customize = null)
    {
        var email = new EmailMessage
        {
            EmailId = Guid.NewGuid(),
            SourceApp = apiClientId == 4 ? "portal-clientes" : "tareas-programadas",
            ApiClientId = apiClientId,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            Subject = "Asunto",
            Body = "<p>Hola</p>",
            Sensitive = sensitive,
            Status = status,
            Priority = priority,
            Attempts = attempts,
            NextAttemptAt = nextAttemptAt ?? DateTime.UtcNow.AddMinutes(-1),
            SendingStartedAt = status == EmailStatus.Sending ? sendingStartedAt ?? DateTime.UtcNow : null,
            Recipients =
            [
                new EmailRecipient { Address = "a@dominio.com", Kind = RecipientKind.To },
                new EmailRecipient { Address = "b@dominio.com", Kind = RecipientKind.To },
                new EmailRecipient { Address = "c@dominio.com", Kind = RecipientKind.Cc },
            ],
        };
        customize?.Invoke(email);
        await using var context = NewContext(fixture);
        context.EmailMessages.Add(email);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return email.EmailId;
    }

    /// Simula otra instancia que devuelve el correo a la cola entre la carga y el primer guardado.
    private sealed class RecoverBeforeFirstSave(string connectionString, Guid emailId) : SaveChangesInterceptor
    {
        private bool done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!done)
            {
                done = true;
                await using var other = new MailDbContext(
                    new DbContextOptionsBuilder<MailDbContext>()
                        .UseSqlServer(connectionString, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail"))
                        .Options);
                await other.EmailMessages.Where(e => e.EmailId == emailId).ExecuteUpdateAsync(
                    u => u.SetProperty(e => e.Status, EmailStatus.Queued).SetProperty(e => e.SendingStartedAt, (DateTime?)null),
                    cancellationToken);
            }

            return result;
        }
    }

    /// Simula la BD fallando (sin conflicto de concurrencia) en el primer guardado.
    private sealed class FailFirstSave : SaveChangesInterceptor
    {
        private bool done;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!done)
            {
                done = true;
                throw new DbUpdateException("BD no disponible (simulado)");
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        public List<Meter> Meters { get; } = [];

        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options);
            Meters.Add(meter);
            return meter;
        }

        public void Dispose()
        {
            foreach (var meter in Meters)
            {
                meter.Dispose();
            }
        }
    }

    private sealed class CounterProbe : IDisposable
    {
        private readonly MeterListener listener = new();

        public CounterProbe(TestMeterFactory factory)
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (factory.Meters.Contains(instrument.Meter))
                {
                    l.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
                Measurements.Add((instrument.Name, value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
            listener.Start();
        }

        public List<(string Name, long Value, Dictionary<string, object?> Tags)> Measurements { get; } = [];

        public long Total(string name) => Measurements.Where(m => m.Name == name).Sum(m => m.Value);

        public void Dispose() => listener.Dispose();
    }

    private sealed class FakeTime(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now, TimeSpan.Zero);
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";

        public string ApplicationName { get; set; } = "Mail.Test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
