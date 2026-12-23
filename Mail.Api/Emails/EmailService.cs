using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mail.Api.Data;
using Mail.Api.Domain;
using Mail.Api.Emails.Contracts;
using Mail.Api.Http;
using Mail.Api.Observability;
using Mail.Api.Storage;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Mail.Api.Emails;

public sealed partial class EmailService(
    MailDbContext db,
    IOptions<LimitsOptions> limits,
    IOptions<FileServiceOptions> fileServiceOptions,
    IFileServiceClient fileService,
    TimeProvider timeProvider,
    MailMetrics metrics,
    ILogger<EmailService> logger) : IEmailService
{
    private const int MaxSubjectLength = 400;
    private const int MaxSignatureLength = 200;
    private const int MaxMetadataLength = 4000;
    private const int MaxFileNameLength = 260;
    private const int MaxMetadataFilters = 5;
    private const int MaxAddressLength = 320;
    private const string SensitiveSubject = "(confidencial)";

    [GeneratedRegex("^[A-Za-z0-9_]{1,50}$")]
    private static partial Regex MetadataKey();

    public static bool IsValidMetadataKey(string key) => MetadataKey().IsMatch(key);

    public async Task<EnqueueResult> EnqueueAsync(EmailCaller caller, string idempotencyKey, SendEmailRequest request,
        string? correlationId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw Bad(EmailCodes.IdempotencyKeyRequired, "Falta el header Idempotency-Key");
        }

        if (idempotencyKey.Length > limits.Value.MaxIdempotencyKeyLength)
        {
            throw Bad(ErrorCodes.ValidationFailed, "Idempotency-Key demasiado larga");
        }

        var existing = await FindExistingAsync(caller, idempotencyKey, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return new EnqueueResult(false, existing.Id, existing);
        }

        var template = await FindTemplateAsync(request.Template, ct).ConfigureAwait(false);

        var recipients = RecipientMerger.Merge(request.To, request.Cc, request.Bcc, template?.DefaultTo, template?.DefaultCc, template?.DefaultBcc);
        if (!recipients.AnyInput)
        {
            throw Bad(EmailCodes.NoRecipients, "El correo no tiene destinatarios");
        }

        if (recipients.Valid.Count == 0)
        {
            throw Bad(EmailCodes.NoValidRecipients, "Ningún destinatario es válido", new Dictionary<string, object?> { ["invalidAddresses"] = recipients.Invalid });
        }

        var subject = !string.IsNullOrEmpty(template?.Subject) ? template.Subject : request.Subject;
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw Bad(EmailCodes.SubjectRequired, "El correo no tiene asunto");
        }

        if (template is not null)
        {
            subject = TemplateRenderer.Render(subject, request.Template?.Data, htmlEncode: false);
        }

        if (subject.Length > MaxSubjectLength)
        {
            throw Bad(ErrorCodes.ValidationFailed, "El asunto supera 400 caracteres");
        }

        // Asunto final (también el renderizado de plantilla, sin codificar): sin saltos de línea, para que no
        // se puedan inyectar headers al armar el mensaje SMTP.
        if (subject.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            throw Bad(ErrorCodes.ValidationFailed, "El asunto no puede contener saltos de línea");
        }

        string body;
        if (!string.IsNullOrEmpty(request.Body?.Html))
        {
            body = request.Body.Html;
        }
        else if (template is not null && !string.IsNullOrEmpty(template.Html))
        {
            body = TemplateRenderer.Render(template.Html, request.Template?.Data);
        }
        else
        {
            throw Bad(EmailCodes.BodyRequired, "El correo no tiene cuerpo");
        }

        var priority = ParsePriority(request.Priority);
        var layout = ParseLayout(request.Layout);
        if (request.Signature is { Length: > MaxSignatureLength })
        {
            throw Bad(ErrorCodes.ValidationFailed, "La firma supera 200 caracteres");
        }

        var metadata = SerializeMetadata(request.Metadata);
        var attachments = await PrepareAttachmentsAsync(caller, idempotencyKey, request.Attachments, correlationId, ct).ConfigureAwait(false);

        try
        {
            var message = new EmailMessage
            {
                SourceApp = caller.SourceApp,
                ApiClientId = caller.ApiClientId,
                IdempotencyKey = idempotencyKey,
                TemplateId = template?.TemplateId,
                Subject = subject,
                Body = body,
                Layout = layout,
                Signature = request.Signature,
                Sensitive = request.Sensitive,
                Status = EmailStatus.Queued,
                Priority = priority,
                NextAttemptAt = DateTime.UtcNow,
                CorrelationId = correlationId,
                Metadata = metadata,
            };

            foreach (var (address, kind) in recipients.Valid)
            {
                message.Recipients.Add(new EmailRecipient { Address = address, Kind = kind, Status = RecipientStatus.Pending });
            }

            foreach (var invalid in recipients.Invalid)
            {
                message.Recipients.Add(new EmailRecipient
                {
                    Address = invalid.Length > MaxAddressLength ? invalid[..MaxAddressLength] : invalid,
                    Kind = RecipientKind.To,
                    Status = RecipientStatus.Invalid,
                });
            }

            for (var i = 0; i < attachments.Count; i++)
            {
                var item = attachments[i];
                var entity = new EmailAttachment
                {
                    FileName = item.FileName,
                    ContentType = item.ContentType,
                    Inline = item.Inline,
                    ContentId = item.ContentId,
                };

                entity.StorageKind = AttachmentStorageKind.FileService;
                entity.StorageRef = item.FileId!.Value.ToString("D");
                entity.SizeBytes = item.Access!.Size;
                entity.Sha256 = item.Access.Sha256;
                entity.ExpiresAt = item.ExpiresAt;

                message.Attachments.Add(entity);
            }

            db.EmailMessages.Add(message);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            LogEnqueued(logger, message.EmailId, caller.SourceApp);
            metrics.Enqueued(caller.SourceApp);
            return new EnqueueResult(true, message.EmailId, null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            db.ChangeTracker.Clear();
            var race = await FindExistingAsync(caller, idempotencyKey, ct).ConfigureAwait(false);
            if (race is null)
            {
                throw;
            }

            return new EnqueueResult(false, race.Id, race);
        }
    }

    public Task<EmailStatusResponse?> GetAsync(EmailCaller caller, Guid id, CancellationToken ct) =>
        LoadStatusAsync(Visible(caller).Where(e => e.EmailId == id), ct);

    public async Task<EmailSearchResponse> SearchAsync(EmailCaller caller, EmailSearchQuery query,
        IReadOnlyDictionary<string, string> metadataFilters, CancellationToken ct)
    {
        if (query.PageSize is < 1 or > 100)
        {
            throw Bad(ErrorCodes.ValidationFailed, "pageSize debe estar entre 1 y 100");
        }

        if (query.Page < 1)
        {
            throw Bad(ErrorCodes.ValidationFailed, "page debe ser mayor o igual a 1");
        }

        EmailStatus? status = null;
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var name = Enum.GetNames<EmailStatus>().FirstOrDefault(n => string.Equals(n, query.Status, StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                throw Bad(ErrorCodes.ValidationFailed, "status no es válido");
            }

            status = Enum.Parse<EmailStatus>(name);
        }

        if (metadataFilters.Count > MaxMetadataFilters || metadataFilters.Keys.Any(k => !IsValidMetadataKey(k)))
        {
            throw Bad(ErrorCodes.ValidationFailed, "Filtros metadata no válidos (máximo 5, clave [A-Za-z0-9_]{1,50})");
        }

        if (!caller.IsAdmin && query.SourceApp is not null
            && !string.Equals(query.SourceApp, caller.SourceApp, StringComparison.OrdinalIgnoreCase))
        {
            throw new MailApiException(StatusCodes.Status403Forbidden, ErrorCodes.AuthForbidden, "La API key no puede consultar otra SourceApp");
        }

        var from = ToUtc(query.From) ?? DateTime.UtcNow.AddDays(-30);
        var to = ToUtc(query.To);

        var q = Visible(caller).Where(e => e.CreatedAt >= from);
        if (to is not null)
        {
            q = q.Where(e => e.CreatedAt < to);
        }

        if (caller.IsAdmin && !string.IsNullOrWhiteSpace(query.SourceApp))
        {
            var sourceApp = query.SourceApp;
            q = q.Where(e => e.SourceApp == sourceApp);
        }

        if (status is not null)
        {
            var wanted = status.Value;
            q = q.Where(e => e.Status == wanted);
        }

        foreach (var (key, value) in metadataFilters)
        {
            var path = "$." + key;
            var expected = value;
            q = q.Where(e => MailDbContext.JsonValue(e.Metadata, path) == expected);
        }

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q
            .OrderByDescending(e => e.CreatedAt).ThenBy(e => e.EmailId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(e => new { e.EmailId, e.Status, e.SourceApp, e.Subject, e.Sensitive, e.CreatedAt, e.SentAt, e.Metadata })
            .ToListAsync(ct).ConfigureAwait(false);

        var items = rows.Select(r => new EmailSummary(
            r.EmailId,
            r.Status.ToString(),
            r.SourceApp,
            r.Sensitive ? SensitiveSubject : r.Subject,
            Utc(r.CreatedAt),
            r.SentAt is null ? null : Utc(r.SentAt.Value),
            r.Metadata is null ? null : JsonDocument.Parse(r.Metadata).RootElement.Clone())).ToList();

        return new EmailSearchResponse(items, query.Page, query.PageSize, total);
    }

    public async Task<EmailStatusResponse?> RetryAsync(EmailCaller caller, Guid id, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var rows = await Visible(caller)
            .Where(e => e.EmailId == id && e.Status == EmailStatus.Failed && e.Body != null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, EmailStatus.Queued)
                .SetProperty(e => e.Attempts, 0)
                .SetProperty(e => e.NextAttemptAt, now)
                .SetProperty(e => e.LastErrorCode, (string?)null)
                .SetProperty(e => e.LastErrorMessage, (string?)null), ct).ConfigureAwait(false);

        if (rows == 0
            && await Visible(caller).AnyAsync(e => e.EmailId == id && e.Status == EmailStatus.Failed && e.Body == null, ct).ConfigureAwait(false))
        {
            throw new MailApiException(StatusCodes.Status409Conflict, ErrorCodes.EmailPurged, "El contenido del correo ya se borró por retención");
        }

        return await AfterTransitionAsync(caller, id, rows, ct).ConfigureAwait(false);
    }

    public async Task<EmailStatusResponse?> CancelAsync(EmailCaller caller, Guid id, CancellationToken ct)
    {
        var rows = await Visible(caller)
            .Where(e => e.EmailId == id && e.Status == EmailStatus.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, EmailStatus.Cancelled), ct).ConfigureAwait(false);

        return await AfterTransitionAsync(caller, id, rows, ct).ConfigureAwait(false);
    }

    private async Task<EmailStatusResponse?> AfterTransitionAsync(EmailCaller caller, Guid id, int rows, CancellationToken ct)
    {
        if (rows == 0)
        {
            var current = await Visible(caller).Where(e => e.EmailId == id).Select(e => new { e.Status }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (current is null)
            {
                return null;
            }

            throw new MailApiException(
                StatusCodes.Status409Conflict,
                ErrorCodes.InvalidState,
                "El correo no está en un estado que permita esta operación",
                new Dictionary<string, object?> { ["status"] = current.Status.ToString() });
        }

        return await GetAsync(caller, id, ct).ConfigureAwait(false);
    }

    private IQueryable<EmailMessage> Visible(EmailCaller caller) =>
        caller.IsAdmin ? db.EmailMessages.AsNoTracking() : db.EmailMessages.AsNoTracking().Where(e => e.SourceApp == caller.SourceApp);

    private Task<EmailStatusResponse?> FindExistingAsync(EmailCaller caller, string key, CancellationToken ct) =>
        LoadStatusAsync(db.EmailMessages.AsNoTracking().Where(e => e.SourceApp == caller.SourceApp && e.IdempotencyKey == key), ct);

    private static async Task<EmailStatusResponse?> LoadStatusAsync(IQueryable<EmailMessage> query, CancellationToken ct)
    {
        var row = await query.Select(e => new
        {
            e.EmailId,
            e.Status,
            e.SourceApp,
            e.CreatedAt,
            e.SentAt,
            e.Attempts,
            e.LastErrorCode,
            e.LastErrorMessage,
            e.TestModeActive,
            Recipients = e.Recipients.Select(r => new { r.Address, r.Status }).ToList(),
        }).FirstOrDefaultAsync(ct).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        List<string> Of(RecipientStatus status) => row.Recipients.Where(r => r.Status == status).Select(r => r.Address).ToList();

        return new EmailStatusResponse(
            row.EmailId,
            row.Status.ToString(),
            row.SourceApp,
            Utc(row.CreatedAt),
            row.SentAt is null ? null : Utc(row.SentAt.Value),
            row.Attempts,
            Of(RecipientStatus.Sent),
            Of(RecipientStatus.Invalid),
            Of(RecipientStatus.Rejected),
            row.LastErrorCode is null ? null : new EmailLastError(row.LastErrorCode, row.LastErrorMessage),
            new EmailTestMode(row.TestModeActive));
    }

    private async Task<EmailTemplate?> FindTemplateAsync(EmailTemplateRequest? request, CancellationToken ct)
    {
        if (request is null)
        {
            return null;
        }

        if (request.Key is not null && request.LegacyId is not null)
        {
            throw Bad(ErrorCodes.ValidationFailed, "template.key y template.legacyId no pueden venir juntos");
        }

        if (request.Key is null && request.LegacyId is null)
        {
            throw Bad(ErrorCodes.ValidationFailed, "template requiere key o legacyId");
        }

        var templates = db.EmailTemplates.AsNoTracking().Where(t => t.Active);
        var template = request.Key is not null
            ? await templates.FirstOrDefaultAsync(t => t.Key == request.Key, ct).ConfigureAwait(false)
            : await templates.FirstOrDefaultAsync(t => t.LegacyTemplateId == request.LegacyId, ct).ConfigureAwait(false);

        return template ?? throw Bad(EmailCodes.TemplateNotFound, "La plantilla no existe o está inactiva");
    }

    private static EmailPriority ParsePriority(string? value) => value?.ToLowerInvariant() switch
    {
        null or "normal" => EmailPriority.Normal,
        "high" => EmailPriority.High,
        "low" => EmailPriority.Low,
        _ => throw Bad(ErrorCodes.ValidationFailed, "priority debe ser high, normal o low"),
    };

    private static EmailLayout ParseLayout(string? value) => value?.ToLowerInvariant() switch
    {
        null or "corporativo" => EmailLayout.Corporativo,
        "ninguno" => EmailLayout.Ninguno,
        _ => throw Bad(ErrorCodes.ValidationFailed, "layout debe ser corporativo o ninguno"),
    };

    private static string? SerializeMetadata(Dictionary<string, JsonElement>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
        {
            return null;
        }

        foreach (var (key, value) in metadata)
        {
            if (!IsValidMetadataKey(key)
                || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
            {
                throw Bad(ErrorCodes.ValidationFailed, "metadata debe ser un objeto plano con claves [A-Za-z0-9_]{1,50} y valores string, número o bool");
            }
        }

        var json = JsonSerializer.Serialize(metadata);
        if (json.Length > MaxMetadataLength)
        {
            throw Bad(ErrorCodes.ValidationFailed, "metadata supera 4000 caracteres");
        }

        return json;
    }

    private async Task<List<PreparedAttachment>> PrepareAttachmentsAsync(
        EmailCaller caller, string idempotencyKey, IReadOnlyList<EmailAttachmentRequest>? requested, string? correlationId, CancellationToken ct)
    {
        var result = new List<PreparedAttachment>();
        var items = requested ?? [];
        var maxBytes = (long)limits.Value.MaxAttachmentMB * 1024 * 1024;
        var maxUploadBytes = (long)fileServiceOptions.Value.MaxUploadMB * 1024 * 1024;
        long total = 0;

        foreach (var item in items)
        {
            var hasBase64 = !string.IsNullOrEmpty(item.ContentBase64);
            if (hasBase64 == (item.FileId is not null))
            {
                throw Bad(EmailCodes.AttachmentInvalid, "Cada adjunto debe tener exactamente una fuente de contenido: fileId o contentBase64");
            }

            var name = item.FileName;
            if (hasBase64 && string.IsNullOrWhiteSpace(name))
            {
                throw Bad(EmailCodes.AttachmentInvalid, "Adjunto con nombre de archivo vacío");
            }

            if (name is { Length: > MaxFileNameLength })
            {
                throw Bad(EmailCodes.AttachmentInvalid, "Adjunto con nombre de archivo demasiado largo");
            }

            if (item.Inline && string.IsNullOrWhiteSpace(item.ContentId))
            {
                throw Bad(EmailCodes.AttachmentInvalid, "Un adjunto inline requiere contentId");
            }

            if (!hasBase64)
            {
                result.Add(new PreparedAttachment(name ?? "", item.ContentType ?? "", item.Inline, item.ContentId, null, item.FileId, null, null, null));
                continue;
            }

            // Antes de decodificar: un adjunto que seguro supera el límite no llega a ocupar memoria.
            if (MinDecodedLength(item.ContentBase64!) > maxUploadBytes)
            {
                throw Bad(EmailCodes.AttachmentTooLarge, $"El adjunto '{name}' supera el tamaño máximo por archivo");
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(item.ContentBase64!);
            }
            catch (FormatException)
            {
                throw Bad(EmailCodes.AttachmentInvalid, $"El adjunto '{name}' no es base64 válido");
            }

            if (bytes.Length > maxUploadBytes)
            {
                throw Bad(EmailCodes.AttachmentTooLarge, $"El adjunto '{name}' supera el tamaño máximo por archivo");
            }

            if (bytes.Length == 0)
            {
                throw Bad(EmailCodes.AttachmentInvalid, $"El adjunto '{name}' está vacío");
            }

            total += bytes.Length;
            EnsureSize(total, maxBytes);
            var contentType = !string.IsNullOrWhiteSpace(item.ContentType) ? item.ContentType : DefaultContentType(name!);
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
            result.Add(new PreparedAttachment(name!, contentType, item.Inline, item.ContentId, bytes, null, null, null, sha256));
        }

        if (result.Any(a => a.FileId is not null))
        {
            await CheckFileIdsAsync(caller, result, total, maxBytes, correlationId, ct).ConfigureAwait(false);
        }

        for (var i = 0; i < result.Count; i++)
        {
            if (result[i].Bytes is not null)
            {
                result[i] = await UploadAsync(caller, idempotencyKey, i, result[i], correlationId, ct).ConfigureAwait(false);
            }
        }

        return result;
    }

    private async Task<PreparedAttachment> UploadAsync(
        EmailCaller caller, string idempotencyKey, int index, PreparedAttachment current, string? correlationId, CancellationToken ct)
    {
        var sha256 = current.LocalSha256!;
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{caller.SourceApp}\n{idempotencyKey}\n{index}\n{sha256}\n{current.FileName}\n{current.ContentType}")));
        var request = new FileUploadRequest(current.FileName, current.ContentType, current.Bytes!, sha256, key, caller.SourceApp, correlationId);

        FileUploadResult uploaded;
        try
        {
            uploaded = await fileService.UploadAsync(request, ct).ConfigureAwait(false);
        }
        catch (FileServiceException ex)
        {
            if (ex.Error == FileServiceError.Rejected)
            {
                LogAttachmentRejected(logger, $"#{index}", caller.SourceApp, $"HTTP {ex.HttpStatus} {ex.Code} {ex.Detail}".TrimEnd());
            }

            throw ex.Error switch
            {
                FileServiceError.TooLarge => Bad(EmailCodes.AttachmentTooLarge, "El adjunto supera el tamaño máximo por archivo"),
                FileServiceError.Rejected => Bad(EmailCodes.AttachmentInvalid, "File Service no aceptó el adjunto"),
                _ => Unavailable(ex),
            };
        }

        if (uploaded.Size != current.Bytes!.Length || !string.Equals(uploaded.Sha256, sha256, StringComparison.Ordinal))
        {
            throw Unavailable(new FileServiceException(
                FileServiceError.Misconfigured, 200, null, "La respuesta de la subida no coincide con el archivo enviado"));
        }

        var access = new FileAccessInfo(true, "available", current.FileName, current.ContentType, uploaded.Size, sha256, uploaded.ExpiresAt, null);
        return current with { FileId = uploaded.FileId, Access = access, ExpiresAt = uploaded.ExpiresAt?.UtcDateTime };
    }

    private async Task CheckFileIdsAsync(
        EmailCaller caller, List<PreparedAttachment> result, long total, long maxBytes, string? correlationId, CancellationToken ct)
    {
        if (!SourceAppPattern().IsMatch(caller.SourceApp))
        {
            throw Bad(EmailCodes.AttachmentForbidden, "La aplicación de origen no puede referenciar archivos de File Service");
        }

        var limit = timeProvider.GetUtcNow() + TimeSpan.FromTicks(RetryPolicy.Delays.Sum(d => d.Ticks)) + fileServiceOptions.Value.RetryWindowMargin;
        var accessByFile = new Dictionary<Guid, FileAccessInfo>();
        for (var i = 0; i < result.Count; i++)
        {
            var current = result[i];
            if (current.FileId is not { } fileId)
            {
                continue;
            }

            if (!accessByFile.TryGetValue(fileId, out var access))
            {
                access = await CheckAccessAsync(fileId, caller.SourceApp, limit, correlationId, ct).ConfigureAwait(false);
                accessByFile[fileId] = access;
            }

            var name = !string.IsNullOrWhiteSpace(current.FileName) ? current.FileName : access.FileName;
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaxFileNameLength)
            {
                throw Bad(EmailCodes.AttachmentInvalid, "Adjunto con nombre de archivo vacío o demasiado largo");
            }

            var contentType = !string.IsNullOrWhiteSpace(current.ContentType) ? current.ContentType
                : !string.IsNullOrWhiteSpace(access.ContentType) ? access.ContentType : DefaultContentType(name);
            DateTimeOffset? expires = (access.ExpiresAt, access.CallerExpiresAt) switch
            {
                (null, var other) => other,
                (var own, null) => own,
                var (own, other) => own < other ? own : other,
            };

            total += access.Size;
            EnsureSize(total, maxBytes);
            result[i] = current with { FileName = name, ContentType = contentType, Access = access, ExpiresAt = expires?.UtcDateTime };
        }
    }

    private async Task<FileAccessInfo> CheckAccessAsync(Guid fileId, string app, DateTimeOffset limit, string? correlationId, CancellationToken ct)
    {
        FileAccessInfo access;
        try
        {
            access = await fileService.CheckAccessAsync(fileId, app, correlationId, ct).ConfigureAwait(false);
        }
        catch (FileServiceException ex)
        {
            if (ex.Error is FileServiceError.NotFound or FileServiceError.Forbidden or FileServiceError.InvalidRequest or FileServiceError.Expired)
            {
                // La respuesta al consumidor es un código fijo: el motivo que dio File Service solo queda en el log.
                LogAttachmentRejected(logger, fileId.ToString("D"), app, $"HTTP {ex.HttpStatus} {ex.Code}");
            }

            throw ex.Error switch
            {
                FileServiceError.NotFound => Bad(EmailCodes.AttachmentNotFound, "El adjunto no existe en File Service"),
                FileServiceError.Forbidden or FileServiceError.InvalidRequest => Bad(EmailCodes.AttachmentForbidden, "File Service no permite el acceso al adjunto"),
                FileServiceError.Expired => Bad(EmailCodes.AttachmentExpired, "El adjunto venció"),
                _ => Unavailable(ex),
            };
        }

        if (!access.Allowed || access.Status != "available")
        {
            LogAttachmentRejected(logger, fileId.ToString("D"), app, $"allowed={access.Allowed} status={access.Status}");
        }

        if (!access.Allowed)
        {
            throw Bad(EmailCodes.AttachmentForbidden, "File Service no permite el acceso al adjunto");
        }

        if (access.Status is "expired" or "deleted")
        {
            throw Bad(EmailCodes.AttachmentExpired, "El adjunto venció");
        }

        if (access.Status != "available")
        {
            throw Bad(EmailCodes.AttachmentNotFound, "El adjunto no existe en File Service");
        }

        if (access.Size <= 0 || string.IsNullOrEmpty(access.Sha256))
        {
            throw Unavailable(new FileServiceException(FileServiceError.Unavailable, 200, null, "File Service respondió un archivo disponible sin tamaño o sha256"));
        }

        if (access.ExpiresAt < limit || access.CallerExpiresAt < limit)
        {
            throw Bad(EmailCodes.AttachmentExpiresTooSoon, "El adjunto vence antes de terminar la ventana de reintentos de envío");
        }

        return access;
    }

    private MailApiException Unavailable(FileServiceException ex)
    {
        if (ex.Error == FileServiceError.Misconfigured)
        {
            LogFileServiceMisconfigured(logger, ex);
        }
        else
        {
            LogFileServiceUnavailable(logger, ex);
        }

        return new MailApiException(
            StatusCodes.Status503ServiceUnavailable, EmailCodes.FileServiceUnavailable,
            "File Service no está disponible, reintente más tarde", null, TimeSpan.FromSeconds(30));
    }

    [GeneratedRegex("^[a-z0-9-]{3,40}$")]
    private static partial Regex SourceAppPattern();

    [LoggerMessage(Level = LogLevel.Warning, Message = "File Service rechazó el adjunto {Attachment} para la app {SourceApp}: {Reason}")]
    private static partial void LogAttachmentRejected(ILogger logger, string attachment, string sourceApp, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "File Service mal configurado en mail-services al validar o subir un adjunto")]
    private static partial void LogFileServiceMisconfigured(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "File Service no disponible al validar o subir un adjunto")]
    private static partial void LogFileServiceUnavailable(ILogger logger, Exception ex);

    /// Cota inferior del tamaño decodificado: cuenta solo caracteres que no son espacio (Convert.FromBase64String
    /// ignora los espacios y saltos de línea) y descuenta el relleno máximo (2 bytes).
    private static long MinDecodedLength(string base64)
    {
        long significant = 0;
        foreach (var c in base64)
        {
            if (!char.IsWhiteSpace(c))
            {
                significant++;
            }
        }

        return (significant * 3 / 4) - 2;
    }

    private static void EnsureSize(long total, long maxBytes)
    {
        if (total > maxBytes)
        {
            throw Bad(EmailCodes.AttachmentTooLarge, "Los adjuntos superan el tamaño máximo permitido");
        }
    }

    private static readonly Dictionary<string, string> ContentTypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".xls"] = "application/vnd.ms-excel",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".doc"] = "application/msword",
        [".rtf"] = "application/rtf",
        [".zip"] = "application/zip",
        [".xml"] = "application/xml",
        [".json"] = "application/json",
    };

    private static string DefaultContentType(string fileName) =>
        ContentTypesByExtension.GetValueOrDefault(Path.GetExtension(fileName), "application/octet-stream");

    private static MailApiException Bad(string code, string title, IReadOnlyDictionary<string, object?>? extensions = null) =>
        new(StatusCodes.Status400BadRequest, code, title, extensions);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? ToUtc(DateTime? value) => value is null
        ? null
        : value.Value.Kind == DateTimeKind.Unspecified ? Utc(value.Value) : value.Value.ToUniversalTime();

    [LoggerMessage(Level = LogLevel.Information, Message = "Correo encolado {EmailId} de {SourceApp}")]
    private static partial void LogEnqueued(ILogger logger, Guid emailId, string sourceApp);

    private sealed record PreparedAttachment(
        string FileName, string ContentType, bool Inline, string? ContentId, byte[]? Bytes, Guid? FileId, FileAccessInfo? Access, DateTime? ExpiresAt = null, string? LocalSha256 = null);
}
