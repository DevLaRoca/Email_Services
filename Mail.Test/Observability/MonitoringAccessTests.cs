using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mail.Test.Observability;

public sealed class MonitoringAccessTests
{
    private const string RemoteIpHeader = "X-Test-Remote-Ip";

    [Fact]
    public async Task ListaVacia_EnDevelopment_RespondeDesdeCualquierIp()
    {
        using var factory = new MonitoringFactory();

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(factory, "/metrics", "10.0.7.1")).StatusCode);
        Assert.NotEqual(HttpStatusCode.NotFound, (await GetAsync(factory, "/health/ready", "10.0.7.1")).StatusCode);
    }

    [Fact]
    public async Task ListaVacia_FueraDeDevelopment_SoloLoopback()
    {
        using var factory = new MonitoringFactory { EnvironmentName = "Staging" };

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/metrics", "10.0.7.1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(factory, "/metrics", "127.0.0.1")).StatusCode);
    }

    [Theory]
    [InlineData("10.0.6.15")]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:10.0.6.15")]
    public async Task IpPermitida_Metrics200(string ip)
    {
        using var factory = new MonitoringFactory("10.0.6.0/24");

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(factory, "/metrics", ip)).StatusCode);
    }

    [Fact]
    public async Task IpNoPermitida_404ConCuerpoVacio_SoloEnRutasProtegidas()
    {
        using var factory = new MonitoringFactory("10.0.6.0/24");

        foreach (var path in new[] { "/metrics", "/health/ready", "/metrics/", "/health/ready/", "/METRICS" })
        {
            var response = await GetAsync(factory, path, "10.0.7.1");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(factory, "/health/live", "10.0.7.1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(factory, "/v1/whoami", "10.0.7.1")).StatusCode);
    }

    [Fact]
    public void EntradaInvalida_ElHostNoArranca()
    {
        using var factory = new MonitoringFactory("10.0.6.0/99");

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    [Fact]
    public async Task ProxyConocido_ConForwardedFor_UsaLaIpDelCliente()
    {
        using var factory = new MonitoringFactory("10.0.6.0/24") { KnownProxies = ["10.0.9.9"] };

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(factory, "/metrics", "10.0.9.9", "10.0.6.15")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/metrics", "10.0.9.9", "10.0.7.1")).StatusCode);
    }

    [Fact]
    public async Task OrigenQueNoEsProxy_ForwardedForSeIgnora()
    {
        using var factory = new MonitoringFactory("10.0.6.0/24") { KnownProxies = ["10.0.9.9"] };

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/metrics", "10.0.7.1", "10.0.6.15")).StatusCode);
    }

    [Fact]
    public void KnownProxiesInvalido_ElHostNoArranca()
    {
        using var factory = new MonitoringFactory { KnownProxies = ["no-es-ip"] };

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("ReverseProxy:KnownProxies tiene un valor inválido: 'no-es-ip'", ex.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("10.0.0.0/8")]
    [InlineData("2001:db8::/32")]
    public void KnownNetworksDemasiadoAmplia_ElHostNoArranca(string network)
    {
        using var factory = new MonitoringFactory { KnownNetworks = [network] };

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains($"ReverseProxy:KnownNetworks tiene una red demasiado amplia", ex.ToString(), StringComparison.Ordinal);
        Assert.Contains($"'{network}'", ex.ToString(), StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> GetAsync(MonitoringFactory factory, string path, string ip, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(RemoteIpHeader, ip);
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return await factory.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
    }

    private sealed class MonitoringFactory(params string[] networks) : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>
    {
        public string? EnvironmentName { get; init; }

        public IReadOnlyList<string> KnownProxies { get; init; } = [];

        public IReadOnlyList<string> KnownNetworks { get; init; } = [];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            if (EnvironmentName is not null)
            {
                builder.UseEnvironment(EnvironmentName);
            }

            builder.UseSetting("ConnectionStrings:Mail", "");
            builder.UseSetting("Seq:ServerUrl", "");
            builder.UseSetting("Sending:Enabled", "false");
            builder.UseSetting("Smtp:Host", "");
            builder.UseSetting("Retention:Enabled", "false");
            builder.UseSetting("Logging:File:Path", "");
            for (var i = 0; i < networks.Length; i++)
            {
                builder.UseSetting($"Monitoring:AllowedNetworks:{i}", networks[i]);
            }

            for (var i = 0; i < KnownProxies.Count; i++)
            {
                builder.UseSetting($"ReverseProxy:KnownProxies:{i}", KnownProxies[i]);
            }

            for (var i = 0; i < KnownNetworks.Count; i++)
            {
                builder.UseSetting($"ReverseProxy:KnownNetworks:{i}", KnownNetworks[i]);
            }

            builder.ConfigureTestServices(services =>
            {
                var workers = new[] { typeof(Mail.Api.Sending.EmailWorker), typeof(Mail.Api.Observability.QueueStatsRefresher), typeof(Mail.Api.Retention.RetentionWorker) };
                foreach (var worker in services.Where(d => d.ImplementationType is not null && workers.Contains(d.ImplementationType)).ToList())
                {
                    services.Remove(worker);
                }

                services.AddSingleton<Mail.Api.Sending.ISmtpProbe>(new FakeSmtpProbe());
                services.AddSingleton<IStartupFilter, RemoteIpStartupFilter>();
            });
        }
    }

    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(RemoteIpHeader, out var value) && IPAddress.TryParse(value.ToString(), out var ip))
                {
                    context.Connection.RemoteIpAddress = ip;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
