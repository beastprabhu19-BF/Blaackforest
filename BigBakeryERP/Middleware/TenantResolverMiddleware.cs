using BigBakeryERP.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace BigBakeryERP.Api.Middleware
{
    public class TenantResolverMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly IConfiguration _configuration;

        // -----------------------------------------------------------------------
        // Static in-memory tenant cache.
        // Key:   subdomain string  OR  TenantId Guid string
        // Value: (TenantInfo, ExpiresAt)
        // Static so it lives for the lifetime of the app process and is shared
        // across all requests.  No external Redis needed.
        // -----------------------------------------------------------------------
        private static readonly ConcurrentDictionary<string, (TenantInfo Info, DateTime ExpiresAt)> _cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan _cacheDuration = TimeSpan.FromMinutes(60);

        // Per-key semaphores prevent multiple requests from hitting the DB simultaneously
        // for the same tenant key (stampede protection).
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

        public TenantResolverMiddleware(RequestDelegate next, IConfiguration configuration)
        {
            _next = next;
            _configuration = configuration;
        }

        public async Task Invoke(HttpContext context, ILogger<TenantResolverMiddleware> logger)
        {
            // Skip tenant resolution for specific API paths
            if (context.Request.Path.StartsWithSegments("/api/tenant/register") ||
                context.Request.Path.StartsWithSegments("/api/VendorAuth"))
            {
                await _next(context);
                return;
            }

            // Skip for static files — no tenant needed, avoid all overhead
            var path = context.Request.Path.Value ?? "";
            if (path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/images/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/fonts/", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase))
            {
                await _next(context);
                return;
            }

            try
            {
                string connectionString = _configuration.GetConnectionString("MainDb");

                // ── Step 1: Try to resolve from subdomain ──────────────────────────────
                TenantInfo tenantFromSubdomain = null;
                var host = context.Request.Host.Host.ToLower();
                string subdomain = null;
                var parts = host.Split('.');
                if (parts.Length >= 2 && !parts[0].Equals("www") && !parts[0].Equals("localhost"))
                {
                    subdomain = parts[0];
                }

                if (!string.IsNullOrEmpty(subdomain))
                {
                    tenantFromSubdomain = await GetTenantBySubdomainAsync(subdomain, connectionString, logger);
                }

                // ── Step 2: Get TenantId from JWT claim ───────────────────────────────
                Guid? tenantIdFromClaim = null;
                if (context.User.Identity != null && context.User.Identity.IsAuthenticated)
                {
                    var claim = context.User.FindFirst("TenantId");
                    if (claim != null && Guid.TryParse(claim.Value, out Guid parsedGuid))
                    {
                        tenantIdFromClaim = parsedGuid;
                    }
                }

                // ── Step 3: Enforce tenant consistency ────────────────────────────────
                if (tenantFromSubdomain != null && tenantIdFromClaim.HasValue &&
                    tenantFromSubdomain.Id != tenantIdFromClaim.Value)
                {
                    context.Response.Cookies.Delete("X-Access-Token");
                    context.Response.Redirect("/CompanyLogin");
                    return;
                }

                // ── Step 4: Determine final tenant ────────────────────────────────────
                TenantInfo finalTenant = tenantFromSubdomain;
                if (finalTenant == null && tenantIdFromClaim.HasValue)
                {
                    finalTenant = await GetTenantByIdAsync(tenantIdFromClaim.Value, connectionString, logger);
                }

                if (finalTenant != null)
                {
                    context.Items[HttpContextTenantAccessor.TenantKey] = finalTenant;
                }

                await _next(context);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error occurred while resolving tenant.");
                throw;
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Cache-aware DB lookup helpers
        // ─────────────────────────────────────────────────────────────────────────

        private async Task<TenantInfo> GetTenantBySubdomainAsync(string subdomain, string connStr, ILogger logger)
        {
            string cacheKey = $"sub:{subdomain}";
            return await GetOrLoadAsync(cacheKey, connStr, logger, async conn =>
            {
                var sql = "SELECT \"TenantId\", \"CompanyId\", \"BranchName\", \"SubDomain\" FROM tblbranchmaster WHERE \"SubDomain\" = @sub LIMIT 1";
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("sub", subdomain);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    return new TenantInfo
                    {
                        Id = reader.GetGuid(0),
                        CompanyId = reader.GetGuid(1),
                        Name = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        SubDomain = reader.IsDBNull(3) ? "" : reader.GetString(3)
                    };
                }
                return null;
            });
        }

        private async Task<TenantInfo> GetTenantByIdAsync(Guid tenantId, string connStr, ILogger logger)
        {
            string cacheKey = $"tid:{tenantId}";
            return await GetOrLoadAsync(cacheKey, connStr, logger, async conn =>
            {
                var sql = "SELECT \"TenantId\", \"CompanyId\", \"BranchName\", \"SubDomain\" FROM tblbranchmaster WHERE \"TenantId\" = @tid LIMIT 1";
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("tid", tenantId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    return new TenantInfo
                    {
                        Id = reader.GetGuid(0),
                        CompanyId = reader.GetGuid(1),
                        Name = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        SubDomain = reader.IsDBNull(3) ? "" : reader.GetString(3)
                    };
                }
                return null;
            });
        }

        private static async Task<TenantInfo?> GetOrLoadAsync(
            string cacheKey,
            string connStr,
            ILogger logger,
            Func<NpgsqlConnection, Task<TenantInfo?>> loadFromDb)
        {
            // Fast path: valid cache hit
            if (_cache.TryGetValue(cacheKey, out var entry) && entry.ExpiresAt > DateTime.UtcNow)
            {
                return entry.Info;
            }

            // Slow path: acquire per-key lock, check again, then load
            var semaphore = _locks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
            await semaphore.WaitAsync();
            try
            {
                // Double-check inside the lock
                if (_cache.TryGetValue(cacheKey, out entry) && entry.ExpiresAt > DateTime.UtcNow)
                    return entry.Info;

                logger.LogInformation("TenantCache miss for key '{Key}'. Loading from DB.", cacheKey);

                await using var conn = new NpgsqlConnection(connStr);
                await conn.OpenAsync();
                var tenant = await loadFromDb(conn);

                // Cache even null results to avoid hammering DB for unknown tenants
                _cache[cacheKey] = (tenant, DateTime.UtcNow.Add(_cacheDuration));
                return tenant;
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Call this when branch settings change so the cache entry is evicted.
        /// </summary>
        public static void InvalidateTenant(Guid tenantId, string subdomain = null)
        {
            if (!string.IsNullOrEmpty(subdomain))
                _cache.TryRemove($"sub:{subdomain}", out _);
            _cache.TryRemove($"tid:{tenantId}", out _);
        }
    }
}
