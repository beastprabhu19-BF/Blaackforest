using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;


namespace BigBakeryERP.Services
{
    public class RedisCacheService
    {
        private readonly IDistributedCache? _cache;
        private readonly ILogger<RedisCacheService> _logger;


        public RedisCacheService(IDistributedCache? cache, ILogger<RedisCacheService> logger)
        {
            _cache = cache;
            _logger = logger;
        }

        #region Cache Helpers

        public async Task<T?> GetAsync<T>(string key)
        {
            if (_cache == null) 
            {
                _logger.LogWarning("RedisCacheService: IDistributedCache is null (Memory Cache might be active).");
                return default;
            }

            try
            {
                var data = await _cache.GetStringAsync(key);
                if (data == null) return default;
                
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                return JsonSerializer.Deserialize<T>(data, options);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RedisCacheService: Error getting cache for key: {Key}. Redis might be unreachable.", key);
                return default;
            }
        }

        public async Task SetAsync<T>(string key, T value, TimeSpan? sliding = null, TimeSpan? absolute = null)
        {
            if (_cache == null) return;

            try
            {
                var options = new DistributedCacheEntryOptions();
                if (sliding.HasValue) options.SetSlidingExpiration(sliding.Value);
                if (absolute.HasValue) options.SetAbsoluteExpiration(absolute.Value);

                var json = JsonSerializer.Serialize(value);
                await _cache.SetStringAsync(key, json, options);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RedisCacheService: Error setting cache for key: {Key}. Redis might be unreachable.", key);
            }
        }

        public async Task RemoveAsync(string key)
        {
            if (_cache == null) return;

            try
            {
                await _cache.RemoveAsync(key);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RedisCacheService: Error removing cache for key: {Key}. Redis might be unreachable.", key);
            }
        }

        #endregion


    }
}
