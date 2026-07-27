using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace BigBakeryERP.Services
{
    public class ActiveTokenManager
    {
        private readonly RedisCacheService _redisCache;

        public ActiveTokenManager(RedisCacheService redisCache)
        {
            _redisCache = redisCache;
        }

        public bool TrySetActiveToken(string key, string token)
        {
            _redisCache.SetAsync(key, token, absolute: TimeSpan.FromHours(8)).Wait();
            return true;
        }

        public bool IsTokenActive(string key, string token)
        {
            var storedToken = _redisCache.GetAsync<string>(key).Result;
            return storedToken == token;
        }

        public bool HasActiveToken(string key)
        {
            var storedToken = _redisCache.GetAsync<string>(key).Result;
            return !string.IsNullOrEmpty(storedToken);
        }

        public void RemoveToken(string key)
        {
            _redisCache.RemoveAsync(key).Wait();
        }

        public void ClearAllTokens()
        {
        }
    }
}

