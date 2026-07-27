using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Distributed;
using Polly;
using Polly.Caching;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Http;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BigBakeryERP.Api.Policies
{
    public static class IdempotencyPolicy
    {
        public static IAsyncPolicy<IActionResult> Create(IDistributedCache cache, ILogger logger)
        {
            var cacheProvider = new DistributedCacheProvider(cache, logger);

            return Policy.CacheAsync<IActionResult>(
                cacheProvider: cacheProvider,
                ttlStrategy: new SlidingTtl(TimeSpan.FromMinutes(5)),
                cacheKeyStrategy: GetCacheKey,
                onCacheGet: (context, key) => 
                {
                    logger.LogInformation($"Idempotency cache hit for key: {key}");
                },
                onCacheMiss: (context, key) => 
                {
                    logger.LogInformation($"Idempotency cache miss for key: {key}");
                },
                onCachePut: (context, key) => 
                {
                    logger.LogInformation($"Storing response in idempotency cache for key: {key}");
                },
                onCacheGetError: (context, key, exception) => 
                {
                    logger.LogError(exception, $"Idempotency cache GET error for key: {key}");
                },
                onCachePutError: (context, key, exception) =>
                {
                    logger.LogError(exception, $"Idempotency cache PUT error for key: {key}");
                }
            );
        }

        private static string GetCacheKey(Context context)
        {
            var httpContext = (HttpContext)context["HttpContext"];
            httpContext.Request.Headers.TryGetValue("Idempotency-Key", out var idempotencyKey);
            var key = idempotencyKey.FirstOrDefault() ?? string.Empty;
            var logger = httpContext.RequestServices.GetRequiredService<ILogger<Program>>();
            if (!string.IsNullOrEmpty(key))
            {
                logger.LogInformation($"Idempotency key found: {key}");
            }
            else
            {
                logger.LogWarning("No idempotency key found in the request.");
            }
            return key;
        }
    }

    public class DistributedCacheProvider : IAsyncCacheProvider<IActionResult>
    {
        private readonly IDistributedCache _cache;
        private readonly ILogger _logger;

        public DistributedCacheProvider(IDistributedCache cache, ILogger logger)
        {
            _cache = cache;
            _logger = logger;
        }

        public async Task<(bool, IActionResult?)> TryGetAsync(string key, CancellationToken cancellationToken, bool continueOnCapturedContext)
        {
            var cachedValue = await _cache.GetStringAsync(key, cancellationToken);
            if (cachedValue != null)
            {
                _logger.LogInformation($"Returning cached response for idempotency key: {key}");
                var cachedResult = JsonSerializer.Deserialize<CachedResult>(cachedValue);
                var result = new ObjectResult(cachedResult.Body) { StatusCode = cachedResult.StatusCode };
                return (true, result);
            }

            return (false, null);
        }

        public async Task PutAsync(string key, IActionResult? value, Ttl ttl, CancellationToken cancellationToken, bool continueOnCapturedContext)
        {
            if (value == null) return;
            var objectResult = (ObjectResult)value;
            var cachedResult = new CachedResult { StatusCode = objectResult.StatusCode, Body = objectResult.Value };
            var serializedResult = JsonSerializer.Serialize(cachedResult);

            var cacheOptions = new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = ttl.Timespan
            };

            await _cache.SetStringAsync(key, serializedResult, cacheOptions, cancellationToken);
        }
    }

    public class CachedResult
    {
        public int? StatusCode { get; set; }
        public object Body { get; set; }
    }
}

