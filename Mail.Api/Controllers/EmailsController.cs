using System.Globalization;
using Mail.Api.Emails;
using Mail.Api.Emails.Contracts;
using Mail.Api.Http;
using Mail.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mail.Api.Controllers;

[ApiController]
[Route("v1/emails")]
[Authorize(Policy = ApiKeyDefaults.SendPolicy)]
public sealed class EmailsController(IEmailService emails) : ControllerBase
{
    private const string MetadataPrefix = "metadata.";

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> SendJson(
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromBody] SendEmailRequest request,
        CancellationToken ct) =>
        ToResult(await emails.EnqueueAsync(Caller(), idempotencyKey ?? string.Empty, request, HttpContext.GetCorrelationId(), ct));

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
