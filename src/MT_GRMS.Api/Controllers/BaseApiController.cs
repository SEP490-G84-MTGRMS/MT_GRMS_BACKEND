using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using MT_GRMS.Application.Common.Interfaces;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public abstract class BaseApiController : ControllerBase
{
    protected Task TryAuditAsync(AuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        var audit = HttpContext?.RequestServices?.GetService<IAuditLogService>();
        return audit == null ? Task.CompletedTask : audit.TryLogAsync(entry, cancellationToken);
    }
}
