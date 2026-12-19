using System.Diagnostics;
using FhirPseudonymizer.Config;
using FhirPseudonymizer.Pseudonymization;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;

namespace FhirPseudonymizer.Tests.Pseudonymization;

public class CachedPseudonymServiceClientTests
{
    [Fact]
    public async Task GetOrCreatePseudonymFor_WithSameInput_ShouldOnlyCallInnerClientOnce()
    {
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("value", "domain", null, A<CancellationToken>._)
            )
            .Returns("pseudonym");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        var firstResult = await sut.GetOrCreatePseudonymFor(
            "value",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );
        var secondResult = await sut.GetOrCreatePseudonymFor(
            "value",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );

        firstResult.Should().Be("pseudonym");
        secondResult.Should().Be("pseudonym");
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("value", "domain", null, A<CancellationToken>._)
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetOriginalValueFor_WithSameInput_ShouldOnlyCallInnerClientOnce()
    {
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOriginalValueFor("pseudonym", "domain", null, A<CancellationToken>._)
            )
            .Returns("value");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        var firstResult = await sut.GetOriginalValueFor(
            "pseudonym",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );
        var secondResult = await sut.GetOriginalValueFor(
            "pseudonym",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );

        firstResult.Should().Be("value");
        secondResult.Should().Be("value");
        A.CallTo(() =>
                innerClient.GetOriginalValueFor("pseudonym", "domain", null, A<CancellationToken>._)
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetOriginalValueFor_WithSameKeyAsPseudonymization_ShouldNotReusePseudonymizationCacheEntry()
    {
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("same", "domain", null, A<CancellationToken>._)
            )
            .Returns("psn-same");
        A.CallTo(() =>
                innerClient.GetOriginalValueFor("same", "domain", null, A<CancellationToken>._)
            )
            .Returns("orig-same");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        var pseudonymResult = await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );
        var originalResult = await sut.GetOriginalValueFor(
            "same",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );

        pseudonymResult.Should().Be("psn-same");
        originalResult.Should().Be("orig-same");
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("same", "domain", null, A<CancellationToken>._)
            )
            .MustHaveHappenedOnceExactly();
        A.CallTo(() =>
                innerClient.GetOriginalValueFor("same", "domain", null, A<CancellationToken>._)
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetOrCreatePseudonymFor_WithDifferentSettings_ShouldNotShareCacheEntry()
    {
        var settingsA = new Dictionary<string, object> { ["resourceType"] = "Patient" };
        var settingsB = new Dictionary<string, object> { ["resourceType"] = "Encounter" };

        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    "same",
                    "domain",
                    A<IReadOnlyDictionary<string, object>>._,
                    A<CancellationToken>._
                )
            )
            .Returns("psn");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            settingsA,
            cancellationToken: TestContext.Current.CancellationToken
        );
        await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            settingsB,
            cancellationToken: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    "same",
                    "domain",
                    A<IReadOnlyDictionary<string, object>>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedTwiceExactly();
    }

    [Fact]
    public async Task GetOrCreatePseudonymFor_WithEquivalentSettings_ShouldShareCacheEntry()
    {
        var settingsA = new Dictionary<string, object> { ["resourceType"] = "Patient" };
        var settingsB = new Dictionary<string, object> { ["resourceType"] = "Patient" };

        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    "same",
                    "domain",
                    A<IReadOnlyDictionary<string, object>>._,
                    A<CancellationToken>._
                )
            )
            .Returns("psn");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            settingsA,
            cancellationToken: TestContext.Current.CancellationToken
        );
        await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            settingsB,
            cancellationToken: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    "same",
                    "domain",
                    A<IReadOnlyDictionary<string, object>>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetOrCreatePseudonymFor_WithEquivalentNestedSettings_ShouldShareCacheEntry()
    {
        var settingsA = new Dictionary<string, object>
        {
            ["entici"] = new Dictionary<object, object>
            {
                ["resourceType"] = "Patient",
                ["project"] = "https://fhir.example.com/test",
            },
        };
        var settingsB = new Dictionary<string, object>
        {
            ["entici"] = new Dictionary<object, object>
            {
                ["resourceType"] = "Patient",
                ["project"] = "https://fhir.example.com/test",
            },
        };

        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    "same",
                    "domain",
                    A<IReadOnlyDictionary<string, object>>._,
                    A<CancellationToken>._
                )
            )
            .Returns("psn");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            settingsA,
            cancellationToken: TestContext.Current.CancellationToken
        );
        await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            settingsB,
            cancellationToken: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    "same",
                    "domain",
                    A<IReadOnlyDictionary<string, object>>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetOrCreatePseudonymFor_WithDifferentNestedSettings_ShouldNotShareCacheEntry()
    {
        var settingsA = new Dictionary<string, object>
        {
            ["entici"] = new Dictionary<object, object>
            {
                ["resourceType"] = "Patient",
                ["project"] = "https://fhir.example.com/test",
            },
        };
        var settingsB = new Dictionary<string, object>
        {
            ["entici"] = new Dictionary<object, object>
            {
                ["resourceType"] = "Encounter",
                ["project"] = "https://fhir.example.com/test",
            },
        };

        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    "same",
                    "domain",
                    A<IReadOnlyDictionary<string, object>>._,
                    A<CancellationToken>._
                )
            )
            .Returns("psn");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            settingsA,
            cancellationToken: TestContext.Current.CancellationToken
        );
        await sut.GetOrCreatePseudonymFor(
            "same",
            "domain",
            settingsB,
            cancellationToken: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    "same",
                    "domain",
                    A<IReadOnlyDictionary<string, object>>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedTwiceExactly();
    }

    // A failed lookup isn't cached, so a cancelled one must not poison the cache for the requests
    // that follow it.
    [Fact]
    public async Task GetOrCreatePseudonymFor_WhenTheInnerClientIsCancelled_DoesNotCacheAnything()
    {
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("value", "domain", null, A<CancellationToken>._)
            )
            .Throws(() => new OperationCanceledException())
            .Once()
            .Then.Returns("pseudonym");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        var cancelled = async () =>
            await sut.GetOrCreatePseudonymFor(
                "value",
                "domain",
                cancellationToken: TestContext.Current.CancellationToken
            );
        await cancelled.Should().ThrowAsync<OperationCanceledException>();

        // the same key resolves normally afterwards rather than replaying the failure
        var result = await sut.GetOrCreatePseudonymFor(
            "value",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );
        result.Should().Be("pseudonym");
    }

    [Fact]
    public async Task GetOrCreatePseudonymFor_WithConcurrentRequestsForAnUncachedValue_ShouldOnlyCallInnerClientOnce()
    {
        var response = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("value", "domain", null, A<CancellationToken>._)
            )
            .Returns(response.Task);

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        var requests = Enumerable
            .Range(0, 20)
            .Select(_ =>
                sut.GetOrCreatePseudonymFor(
                    "value",
                    "domain",
                    cancellationToken: TestContext.Current.CancellationToken
                )
            )
            .ToArray();
        response.SetResult("pseudonym");

        (await Task.WhenAll(requests)).Should().AllBe("pseudonym");
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("value", "domain", null, A<CancellationToken>._)
            )
            .MustHaveHappenedOnceExactly();
    }

    // The lookup isn't abandoned just because the request that started it gave up: another one is
    // still waiting for it.
    [Fact]
    public async Task GetOrCreatePseudonymFor_WhenOnlyOneOfTheWaitingRequestsIsCancelled_StillResolvesTheOthers()
    {
        var response = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("value", "domain", null, A<CancellationToken>._)
            )
            .Returns(response.Task);

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());
        using var cts = new CancellationTokenSource();

        var first = sut.GetOrCreatePseudonymFor("value", "domain", cancellationToken: cts.Token);
        var second = sut.GetOrCreatePseudonymFor(
            "value",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );
        await cts.CancelAsync();
        response.SetResult("pseudonym");

        await first.Awaiting(t => t).Should().ThrowAsync<OperationCanceledException>();
        (await second).Should().Be("pseudonym");
    }

    // HybridCache runs the factory without the caller's ExecutionContext when given a token that
    // can be cancelled, which would detach the call to the service from the request's trace.
    [Fact]
    public async Task GetOrCreatePseudonymFor_WithACancellableToken_ShouldCallTheInnerClientWithinTheCallersActivity()
    {
        using var source = new ActivitySource(nameof(CachedPseudonymServiceClientTests));
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s == source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        using var parent = source.StartActivity("request");
        parent.Should().NotBeNull();

        Activity activityDuringCall = null;
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("value", "domain", null, A<CancellationToken>._)
            )
            .ReturnsLazily(() =>
            {
                activityDuringCall = Activity.Current;
                return "pseudonym";
            });

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());
        using var cts = new CancellationTokenSource();

        await sut.GetOrCreatePseudonymFor("value", "domain", cancellationToken: cts.Token);

        activityDuringCall.Should().BeSameAs(parent);
    }

    [Theory]
    // the domain and value of these would make the same key if they were simply concatenated
    [InlineData("a", "b:c", "a:b", "c")]
    [InlineData("1:a", "b", "1", "a:b")]
    public async Task GetOrCreatePseudonymFor_WithDifferentDomainAndValueSplits_ShouldNotShareCacheEntry(
        string firstDomain,
        string firstValue,
        string secondDomain,
        string secondValue
    )
    {
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    A<string>._,
                    A<string>._,
                    null,
                    A<CancellationToken>._
                )
            )
            .ReturnsLazily(
                (
                    string value,
                    string domain,
                    IReadOnlyDictionary<string, object> _,
                    CancellationToken _
                ) => $"{domain}/{value}"
            );

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        (
            await sut.GetOrCreatePseudonymFor(
                firstValue,
                firstDomain,
                cancellationToken: TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be($"{firstDomain}/{firstValue}");
        (
            await sut.GetOrCreatePseudonymFor(
                secondValue,
                secondDomain,
                cancellationToken: TestContext.Current.CancellationToken
            )
        )
            .Should()
            .Be($"{secondDomain}/{secondValue}");
    }

    [Fact]
    public async Task GetOrCreatePseudonymFor_WithAVeryLongValue_ShouldStillBeCached()
    {
        var value = new string('x', 10_000);
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(value, "domain", null, A<CancellationToken>._)
            )
            .Returns("pseudonym");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        await sut.GetOrCreatePseudonymFor(
            value,
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );
        await sut.GetOrCreatePseudonymFor(
            value,
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(value, "domain", null, A<CancellationToken>._)
            )
            .MustHaveHappenedOnceExactly();
    }

    // SizeLimit counts entries: HybridCache's own sizing - by the length of the cached value -
    // would make a limit of 2 too small for even one long pseudonym.
    [Fact]
    public async Task GetOrCreatePseudonymFor_ShouldCountEachEntryAsOneTowardsTheSizeLimit()
    {
        using var memoryCache = new MemoryCache(
            new MemoryCacheOptions { SizeLimit = 2, TrackStatistics = true }
        );
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    A<string>._,
                    A<string>._,
                    null,
                    A<CancellationToken>._
                )
            )
            .Returns(new string('p', 1_000));

        var sut = new CachedPseudonymServiceClient(
            innerClient,
            PseudonymCache.Create(memoryCache, CreateCacheConfig())
        );

        foreach (var value in new[] { "a", "b", "a", "b" })
        {
            await sut.GetOrCreatePseudonymFor(
                value,
                "domain",
                cancellationToken: TestContext.Current.CancellationToken
            );
        }

        memoryCache.Count.Should().Be(2);
        memoryCache.GetCurrentStatistics().CurrentEstimatedSize.Should().Be(2);
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor(
                    A<string>._,
                    A<string>._,
                    null,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedTwiceExactly();
    }

    [Fact]
    public void PseudonymCacheEntries_ShouldGetTheConfiguredExpirationInsteadOfHybridCachesOwn()
    {
        var inner = A.Fake<IMemoryCache>();
        var innerEntry = A.Fake<ICacheEntry>();
        A.CallTo(() => inner.CreateEntry("key")).Returns(innerEntry);
        var sut = new PseudonymCache.EntryPolicyMemoryCache(
            inner,
            new CacheConfig { SlidingExpirationMinutes = 5, AbsoluteExpirationMinutes = 30 }
        );

        using (var entry = sut.CreateEntry("key"))
        {
            entry.Size = 1234;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
            entry.Value = "pseudonym";
        }

        innerEntry.Size.Should().Be(1);
        innerEntry.SlidingExpiration.Should().Be(TimeSpan.FromMinutes(5));
        innerEntry.AbsoluteExpirationRelativeToNow.Should().Be(TimeSpan.FromMinutes(30));
        innerEntry.Value.Should().Be("pseudonym");
        A.CallTo(() => innerEntry.Dispose()).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task GetOrCreatePseudonymFor_WithSameInput_ShouldOnlyMeasureTheCacheMiss()
    {
        using var durations = new MetricRecorder<double>(
            "fhirpseudonymizer.pseudonymization.request.duration"
        );
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOrCreatePseudonymFor("value", "domain", null, A<CancellationToken>._)
            )
            .Returns("pseudonym");

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        await sut.GetOrCreatePseudonymFor(
            "value",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );
        await sut.GetOrCreatePseudonymFor(
            "value",
            "domain",
            cancellationToken: TestContext.Current.CancellationToken
        );

        durations
            .Measurements.Should()
            .ContainSingle()
            .Which.Tags.Should()
            .BeEquivalentTo(
                new Dictionary<string, object>
                {
                    ["operation"] = "GetOrCreatePseudonymFor",
                    ["outcome"] = "success",
                }
            );
    }

    public static TheoryData<Exception, string> InnerClientFailures =>
        new()
        {
            { new TransientPseudonymizationException("unavailable", null), "transient" },
            { new PseudonymizationRejectedException("rejected", null), "rejected" },
            { new OperationCanceledException(), "cancelled" },
            { new InvalidOperationException("boom"), "error" },
        };

    [Theory]
    [MemberData(nameof(InnerClientFailures))]
    public async Task GetOriginalValueFor_WhenTheInnerClientFails_ShouldMeasureTheFailure(
        Exception failure,
        string expectedOutcome
    )
    {
        using var durations = new MetricRecorder<double>(
            "fhirpseudonymizer.pseudonymization.request.duration"
        );
        var innerClient = A.Fake<IPseudonymServiceClient>();
        A.CallTo(() =>
                innerClient.GetOriginalValueFor("pseudonym", "domain", null, A<CancellationToken>._)
            )
            .Throws(failure);

        var sut = new CachedPseudonymServiceClient(innerClient, CreateCache());

        var act = () =>
            sut.GetOriginalValueFor(
                "pseudonym",
                "domain",
                cancellationToken: TestContext.Current.CancellationToken
            );

        (await act.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);
        durations
            .Measurements.Should()
            .ContainSingle()
            .Which.Tags.Should()
            .BeEquivalentTo(
                new Dictionary<string, object>
                {
                    ["operation"] = "GetOriginalValueFor",
                    ["outcome"] = expectedOutcome,
                }
            );
    }

    private static HybridCache CreateCache()
    {
        return PseudonymCache.Create(
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1024 }),
            CreateCacheConfig()
        );
    }

    private static CacheConfig CreateCacheConfig()
    {
        return new CacheConfig { AbsoluteExpirationMinutes = 30, SlidingExpirationMinutes = 5 };
    }
}
