using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MimVnaRetrieval.Tests;

/// <summary>
/// The command-line tools (status, cancel) build a plain ServiceCollection, not a host, so nothing registers IConfiguration
/// for them. ServiceSetup must do it, or Repository and SingleInstanceGuard cannot be created ("Unable to resolve service
/// for type IConfiguration", found in the pilot install).
/// </summary>
public sealed class ServiceSetupTests
{
    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MimVna"] = "Server=example;Database=example" })
        .Build();

    [Fact]
    public async Task A_plain_service_collection_as_the_cli_builds_it_resolves_the_sql_dependencies()
    {
        var config = Config();
        var services = new ServiceCollection();
        services.AddLogging();
        ServiceSetup.Configure(services, config);
        await using var sp = services.BuildServiceProvider();   // as Cli.RunAsync does: SingleInstanceGuard is IAsyncDisposable only

        Assert.NotNull(sp.GetRequiredService<Repository>());
        Assert.NotNull(sp.GetRequiredService<SingleInstanceGuard>());
        Assert.Same(config, sp.GetRequiredService<IConfiguration>());
    }

    [Fact]
    public void A_host_that_already_registered_its_configuration_keeps_it()
    {
        var hostConfig = Config();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(hostConfig);
        ServiceSetup.Configure(services, Config());
        using var sp = services.BuildServiceProvider();

        Assert.Same(hostConfig, sp.GetRequiredService<IConfiguration>());
        Assert.Single(services, d => d.ServiceType == typeof(IConfiguration));
    }
}
