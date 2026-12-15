using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace Mail.Api.Http;

public sealed class ReverseProxyOptions
{
    public IList<string> KnownProxies { get; } = new List<string>();
    public IList<string> KnownNetworks { get; } = new List<string>();
}

public static class ReverseProxySetup
{
    public static IServiceCollection AddMailReverseProxy(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ReverseProxyOptions>(configuration.GetSection("ReverseProxy"));
        services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<ReverseProxyOptions>>((forwarded, source) =>
        {
            var proxy = source.Value;
            if (proxy.KnownProxies.Count == 0 && proxy.KnownNetworks.Count == 0)
            {
                return;
            }

            forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            forwarded.ForwardLimit = 1;
            forwarded.KnownProxies.Clear();
            forwarded.KnownIPNetworks.Clear();
            foreach (var value in proxy.KnownProxies)
            {
                forwarded.KnownProxies.Add(IPAddress.TryParse(value, out var ip)
                    ? ip
                    : throw new InvalidOperationException($"ReverseProxy:KnownProxies tiene un valor inválido: '{value}'"));
            }

            foreach (var value in proxy.KnownNetworks)
            {
                if (!System.Net.IPNetwork.TryParse(value, out var network))
                {
                    throw new InvalidOperationException($"ReverseProxy:KnownNetworks tiene un valor inválido: '{value}'");
                }

                var minPrefix = network.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 16 : 48;
                if (network.PrefixLength < minPrefix)
                {
                    throw new InvalidOperationException($"ReverseProxy:KnownNetworks tiene una red demasiado amplia (prefijo mínimo /{minPrefix}): '{value}'");
                }

                forwarded.KnownIPNetworks.Add(network);
            }
        });
        return services;
    }

    public static WebApplication UseMailReverseProxy(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<ReverseProxyOptions>>().Value;
        if (options.KnownProxies.Count > 0 || options.KnownNetworks.Count > 0)
        {
            app.UseForwardedHeaders();
        }

        return app;
    }
}
