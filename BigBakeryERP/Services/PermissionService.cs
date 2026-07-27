using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BigBakeryERP.Services
{
    public interface IPermissionService
    {
        Task<bool> CanViewAsync(ClaimsPrincipal user, string urlPath);
        Task<bool> CanAddAsync(ClaimsPrincipal user, string urlPath);
        Task<bool> CanEditAsync(ClaimsPrincipal user, string urlPath);
        Task<bool> CanDeleteAsync(ClaimsPrincipal user, string urlPath);
        Task PreloadPermissionsAsync(int roleId);
        Task ClearPermissionsAsync(int roleId);
    }

    public class PermissionCacheModel
    {
        public bool CanView { get; set; }
        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }
    }

    public class PermissionService : IPermissionService
    {
        private readonly string _connectionString;
        private readonly ILogger<PermissionService> _logger;
        private readonly RedisCacheService _redisCacheService; // Use full namespace or add using
        private readonly List<string> _excludedPaths = new List<string>
        {
            "/",
            "/Dashboard",
            "/Logout",
            "/Error",
            "/CompanyLogin",
            "/AccessDenied"
        };

        public PermissionService(IConfiguration configuration, ILogger<PermissionService> logger, RedisCacheService redisCacheService)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _redisCacheService = redisCacheService;
        }

        public async Task PreloadPermissionsAsync(int roleId)
        {
            try
            {
                using var con = new NpgsqlConnection(_connectionString);
                await con.OpenAsync();

                string query = @"
                    SELECT s.UrlPath, rsa.CanView, rsa.CanAdd, rsa.CanEdit, rsa.CanDelete
                    FROM tblRoleScreenAccess rsa
                    JOIN tblScreen s ON rsa.ScreenId = s.ScreenId
                    WHERE rsa.RoleId = @RoleId AND s.IsActive = TRUE";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@RoleId", roleId);

                using var reader = await cmd.ExecuteReaderAsync();
                var permissions = new Dictionary<string, PermissionCacheModel>(StringComparer.OrdinalIgnoreCase);

                while (await reader.ReadAsync())
                {
                    string path = reader.GetString(0);
                    // Normalize path: ensure it starts with /
                    if (!path.StartsWith("/")) path = "/" + path;

                    var model = new PermissionCacheModel
                    {
                        CanView = reader.GetBoolean(1),
                        CanAdd = reader.GetBoolean(2),
                        CanEdit = reader.GetBoolean(3),
                        CanDelete = reader.GetBoolean(4)
                    };
                    permissions[path] = model;
                }

                // Store in Redis (1 hour expiration)
                string cacheKey = $"Permissions:{roleId}";
                await _redisCacheService.SetAsync(cacheKey, permissions, absolute: TimeSpan.FromHours(1));
                
                _logger.LogInformation("Permissions preloaded to cache for Role {RoleId}. Count: {Count}", roleId, permissions.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to preload permissions for Role {RoleId}", roleId);
            }
        }

        public async Task<bool> CanViewAsync(ClaimsPrincipal user, string urlPath)
        {
            return await CheckPermissionForUserAsync(user, urlPath, "CanView");
        }

        public async Task<bool> CanAddAsync(ClaimsPrincipal user, string urlPath)
        {
            return await CheckPermissionForUserAsync(user, urlPath, "CanAdd");
        }

        public async Task<bool> CanEditAsync(ClaimsPrincipal user, string urlPath)
        {
            return await CheckPermissionForUserAsync(user, urlPath, "CanEdit");
        }

        public async Task<bool> CanDeleteAsync(ClaimsPrincipal user, string urlPath)
        {
            return await CheckPermissionForUserAsync(user, urlPath, "CanDelete");
        }

        private async Task<bool> CheckPermissionForUserAsync(ClaimsPrincipal user, string urlPath, string permissionType)
        {
            // 1. Excluded pages — always allow, no logging needed
            if (_excludedPaths.Contains(urlPath, StringComparer.OrdinalIgnoreCase))
                return true;

            // 2. Admin / User role — full access, fast path (no logging per call)
            var roles = user.Claims
                .Where(c => c.Type == ClaimTypes.Role)
                .Select(c => c.Value)
                .ToList();

            bool isElevatedAccountsManager = roles.Contains("Accounts Manager");

            if (roles.Any(r => string.Equals(r, "Admin", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(r, "User", StringComparison.OrdinalIgnoreCase)))
            {
                // If this is an elevated Accounts Manager, only grant direct Admin access for report pages.
                // For other pages, fall through to check their standard employee role permissions.
                if (!isElevatedAccountsManager || urlPath.Contains("_Report", StringComparison.OrdinalIgnoreCase))
                {
                    return true;   // ← instant, no DB, no Redis, no log
                }
            }

            // 3. Employee / custom role — check permission dictionary
            var empRoleIdClaim = user.FindFirst("EmpRoleId");
            if (empRoleIdClaim != null && int.TryParse(empRoleIdClaim.Value, out int roleId))
            {
                return await CheckPermissionAsync(roleId, urlPath, permissionType);
            }

            _logger.LogWarning("User {User} has no valid EmpRoleId and is not Admin/User.", user.Identity?.Name);
            return false;
        }

        // ─────────────────────────────────────────────────────────────────────
        // TWO-LEVEL CACHE STRATEGY
        //  L1: Static ConcurrentDictionary — lives for the app process lifetime.
        //      Keyed by roleId. Survives across requests. Zero Redis round-trips
        //      after first load.
        //  L2: Redis / DistributedMemoryCache — populated on login, TTL 1 hour.
        //      L1 is re-populated from L2 on cache miss.
        //  L3: PostgreSQL DB — only hit when both L1 and L2 are cold (first login
        //      or after 1-hour Redis expiry).
        // ─────────────────────────────────────────────────────────────────────
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Dictionary<string, PermissionCacheModel>>
            _appCache = new();

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool>
            _loadingRoles = new();

        // Per-request flag: only load from L1/L2 once per HTTP request
        private bool _permissionsLoadedForRequest = false;
        private Dictionary<string, PermissionCacheModel>? _requestPermissions = null;

        public async Task ClearPermissionsAsync(int roleId)
        {
            string cacheKey = $"Permissions:{roleId}";
            await _redisCacheService.RemoveAsync(cacheKey);
            _appCache.TryRemove(roleId, out _);   // evict from L1 too
            _logger.LogInformation("Permissions cache cleared for Role {RoleId}.", roleId);
        }

        private async Task<bool> CheckPermissionAsync(int roleId, string urlPath, string permissionColumn)
        {
            string pathWithSlash = urlPath.StartsWith("/") ? urlPath : "/" + urlPath;

            // ── Load permission dictionary (at most once per request) ──────────
            if (!_permissionsLoadedForRequest)
            {
                _permissionsLoadedForRequest = true;

                // L1: static app-level cache (fastest — pure in-process RAM)
                if (!_appCache.TryGetValue(roleId, out _requestPermissions))
                {
                    // L2: Redis / DistributedMemoryCache
                    try
                    {
                        string cacheKey = $"Permissions:{roleId}";
                        _requestPermissions = await _redisCacheService.GetAsync<Dictionary<string, PermissionCacheModel>>(cacheKey);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Redis read error for Role {RoleId}.", roleId);
                    }

                    if (_requestPermissions == null)
                    {
                        // L3: DB — stampede protection
                        if (_loadingRoles.TryAdd(roleId, true))
                        {
                            try
                            {
                                _logger.LogInformation("Permission cache cold for Role {RoleId}. Loading from DB.", roleId);
                                await PreloadPermissionsAsync(roleId);
                            }
                            finally { _loadingRoles.TryRemove(roleId, out _); }
                        }
                        else
                        {
                            await Task.Delay(80); // wait for the other request to finish loading
                        }

                        try
                        {
                            _requestPermissions = await _redisCacheService.GetAsync<Dictionary<string, PermissionCacheModel>>($"Permissions:{roleId}");
                        }
                        catch { /* Redis still unavailable, fall through to DB check below */ }
                    }

                    // Promote to L1 so subsequent requests skip Redis entirely
                    if (_requestPermissions != null)
                        _appCache[roleId] = _requestPermissions;
                }
            }

            // ── Lookup in in-memory dict (no Redis, no DB) ────────────────────
            // CRITICAL: If the dict is loaded (even empty), it represents ALL permissions
            // for this role. A missing path means no permission — DO NOT fall to DB.
            if (_requestPermissions != null)
            {
                return _requestPermissions.TryGetValue(pathWithSlash, out var cached)
                    && GetPermissionFromModel(cached, permissionColumn);
            }

            // ── Fallback: direct DB ONLY if Redis was completely unavailable ──
            // This should almost never happen in production.
            var validColumns = new[] { "CanView", "CanAdd", "CanEdit", "CanDelete" };
            if (!validColumns.Contains(permissionColumn))
                throw new ArgumentException("Invalid permission column", nameof(permissionColumn));

            string pathWithoutSlash = urlPath.TrimStart('/');

            string query = $@"
                SELECT COUNT(1)
                FROM tblRoleScreenAccess rsa
                JOIN tblScreen s ON rsa.ScreenId = s.ScreenId
                WHERE rsa.RoleId = @RoleId 
                  AND (s.UrlPath = @PathWithSlash OR s.UrlPath = @PathWithoutSlash) 
                  AND rsa.{permissionColumn} = TRUE
                  AND s.IsActive = TRUE";

            using var con = new NpgsqlConnection(_connectionString);
            await con.OpenAsync();
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@RoleId", roleId);
            cmd.Parameters.AddWithValue("@PathWithSlash", pathWithSlash);
            cmd.Parameters.AddWithValue("@PathWithoutSlash", pathWithoutSlash);

            var count = (long)await cmd.ExecuteScalarAsync();
            bool allowed_db = count > 0;
            _logger.LogWarning("Permission fetched from DATABASE (Redis unavailable) for {Path} (RoleId: {RoleId}): {Allowed}",
                pathWithSlash, roleId, allowed_db);
            return allowed_db;
        }

        private bool GetPermissionFromModel(PermissionCacheModel perms, string permissionColumn)
        {
            return permissionColumn switch
            {
                "CanView" => perms.CanView,
                "CanAdd" => perms.CanAdd,
                "CanEdit" => perms.CanEdit,
                "CanDelete" => perms.CanDelete,
                _ => false
            };
        }
    }
}
