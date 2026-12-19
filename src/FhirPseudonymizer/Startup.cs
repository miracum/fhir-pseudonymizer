using System.Diagnostics.Metrics;
using System.Reflection;
using FhirPseudonymizer.Config;
using FhirPseudonymizer.Controllers;
using FhirPseudonymizer.Kafka;
using FhirPseudonymizer.Pseudonymization;
using FhirPseudonymizer.Pseudonymization.Entici;
using FhirPseudonymizer.Pseudonymization.GPas;
using FhirPseudonymizer.Pseudonymization.Mii;
using FhirPseudonymizer.Pseudonymization.Vfps;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Health.Fhir.Anonymizer.Core;
using Microsoft.OpenApi;

namespace FhirPseudonymizer;

public class Startup
{
    public Startup(IConfiguration configuration)
    {
        Configuration = configuration;
    }

    public IConfiguration Configuration { get; }

    // This method gets called by the runtime. Use this method to add services to the container.
    public void ConfigureServices(IServiceCollection services)
    {
        var appConfig = new AppConfig();
        Configuration.Bind(appConfig);
        appConfig = appConfig with
        {
            Kafka = appConfig.Kafka with
            {
                Topics = KafkaExtensions.NormalizeTopics(Configuration, appConfig.Kafka.Topics),
            },
        };

        if (appConfig.Metrics.Enabled)
        {
            services.AddMetrics(appConfig.Metrics.Port);
        }

        services.Configure<KestrelServerOptions>(options =>
            options.Limits.MaxRequestBodySize = appConfig.Kestrel.MaxRequestBodySize
        );

        services.AddSingleton(_ => appConfig);
        services.AddSingleton(_ => appConfig.Features);
        services.AddSingleton(_ => appConfig.Anonymization);

        services.AddAuth(appConfig.Auth);

        // Required by the OAuth implementation. Could be used for all cache implementations later.
        services.AddDistributedMemoryCache();
        var cacheConfig = appConfig.Cache;
        services.AddSingleton(cacheConfig);
        // TrackStatistics publishes the dotnet.cache.* metrics (requests by hit/miss, evictions,
        // entries, estimated size), told apart by the dotnet.cache.name tag. Evictions are what
        // reveal a SizeLimit that's too small - which otherwise just shows up as extra calls to
        // the pseudonymization service or rebuilt anonymizer engines.
        services.AddKeyedSingleton<IMemoryCache>(PseudonymCache.ServiceKey, (serviceProvider, _) =>
            new MemoryCache(
                Options.Create(
                    new MemoryCacheOptions
                    {
                        Name = "pseudonyms",
                        SizeLimit = cacheConfig.SizeLimit,
                        TrackStatistics = true,
                    }
                ),
                serviceProvider.GetRequiredService<ILoggerFactory>(),
                serviceProvider.GetRequiredService<IMeterFactory>()
            )
        );
        services.AddKeyedSingleton(PseudonymCache.ServiceKey, (serviceProvider, key) =>
            PseudonymCache.Create(
                serviceProvider.GetRequiredKeyedService<IMemoryCache>(key),
                cacheConfig
            )
        );

        var anonymizerEngineCacheConfig = appConfig.AnonymizerEngineCache;
        services.AddKeyedSingleton<IMemoryCache>(
            AnonymizerConfigCacheKeys.AnonymizerConfig,
            (serviceProvider, _) =>
                new MemoryCache(
                    Options.Create(
                        new MemoryCacheOptions
                        {
                            Name = "anonymizer_engines",
                            SizeLimit = anonymizerEngineCacheConfig.SizeLimit,
                            TrackStatistics = true,
                        }
                    ),
                    serviceProvider.GetRequiredService<ILoggerFactory>(),
                    serviceProvider.GetRequiredService<IMeterFactory>()
                )
        );

        // Default entry options (size/expiration) for the AnonymizerConfigCache above, so
        // callers just pass this in instead of configuring every entry by hand.
        var anonymizerConfigCacheEntryOptions = new MemoryCacheEntryOptions { Size = 1 };
        if (anonymizerEngineCacheConfig.SlidingExpirationMinutes > 0)
        {
            anonymizerConfigCacheEntryOptions.SlidingExpiration = TimeSpan.FromMinutes(
                anonymizerEngineCacheConfig.SlidingExpirationMinutes
            );
        }
        if (anonymizerEngineCacheConfig.AbsoluteExpirationMinutes > 0)
        {
            anonymizerConfigCacheEntryOptions.AbsoluteExpirationRelativeToNow =
                TimeSpan.FromMinutes(anonymizerEngineCacheConfig.AbsoluteExpirationMinutes);
        }
        services.AddKeyedSingleton(
            AnonymizerConfigCacheKeys.AnonymizerConfig,
            anonymizerConfigCacheEntryOptions
        );

        switch (appConfig.PseudonymizationService)
        {
            case PseudonymizationServiceType.gPAS:
                services.AddGPasClient(appConfig.GPas);
                break;
            case PseudonymizationServiceType.Vfps:
                services.AddVfpsClient(appConfig.Vfps);
                break;
            case PseudonymizationServiceType.entici:
                services.AddEnticiClient(appConfig.Entici);
                break;
            case PseudonymizationServiceType.Mii:
                services.AddMiiClient(appConfig.Mii);
                break;
            case PseudonymizationServiceType.None:
                services.AddTransient<IPseudonymServiceClient, NoopPseudonymServiceClient>();
                break;
        }

        services.AddAnonymizerEngine(appConfig);

        services.AddSingleton(_ => appConfig.Kafka);

        var provenanceEnabled =
            appConfig.Kafka.Enabled && !string.IsNullOrWhiteSpace(appConfig.Kafka.ProvenanceTopic);
        if (appConfig.Kafka.Enabled)
        {
            services.AddKafkaProducer(appConfig.Kafka);
        }

        if (appConfig.Kafka.Enabled && appConfig.Kafka.Topics.Count > 0)
        {
            services.AddKafkaConsumer(appConfig.Kafka);
        }

        if (provenanceEnabled)
        {
            services.AddSingleton<IProvenancePublisher, KafkaProvenancePublisher>();
        }
        else
        {
            services.AddSingleton<IProvenancePublisher, NoopProvenancePublisher>();
        }

        services.AddRequestDecompression();

        services.AddResponseCompression(options =>
        {
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
                new[] { "application/fhir+json" }
            );
        });

        services.AddRouting(options => options.LowercaseUrls = true);

        services.AddControllers(options =>
        {
            options.InputFormatters.Insert(0, new FhirInputFormatter());
            options.OutputFormatters.Insert(0, new FhirOutputFormatter());
            options.ModelMetadataDetailsProviders.Add(
                new SuppressChildValidationMetadataProvider(typeof(Hl7.Fhir.Model.Base))
            );
        });

        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v2", new OpenApiInfo { Title = "FHIR Pseudonymizer", Version = "v2" });

            // Set the comments path for the Swagger JSON and UI.
            var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
            var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
            c.IncludeXmlComments(xmlPath);
        });

        services.AddHealthChecks().AddCheck("live", () => HealthCheckResult.Healthy());

        var isTracingEnabled =
            Configuration.GetValue("Tracing:IsEnabled", false)
            || Configuration.GetValue("Tracing:Enabled", false);
        if (isTracingEnabled)
        {
            services.AddTracing(Configuration);
        }
    }

    public void Configure(
        IApplicationBuilder app,
        IWebHostEnvironment env,
        ILoggerFactory loggerFactory
    )
    {
        // The anonymization engine (AnonymizerEngine, AnonymizationVisitor, CryptoHashProcessor, etc.)
        // creates its loggers via AnonymizerLogging instead of using DI, so without this it never
        // picks up the app's configured logging providers/levels and silently discards all log output.
        AnonymizerLogging.LoggerFactory = loggerFactory;

        AnonymizerEngineExtensions.LogErrorIfPseudonymizationServiceIsMissing(
            app.ApplicationServices.GetRequiredService<AnonymizerConfigurationManager>(),
            app.ApplicationServices.GetRequiredService<AppConfig>().PseudonymizationService,
            loggerFactory.CreateLogger<Startup>()
        );

        AuthExtensions.LogInformationIfReIdentifyIsDisabled(
            app.ApplicationServices.GetRequiredService<AppConfig>().Auth,
            loggerFactory.CreateLogger<Startup>()
        );

        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }

        app.UseRequestDecompression();

        app.UseResponseCompression();

        app.UseSwagger();
        app.UseSwaggerUI(c =>
            c.SwaggerEndpoint("/swagger/v2/swagger.json", "FhirPseudonymizer v2")
        );

        app.UseRouting();

        app.UseHealthChecks("/ready");
        app.UseHealthChecks(
            "/live",
            new HealthCheckOptions
            {
                Predicate = r =>
                    r.Name.Contains("live", StringComparison.InvariantCultureIgnoreCase),
            }
        );

        app.UseAuthentication();
        app.UseAuthorization();

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapGet("/", context => Task.Run(() => context.Response.Redirect("/swagger")));
            endpoints.MapControllers();
        });
    }
}
