using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Newtonsoft.Json;

namespace BigBakeryERP.Pages
{
    public class PermissionGovernanceModel : PageModel
    {
        private readonly string _connectionString;

        public PermissionGovernanceModel(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
        }

        public List<RoleModel> Roles { get; set; } = new();
        public List<ModuleModel> Modules { get; set; } = new();
        public List<PermissionMatrixRow> PermissionMatrix { get; set; } = new();
        public List<AuditLogModel> AuditLogs { get; set; } = new();

        [BindProperty]
        public RoleInput InputRole { get; set; } = new();

        public async Task OnGetAsync()
        {
            await LoadDataAsync();
        }

        public int TotalActions { get; set; }
        public int TotalHighRisks { get; set; }

        private async Task LoadDataAsync()
        {
            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            // 1. Load Roles
            using (var cmd = new NpgsqlCommand("SELECT RoleId, RoleName, RoleCode, RoleType, IsActive FROM App_Roles ORDER BY RoleId", conn))
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    Roles.Add(new RoleModel {
                        RoleId = reader.GetInt32(0),
                        RoleName = reader.GetString(1),
                        RoleCode = reader.GetString(2),
                        RoleType = reader.GetString(3),
                        IsActive = reader.GetBoolean(4)
                    });
                }
            }

            // 2. Load Modules
            using (var cmd = new NpgsqlCommand("SELECT ModuleId, ModuleName, ModuleSlug FROM App_Modules ORDER BY SortOrder", conn))
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    Modules.Add(new ModuleModel {
                        ModuleId = reader.GetInt32(0),
                        ModuleName = reader.GetString(1),
                        ModuleSlug = reader.GetString(2)
                    });
                }
            }

            // 3. Load Stats
            using (var cmd = new NpgsqlCommand("SELECT COUNT(*), COUNT(*) FILTER (WHERE Severity = 'High') FROM Audit_Logs_Global WHERE Timestamp::date = CURRENT_DATE", conn))
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                if (await reader.ReadAsync())
                {
                    TotalActions = reader.GetInt32(0);
                    TotalHighRisks = reader.GetInt32(1);
                }
            }

            // 4. Load Audit Logs (Top 20)
            using (var cmd = new NpgsqlCommand("SELECT EventId, ModuleSlug, ActionType, UserName, UserRole, Timestamp, Severity, Remarks FROM Audit_Logs_Global ORDER BY Timestamp DESC LIMIT 20", conn))
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    AuditLogs.Add(new AuditLogModel {
                        EventId = reader.GetInt64(0),
                        Module = reader.GetString(1),
                        Action = reader.GetString(2),
                        User = reader.IsDBNull(3) ? "System" : reader.GetString(3),
                        Role = reader.IsDBNull(4) ? "N/A" : reader.GetString(4),
                        Time = reader.GetDateTime(5).ToString("HH:mm:ss"),
                        Severity = reader.GetString(6),
                        Remarks = reader.GetString(7)
                    });
                }
            }
        }
        public async Task<IActionResult> OnGetPermissionsAsync(int roleId)
        {
            var matrix = new List<PermissionMatrixRow>();
            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            string sql = @"
                SELECT m.ModuleId, m.ModuleName, 
                       p.CanView, p.CanCreate, p.CanEdit, p.CanDelete, p.CanApprove, 
                       p.CanLock, p.CanOverride, p.CanExport, p.CanAudit
                FROM App_Modules m
                LEFT JOIN App_Permissions p ON m.ModuleId = p.ModuleId AND p.RoleId = @rid
                ORDER BY m.SortOrder";

            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("rid", roleId);

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                matrix.Add(new PermissionMatrixRow {
                    ModuleId = reader.GetInt32(0),
                    ModuleName = reader.GetString(1),
                    CanView = reader.IsDBNull(2) ? false : reader.GetBoolean(2),
                    CanCreate = reader.IsDBNull(3) ? false : reader.GetBoolean(3),
                    CanEdit = reader.IsDBNull(4) ? false : reader.GetBoolean(4),
                    CanDelete = reader.IsDBNull(5) ? false : reader.GetBoolean(5),
                    CanApprove = reader.IsDBNull(6) ? false : reader.GetBoolean(6),
                    CanLock = reader.IsDBNull(7) ? false : reader.GetBoolean(7),
                    CanOverride = reader.IsDBNull(8) ? false : reader.GetBoolean(8),
                    CanExport = reader.IsDBNull(9) ? false : reader.GetBoolean(9),
                    CanAudit = reader.IsDBNull(10) ? false : reader.GetBoolean(10)
                });
            }

            return new JsonResult(matrix);
        }

        public async Task<IActionResult> OnPostSavePermissionsAsync([FromBody] PermissionSaveRequest request)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            using var trans = await conn.BeginTransactionAsync();

            try {
                foreach (var row in request.Permissions)
                {
                    string sql = @"
                        INSERT INTO App_Permissions 
                        (RoleId, ModuleId, CanView, CanCreate, CanEdit, CanDelete, CanApprove, CanLock, CanOverride, CanExport, CanAudit)
                        VALUES (@rid, @mid, @v, @c, @e, @d, @a, @l, @o, @ex, @au)
                        ON CONFLICT (RoleId, ModuleId) DO UPDATE SET
                        CanView = EXCLUDED.CanView, CanCreate = EXCLUDED.CanCreate, CanEdit = EXCLUDED.CanEdit, 
                        CanDelete = EXCLUDED.CanDelete, CanApprove = EXCLUDED.CanApprove, CanLock = EXCLUDED.CanLock, 
                        CanOverride = EXCLUDED.CanOverride, CanExport = EXCLUDED.CanExport, CanAudit = EXCLUDED.CanAudit";
                    
                    using var cmd = new NpgsqlCommand(sql, conn, trans);
                    cmd.Parameters.AddWithValue("rid", request.RoleId);
                    cmd.Parameters.AddWithValue("mid", row.ModuleId);
                    cmd.Parameters.AddWithValue("v", row.CanView);
                    cmd.Parameters.AddWithValue("c", row.CanCreate);
                    cmd.Parameters.AddWithValue("e", row.CanEdit);
                    cmd.Parameters.AddWithValue("d", row.CanDelete);
                    cmd.Parameters.AddWithValue("a", row.CanApprove);
                    cmd.Parameters.AddWithValue("l", row.CanLock);
                    cmd.Parameters.AddWithValue("o", row.CanOverride);
                    cmd.Parameters.AddWithValue("ex", row.CanExport);
                    cmd.Parameters.AddWithValue("au", row.CanAudit);
                    await cmd.ExecuteNonQueryAsync();
                }
                await trans.CommitAsync();
                return new JsonResult(new { success = true });
            } catch (Exception ex) {
                await trans.RollbackAsync();
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // Models
        public class RoleModel {
            public int RoleId { get; set; }
            public string RoleName { get; set; }
            public string RoleCode { get; set; }
            public string RoleType { get; set; }
            public bool IsActive { get; set; }
        }

        public class ModuleModel {
            public int ModuleId { get; set; }
            public string ModuleName { get; set; }
            public string ModuleSlug { get; set; }
        }

        public class PermissionMatrixRow {
            public int ModuleId { get; set; }
            public string ModuleName { get; set; }
            public bool CanView { get; set; }
            public bool CanCreate { get; set; }
            public bool CanEdit { get; set; }
            public bool CanDelete { get; set; }
            public bool CanApprove { get; set; }
            public bool CanLock { get; set; }
            public bool CanOverride { get; set; }
            public bool CanExport { get; set; }
            public bool CanAudit { get; set; }
        }

        public class AuditLogModel {
            public long EventId { get; set; }
            public string Module { get; set; }
            public string Action { get; set; }
            public string User { get; set; }
            public string Role { get; set; }
            public string Time { get; set; }
            public string Severity { get; set; }
            public string Remarks { get; set; }
        }

        public class RoleInput {
            public string Name { get; set; }
            public string Type { get; set; }
        }

        public class PermissionSaveRequest {
            public int RoleId { get; set; }
            public List<PermissionMatrixRow> Permissions { get; set; }
        }
    }
}
