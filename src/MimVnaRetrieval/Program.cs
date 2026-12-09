using System.Net.Security;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MimVnaRetrieval;

// Command-line tools (validate, protect-token, locations, status, cancel) run without starting the service.
if (args.Length > 0 && Cli.IsCommand(args[0]))
    return await Cli.RunAsync(args);

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory   // services otherwise start in System32
});

builder.Services.AddWindowsService(o => o.ServiceName = "MimVnaRetrieval");
ServiceSetup.Configure(builder.Services, builder.Configuration);
builder.Services.AddHostedService<IntakeWorker>();
builder.Services.AddHostedService<Orchestrator>();

await builder.Build().RunAsync();
return 0;

namespace MimVnaRetrieval
{
    /// <summary>Registers the service's configuration, validation and dependencies. Shared by the Windows service host (top-level statements, which also add the
    /// two hosted workers) and the command-line tools (<see cref="Cli"/>).</summary>
    public static class ServiceSetup
    {
        /// <summary>
        /// Registers <paramref name="config"/> as <see cref="IConfiguration"/> unless one is already registered (the host registers its own; the
        /// command-line tools do not), binds the <c>Service</c> and <c>MimApi</c> sections with startup validation, sets the host shutdown timeout to <c>MimApi:HttpTimeoutSeconds</c> plus 30 seconds
        /// (so an in-flight transfer request can finish), registers <see cref="TokenProvider"/>, <see cref="Repository"/>, <see cref="SingleInstanceGuard"/>,
        /// <see cref="MimAssistantClient"/>, <see cref="LocationResolver"/> and <see cref="ResultWriter"/> as singletons, and configures the named
        /// HTTP client (<see cref="MimAssistantClient.HttpClientName"/>): base address from <c>MimApi:BaseUrl</c> (trailing '/' ensured), timeout
        /// <c>MimApi:HttpTimeoutSeconds</c>. Server certificates are accepted when normal Windows chain validation passes, or when it fails and
        /// <see cref="CertificatePin.Matches"/> accepts the certificate against <c>MimApi:TrustedCertificateThumbprint</c>.
        /// </summary>
        /// <param name="services">The service collection to add registrations to.</param>
        /// <param name="config">The configuration holding the <c>Service</c> and <c>MimApi</c> sections.</param>
        public static void Configure(IServiceCollection services, IConfiguration config)
        {
            // Repository and SingleInstanceGuard take IConfiguration. The host registers it itself; the command-line tools
            // build a plain ServiceCollection, so register it here unless the host already did.
            services.TryAddSingleton(config);

            // Bad settings stop the service at startup with a clear message (see OptionsValidation.cs).
            services.AddOptions<ServiceOptions>().Bind(config.GetSection("Service")).ValidateOnStart();
            services.AddOptions<MimApiOptions>().Bind(config.GetSection("MimApi")).ValidateOnStart();
            services.AddSingleton<IValidateOptions<ServiceOptions>, ServiceOptionsValidator>();
            services.AddSingleton<IValidateOptions<MimApiOptions>, MimApiOptionsValidator>();

            // Give an in-flight POST /transfer (not cancelled on shutdown, bounded by the HTTP timeout) time to finish,
            // so stopping the service does not turn it into an UNKNOWN transfer.
            var httpTimeout = config.GetSection("MimApi").Get<MimApiOptions>()?.HttpTimeoutSeconds ?? new MimApiOptions().HttpTimeoutSeconds;
            services.Configure<HostOptions>(h => h.ShutdownTimeout = TimeSpan.FromSeconds(httpTimeout + 30));

            services.AddSingleton<TokenProvider>();
            services.AddSingleton<Repository>();
            services.AddSingleton<SingleInstanceGuard>();
            services.AddSingleton<MimAssistantClient>();
            services.AddSingleton<LocationResolver>();
            services.AddSingleton<ResultWriter>();

            services.AddHttpClient(MimAssistantClient.HttpClientName, (sp, http) =>
                {
                    var o = sp.GetRequiredService<IOptions<MimApiOptions>>().Value;
                    http.BaseAddress = new Uri(o.BaseUrl.EndsWith('/') ? o.BaseUrl : o.BaseUrl + "/");
                    http.Timeout = TimeSpan.FromSeconds(o.HttpTimeoutSeconds);
                })
                .ConfigurePrimaryHttpMessageHandler(sp =>
                {
                    var o = sp.GetRequiredService<IOptions<MimApiOptions>>().Value;
                    var pinned = o.TrustedCertificateThumbprint;
                    return new HttpClientHandler
                    {
                        // Normal Windows chain validation first; fall back to an explicit thumbprint pin only
                        // (SHA-256 preferred, SHA-1 accepted for existing configurations).
                        ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
                            errors == SslPolicyErrors.None ||
                            (cert is not null && CertificatePin.Matches(cert, pinned))
                    };
                });
        }
    }
}
