using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Hybrid;

namespace FhirPseudonymizer.Pseudonymization;

/// <summary>
///     Caches the pseudonyms and original values <paramref name="innerClient" /> returns in
///     <paramref name="cache" />, see <see cref="PseudonymCache" />.
/// </summary>
public class CachedPseudonymServiceClient(IPseudonymServiceClient innerClient, HybridCache cache)
    : IPseudonymServiceClient
{
    // Dotted names are the OpenTelemetry convention; the Prometheus exporter renders them with
    // underscores and a "_total" suffix on export, matching the metric names this client exposed
    // under prometheus-net.
    private static readonly Counter<long> TotalPseudonymizationRequests =
        Program.Meter.CreateCounter<long>(
            "fhirpseudonymizer.pseudonymization.requests",
            description: "Total number of requests against the pseudonymization service cache, "
                + "regardless of whether they were resolved via the cache or forwarded to the underlying service."
        );

    private static readonly Counter<long> TotalPseudonymizationRequestCacheMisses =
        Program.Meter.CreateCounter<long>(
            "fhirpseudonymizer.pseudonymization.requests.cache_misses",
            description: "Total number of requests against the pseudonymization service that could not be resolved via the internal cache."
        );

    // Bucket boundaries are configured as an OpenTelemetry View - see
    // MetricsConfigurationExtensions.
    private static readonly Histogram<double> PseudonymizationRequestDuration =
        Program.Meter.CreateHistogram<double>(
            "fhirpseudonymizer.pseudonymization.request.duration",
            unit: "s",
            description: "Time the pseudonymization service took to answer a request that could not be resolved via the internal cache, including the client's own retries."
        );

    public Task<string> GetOrCreatePseudonymFor(
        string value,
        string domain,
        IReadOnlyDictionary<string, object> settings = null,
        CancellationToken cancellationToken = default
    ) =>
        GetOrCreateAsync(
            nameof(GetOrCreatePseudonymFor),
            value,
            domain,
            settings,
            static (client, request, ct) =>
                client.GetOrCreatePseudonymFor(request.Value, request.Domain, request.Settings, ct),
            cancellationToken
        );

    public Task<string> GetOriginalValueFor(
        string pseudonym,
        string domain,
        IReadOnlyDictionary<string, object> settings = null,
        CancellationToken cancellationToken = default
    ) =>
        GetOrCreateAsync(
            nameof(GetOriginalValueFor),
            pseudonym,
            domain,
            settings,
            static (client, request, ct) =>
                client.GetOriginalValueFor(request.Value, request.Domain, request.Settings, ct),
            cancellationToken
        );

    private async Task<string> GetOrCreateAsync(
        string operation,
        string value,
        string domain,
        IReadOnlyDictionary<string, object> settings,
        Func<IPseudonymServiceClient, Request, CancellationToken, Task<string>> callInnerClient,
        CancellationToken cancellationToken
    )
    {
        TotalPseudonymizationRequests.Add(1, new TagList { { "operation", operation } });

        // Concurrent requests for the same key share a single call to the inner client: the
        // factory runs once, and the token it gets is only cancelled once every one of them is.
        // A failed call isn't cached, so the next request for the key tries again.
        return await cache.GetOrCreateAsync(
            BuildCacheKey(operation, value, domain, settings),
            new FactoryState(
                innerClient,
                new Request(operation, value, domain, settings),
                callInnerClient,
                ExecutionContext.Capture()
            ),
            static (state, ct) =>
            {
                // HybridCache runs the factory without the caller's ExecutionContext whenever the
                // caller's token can be cancelled - which it always can here. Without it, the call
                // to the service would be traced as a root span of its own instead of as part of
                // the request that made it, and logged without that request's scope.
                if (state.CallerContext is null)
                {
                    return new ValueTask<string>(CallInnerClientAsync(state, ct));
                }

                Task<string> call = null;
                ExecutionContext.Run(
                    state.CallerContext,
                    _ => call = CallInnerClientAsync(state, ct),
                    null
                );
                return new ValueTask<string>(call);
            },
            cancellationToken: cancellationToken
        );
    }

    private static Task<string> CallInnerClientAsync(FactoryState state, CancellationToken ct)
    {
        TotalPseudonymizationRequestCacheMisses.Add(
            1,
            new TagList { { "operation", state.Request.Operation } }
        );
        return MeasureAsync(state.Request.Operation, () =>
            state.CallInnerClient(state.Client, state.Request, ct)
        );
    }

    private readonly record struct FactoryState(
        IPseudonymServiceClient Client,
        Request Request,
        Func<IPseudonymServiceClient, Request, CancellationToken, Task<string>> CallInnerClient,
        ExecutionContext CallerContext
    );

    private readonly record struct Request(
        string Operation,
        string Value,
        string Domain,
        IReadOnlyDictionary<string, object> Settings
    );

    /// <summary>
    ///     Every part but the last is length-prefixed, so that no two different requests can end
    ///     up with the same key, whatever characters their values contain.
    /// </summary>
    private static string BuildCacheKey(
        string operation,
        string value,
        string domain,
        IReadOnlyDictionary<string, object> settings
    )
    {
        var settingsKey = BuildSettingsCacheKey(settings);
        domain ??= string.Empty;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{operation}:{domain.Length}:{domain}{settingsKey.Length}:{settingsKey}{value}"
        );
    }

    private static async Task<string> MeasureAsync(string operation, Func<Task<string>> request)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        var outcome = "success";

        try
        {
            return await request();
        }
        catch (Exception exc)
        {
            // Told apart like the REST API and the Kafka consumer do: a transient failure is
            // retried later, a rejected value never is.
            outcome = exc switch
            {
                TransientPseudonymizationException => "transient",
                PseudonymizationRejectedException => "rejected",
                OperationCanceledException => "cancelled",
                _ => "error",
            };
            throw;
        }
        finally
        {
            PseudonymizationRequestDuration.Record(
                Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds,
                new TagList { { "operation", operation }, { "outcome", outcome } }
            );
        }
    }

    private static string BuildSettingsCacheKey(IReadOnlyDictionary<string, object> settings)
    {
        if (settings == null || settings.Count == 0)
        {
            return string.Empty;
        }

        return JsonSerializer.Serialize(settings);
    }
}
