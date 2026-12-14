using System.Globalization;
using System.Text.Json;
using Mail.Api.Emails;
using Mail.Api.Emails.Contracts;
using Mail.Api.Http;
using Mail.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Mail.Api.Controllers;

[ApiController]
[Route("v1/emails")]
[Authorize(Policy = ApiKeyDefaults.SendPolicy)]
public sealed class EmailsController(IEmailService emails, IOptions<LimitsOptions> limits) : ControllerBase
{
    private const string MetadataPrefix = "metadata.";
    private const long Mb = 1024 * 1024;

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> SendJson(
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromBody] SendEmailRequest request,
        CancellationToken ct) =>
        ToResult(await emails.EnqueueAsync(Caller(), idempotencyKey ?? string.Empty, request, [], HttpContext.GetCorrelationId(), ct));

    [HttpPost]
    [Consumes("multipart/form-data")]
    [DisableFormValueBinding]
    public async Task<IActionResult> SendMultipart(
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct)
    {
        // Tope antes de leer el form: MaxAttachmentMB + 2 MB (mismo valor que FormOptions.MultipartBodyLengthLimit).
        var maxBytes = (limits.Value.MaxAttachmentMB + 2) * Mb;
        if (Request.ContentLength > maxBytes)
        {
            throw TooLarge();
        }

        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(ct);
        }
        catch (InvalidDataException)
        {
            // Sin Content-Length (chunked): el límite de FormOptions corta la lectura.
            throw TooLarge();
        }

        var json = form["email"].ToString();
        SendEmailRequest? request = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                request = JsonSerializer.Deserialize<SendEmailRequest>(json, JsonSerializerOptions.Web);
            }
            catch (JsonException)
            {
                request = null;
            }
        }

        if (request is null)
        {
            throw new MailApiException(StatusCodes.Status400BadRequest, ErrorCodes.ValidationFailed, "La parte 'email' falta o no es un JSON válido");
        }

        var files = form.Files
            .Select(f => new IncomingFile(f.FileName, f.ContentType, f.Length, f.OpenReadStream))
            .ToList();
        return ToResult(await emails.EnqueueAsync(Caller(), idempotencyKey ?? string.Empty, request, files, HttpContext.GetCorrelationId(), ct));
    }

    private MailApiException TooLarge() =>
        new(StatusCodes.Status400BadRequest, EmailCodes.AttachmentTooLarge,
            string.Create(CultureInfo.InvariantCulture, $"Los adjuntos superan el máximo de {limits.Value.MaxAttachmentMB} MB"));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<EmailStatusResponse>> Get(Guid id, CancellationToken ct) =>
        await emails.GetAsync(Caller(), id, ct) is { } email ? email : NotFound();

    [HttpGet]
    public async Task<ActionResult<EmailSearchResponse>> Search([FromQuery] EmailSearchQuery query, CancellationToken ct)
    {
        var filters = new Dictionary<string, string>();
        foreach (var (name, value) in Request.Query)
        {
            if (name.StartsWith(MetadataPrefix, StringComparison.OrdinalIgnoreCase))
            {
                filters[name[MetadataPrefix.Length..]] = value.ToString();
            }
        }

        return await emails.SearchAsync(Caller(), query, filters, ct);
    }

    [HttpPost("{id:guid}/retry")]
    public async Task<ActionResult<EmailStatusResponse>> Retry(Guid id, CancellationToken ct) =>
        await emails.RetryAsync(Caller(), id, ct) is { } email ? email : NotFound();

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<EmailStatusResponse>> Cancel(Guid id, CancellationToken ct) =>
        await emails.CancelAsync(Caller(), id, ct) is { } email ? email : NotFound();

    private EmailCaller Caller() => new(
        int.Parse(User.FindFirst(ApiKeyDefaults.ApiClientIdClaim)!.Value, CultureInfo.InvariantCulture),
        User.FindFirst(ApiKeyDefaults.SourceAppClaim)!.Value,
        User.HasClaim(ApiKeyDefaults.PermissionClaim, "admin"));

    private IActionResult ToResult(EnqueueResult result) =>
        result.Created
            ? Accepted($"/v1/emails/{result.Id}", new EmailAcceptedResponse(result.Id, "Queued"))
            : Ok(result.Existing);
}
