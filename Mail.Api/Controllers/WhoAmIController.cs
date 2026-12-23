using Mail.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mail.Api.Controllers;

[ApiController]
[Route("v1/whoami")]
[Authorize(Policy = ApiKeyDefaults.SendPolicy)]
public sealed class WhoAmIController : ControllerBase
{
    [HttpGet]
    public ActionResult<WhoAmIResponse> Get()
    {
        var sourceApp = User.FindFirst(ApiKeyDefaults.SourceAppClaim)?.Value ?? string.Empty;
        var permissions = User.FindAll(ApiKeyDefaults.PermissionClaim).Select(c => c.Value).ToList();
        return new WhoAmIResponse(sourceApp, permissions);
    }
}

public sealed record WhoAmIResponse(string SourceApp, IReadOnlyList<string> Permissions);
