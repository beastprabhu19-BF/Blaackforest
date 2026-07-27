using System;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BigBakeryERP.Services.ERP
{
    public class PermissionService
    {
        private readonly string _connectionString;
        private readonly ILogger<PermissionService> _logger;

        public PermissionService(IConfiguration configuration, ILogger<PermissionService> logger)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _logger = logger;
        }

        /// <summary>
        /// Validates if a user has permission for a specific module and action.
        /// </summary>
        public async Task<bool> HasPermissionAsync(Guid userId, string moduleSlug, string action)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            string column = action.ToLower() switch
            {
                "view" => "CanView",
                "create" => "CanCreate",
                "edit" => "CanEdit",
                "delete" => "CanDelete",
                "approve" => "CanApprove",
                "lock" => "CanLock",
                "override" => "CanOverride",
                "export" => "CanExport",
                _ => throw new ArgumentException("Invalid action type")
            };

            string sql = $@"
        SELECT p.{column} 
        FROM app_permissions p
        JOIN app_modules m ON p.ModuleId = m.ModuleId
        JOIN app_roles r ON p.RoleId = r.RoleId
        JOIN ""Users"" u ON u.""EmpRoleId""::text = r.RoleCode OR u.""Role"" = r.RoleName
        WHERE u.""UserId"" = @uid AND m.ModuleSlug = @slug AND r.IsActive = TRUE";

            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("uid", userId);
            cmd.Parameters.AddWithValue("slug", moduleSlug);

            var result = await cmd.ExecuteScalarAsync();
            return result != null && (bool)result;
        }

        /// <summary>
        /// Validates permission and throws exception if denied.
        /// </summary>
        public async Task ValidateAsync(Guid userId, string moduleSlug, string action)
        {
            if (!await HasPermissionAsync(userId, moduleSlug, action))
            {
                _logger.LogWarning("Access Denied: User {UserId} attempted {Action} on {Module}", userId, action, moduleSlug);
                throw new UnauthorizedAccessException($"You do not have permission to {action} in {moduleSlug}.");
            }
        }

        /// <summary>
        /// Global Lock Enforcement - Checks if a record is locked.
        /// </summary>
        public async Task<bool> IsRecordLockedAsync(string entityType, string entityId)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            string sql = "SELECT COUNT(1) FROM Lock_Registry WHERE EntityType = @type AND EntityId = @id AND IsUnlocked = FALSE";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("type", entityType);
            cmd.Parameters.AddWithValue("id", entityId);

            return (long)await cmd.ExecuteScalarAsync() > 0;
        }

        /// <summary>
        /// Workflow Guardrail - Checks if a status transition is allowed or if it's read-only.
        /// </summary>
        public async Task<(bool allowed, bool isReadOnly)> CheckStatusRuleAsync(string moduleSlug, string fromStatus, string toStatus)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            string sql = @"
                SELECT IsAllowed, IsReadOnlyAfterTo 
                FROM App_Status_Rules 
                WHERE ModuleSlug = @slug AND FromStatus = @from AND ToStatus = @to";
            
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("slug", moduleSlug);
            cmd.Parameters.AddWithValue("from", fromStatus);
            cmd.Parameters.AddWithValue("to", toStatus);

            using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                return (reader.GetBoolean(0), reader.GetBoolean(1));
            }
            return (true, false); // Default allowed if no rule exists
        }

        /// <summary>
        /// Immutable Global Audit Logging
        /// </summary>
        public async Task LogAuditAsync(Guid userId, string moduleSlug, string action, object oldVal, object newVal, string remarks, string severity = "Info")
        {
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                string sql = @"
                    INSERT INTO Audit_Logs_Global (ModuleSlug, ActionType, UserId, UserName, UserRole, PreviousValue, NewValue, Remarks, Severity)
                    SELECT @slug, @act, @uid, u.""UserName"", r.RoleName, @old::jsonb, @new::jsonb, @rem, @sev
                    FROM ""Users"" u
                    JOIN App_Roles r ON u.""EmpRoleId""::text = r.RoleCode OR u.""Role"" = r.RoleName
                    WHERE u.""UserId"" = @uid";

                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("slug", moduleSlug);
                cmd.Parameters.AddWithValue("act", action);
                cmd.Parameters.AddWithValue("uid", userId);
                cmd.Parameters.AddWithValue("old", oldVal != null ? JsonConvert.SerializeObject(oldVal) : (object)DBNull.Value);
                cmd.Parameters.AddWithValue("new", newVal != null ? JsonConvert.SerializeObject(newVal) : (object)DBNull.Value);
                cmd.Parameters.AddWithValue("rem", remarks);
                cmd.Parameters.AddWithValue("sev", severity);

                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Global Audit Logging Failed");
            }
        }
    }
}
