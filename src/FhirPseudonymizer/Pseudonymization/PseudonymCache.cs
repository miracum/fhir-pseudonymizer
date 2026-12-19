using FhirPseudonymizer.Config;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace FhirPseudonymizer.Pseudonymization;

/// <summary>
///     Creates the <see cref="HybridCache" /> that <see cref="CachedPseudonymServiceClient" /> keeps
///     pseudonyms in. HybridCache is used for its stampede protection: concurrent requests for a
///     value that isn't cached yet share one call to the pseudonymization service, instead of each
///     making their own.
/// </summary>
public static class PseudonymCache
{
    /// <summary>
    ///     The service key of both the pseudonym <see cref="HybridCache" /> and the
    ///     <see cref="IMemoryCache" /> it keeps its entries in.
    /// </summary>
    public const string ServiceKey = "pseudonyms";

    /// <summary>
    ///     Built in a container of its own, because HybridCache can only be created through
    ///     <c>AddHybridCache</c> and that registers the app's one default instance. That one already
    ///     belongs to Duende.AccessTokenManagement, which caches OAuth tokens in it, and to share it
    ///     the pseudonyms would have to share its memory cache and distributed cache too. On its
    ///     own, this one has no distributed (L2) cache at all, and its in-memory (L1) cache is
    ///     <paramref name="memoryCache" />, with the entry policy from <paramref name="cacheConfig" />.
    /// </summary>
    public static HybridCache Create(IMemoryCache memoryCache, CacheConfig cacheConfig)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMemoryCache>(new EntryPolicyMemoryCache(memoryCache, cacheConfig));
        services.AddHybridCache(options =>
        {
            // a longer key, e.g. one for a long identifier value, would silently skip the cache
            options.MaximumKeyLength = int.MaxValue;
        });

        return services.BuildServiceProvider().GetRequiredService<HybridCache>();
    }

    /// <summary>
    ///     Gives every entry the size and expiration from <see cref="CacheConfig" />, ignoring
    ///     whatever HybridCache sets: it sizes an entry by its serialized length in bytes, which
    ///     would turn <see cref="CacheConfig.SizeLimit" /> from a number of entries into a number
    ///     of bytes, and it has no sliding expiration.
    /// </summary>
    internal sealed class EntryPolicyMemoryCache(IMemoryCache inner, CacheConfig cacheConfig)
        : IMemoryCache
    {
        public ICacheEntry CreateEntry(object key) =>
            new EntryWithPolicy(inner.CreateEntry(key), cacheConfig);

        public bool TryGetValue(object key, out object value) => inner.TryGetValue(key, out value);

        public void Remove(object key) => inner.Remove(key);

        public MemoryCacheStatistics GetCurrentStatistics() => inner.GetCurrentStatistics();

        // the inner cache is a DI singleton, disposed by the container
        public void Dispose() { }
    }

    private sealed class EntryWithPolicy : ICacheEntry
    {
        private readonly ICacheEntry inner;

        public EntryWithPolicy(ICacheEntry inner, CacheConfig cacheConfig)
        {
            this.inner = inner;
            inner.Size = 1;

            if (cacheConfig.SlidingExpirationMinutes > 0)
            {
                inner.SlidingExpiration = TimeSpan.FromMinutes(
                    cacheConfig.SlidingExpirationMinutes
                );
            }

            if (cacheConfig.AbsoluteExpirationMinutes > 0)
            {
                inner.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(
                    cacheConfig.AbsoluteExpirationMinutes
                );
            }
        }

        public object Key => inner.Key;

        public object Value
        {
            get => inner.Value;
            set => inner.Value = value;
        }

        public DateTimeOffset? AbsoluteExpiration
        {
            get => inner.AbsoluteExpiration;
            set { }
        }

        public TimeSpan? AbsoluteExpirationRelativeToNow
        {
            get => inner.AbsoluteExpirationRelativeToNow;
            set { }
        }

        public TimeSpan? SlidingExpiration
        {
            get => inner.SlidingExpiration;
            set { }
        }

        public long? Size
        {
            get => inner.Size;
            set { }
        }

        public IList<IChangeToken> ExpirationTokens => inner.ExpirationTokens;

        public IList<PostEvictionCallbackRegistration> PostEvictionCallbacks =>
            inner.PostEvictionCallbacks;

        public CacheItemPriority Priority
        {
            get => inner.Priority;
            set => inner.Priority = value;
        }

        // adds the entry to the cache
        public void Dispose() => inner.Dispose();
    }
}
