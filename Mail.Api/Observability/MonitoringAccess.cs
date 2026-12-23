using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Mail.Api.Observability;

internal sealed class MonitoringAccessMiddleware
{
    private static readonly Action<ILogger, string, Exception?> LogDenied = LoggerMessage.Define<string>(
        LogLevel.Debug, new EventId(1, nameof(LogDenied)), "Monitoreo denegado para la IP {RemoteIp}");

    private readonly RequestDelegate next;
    private readonly ILogger<MonitoringAccessMiddleware> logger;
    private readonly List<IPNetwork> networks = [];
    private readonly bool open;

    public MonitoringAccessMiddleware(RequestDelegate next, IOptions<MonitoringOptions> options, IHostEnvironment environment, ILogger<MonitoringAccessMiddleware> logger)
    {
        this.next = next;
        this.logger = logger;
        // Lista vacía: abierto solo en Development; en otro ambiente únicamente responde al loopback.
        open = options.Value.AllowedNetworks.Count == 0 && environment.IsDevelopment();
        foreach (var entry in options.Value.AllowedNetworks)
        {
            networks.Add(Parse(entry));
        }
    }

    public Task InvokeAsync(HttpContext context)
    {
        if (open || !IsProtected(context.Request.Path) || IsAllowed(context.Connection.RemoteIpAddress))
        {
            return next(context);
        }

        LogDenied(logger, context.Connection.RemoteIpAddress?.ToString() ?? "(sin IP)", null);
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    private static bool IsProtected(PathString path) =>
        path.StartsWithSegments("/health/ready", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/metrics", StringComparison.OrdinalIgnoreCase);

    private static IPNetwork Parse(string entry)
    {
        if (entry.Contains('/', StringComparison.Ordinal))
        {
            if (IPNetwork.TryParse(entry, out var network))
            {
                return network;
            }
        }
        else if (IPAddress.TryParse(entry, out var address))
        {
            return new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
        }

        throw new InvalidOperationException($"Monitoring:AllowedNetworks tiene un valor inválido: '{entry}'");
    }

    private bool IsAllowed(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return IPAddress.IsLoopback(address) || networks.Exists(n => n.Contains(address));
    }
}
