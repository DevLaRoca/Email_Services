using Mail.Api.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mail.Test;

public sealed class TestApiFactory : WebApplicationFactory<Program>
{
    public const string SendKey = "key-send-1";
    public const string SendKeyRotated = "key-send-2";
    public const string NoSendKey = "key-nosend";

    public FakeApiClientStore Store { get; } = new FakeApiClientStore()
        .Add(SendKey, new ApiClientIdentity(1, "tareas-programadas", true, false))
        .Add(SendKeyRotated, new ApiClientIdentity(2, "tareas-programadas", true, false))
        .Add(NoSendKey, new ApiClientIdentity(3, "solo-lectura", false, false));

    public string? EnvironmentName { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (EnvironmentName is not null)
        {
            builder.UseEnvironment(EnvironmentName);
        }

        builder.UseSetting("ConnectionStrings:Mail", "");
        builder.UseSetting("Seq:ServerUrl", "");
        builder.UseSetting("Logging:File:Path", "");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IApiClientStore>(Store);
        });
    }
}
