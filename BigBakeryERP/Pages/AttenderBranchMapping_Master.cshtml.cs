using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class AttenderBranchMapping_MasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<AttenderBranchMapping_MasterModel> _logger;
        private readonly IPermissionService _permissionService;

        public AttenderBranchMapping_MasterModel(IConfiguration configuration, ILogger<AttenderBranchMapping_MasterModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _permissionService = permissionService;
        }

        public List<SelectListItem> Branches { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/AttenderBranchMapping_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await InitializeSchemaAsync();
            await LoadBranchesAsync();

            return Page();
        }

        private async Task InitializeSchemaAsync()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    CREATE TABLE IF NOT EXISTS public.tblattenderbranchmapping (
                        ""MappingId"" SERIAL PRIMARY KEY,
                        ""AttId"" INTEGER NOT NULL,
                        ""TenantId"" UUID NOT NULL,
                        ""CompanyId"" UUID NOT NULL,
                        ""CreatedDate"" TIMESTAMP DEFAULT NOW()
                    );";
                using var cmd = new NpgsqlCommand(sql, con);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error initializing tblattenderbranchmapping schema.");
            }
        }

        private async Task LoadBranchesAsync()
        {
            var companyId = GetCompanyId();
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"
                SELECT ""TenantId"", ""BranchName"" 
                FROM public.tblbranchmaster 
                WHERE ""CompanyId"" = @CompanyId 
                ORDER BY ""BranchName""";
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Branches.Add(new SelectListItem
                {
                    Value = reader[0].ToString(),
                    Text = reader[1].ToString()
                });
            }
        }

        public async Task<JsonResult> OnGetAttendersForBranchAsync(Guid branchId)
        {
            var companyId = GetCompanyId();
            var list = new List<object>();

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT 
                        a.""attid"", 
                        COALESCE(a.""code"", '') as code, 
                        COALESCE(a.""name"", '') as name,
                        CASE WHEN abm.""MappingId"" IS NOT NULL THEN TRUE ELSE FALSE END as ismapped
                    FROM public.tblattender a
                    LEFT JOIN public.tblattenderbranchmapping abm 
                        ON a.""attid"" = abm.""AttId"" AND abm.""TenantId"" = @BranchId
                    WHERE a.""CompanyId"" = @CompanyId AND a.""isactive"" = true
                    ORDER BY ismapped DESC, name ASC";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@BranchId", branchId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    list.Add(new
                    {
                        attId = reader.GetInt32(0),
                        code = reader.GetString(1),
                        name = reader.GetString(2),
                        isMapped = reader.GetBoolean(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting attenders for branch {BranchId}.", branchId);
            }

            return new JsonResult(list);
        }

        public async Task<JsonResult> OnPostToggleMappingAsync(int attId, Guid branchId, bool mapped)
        {
            var companyId = GetCompanyId();
            if (attId <= 0 || branchId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Invalid input data." });
            }

            if (mapped)
            {
                if (!await _permissionService.CanAddAsync(User, "/AttenderBranchMapping_Master"))
                {
                    return new JsonResult(new { success = false, message = "Permission denied." });
                }

                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    await con.OpenAsync();

                    // Check duplicate
                    const string checkSql = @"
                        SELECT COUNT(1) 
                        FROM public.tblattenderbranchmapping 
                        WHERE ""AttId"" = @AttId AND ""TenantId"" = @BranchId AND ""CompanyId"" = @CompId";
                    using (var checkCmd = new NpgsqlCommand(checkSql, con))
                    {
                        checkCmd.Parameters.AddWithValue("@AttId", attId);
                        checkCmd.Parameters.AddWithValue("@BranchId", branchId);
                        checkCmd.Parameters.AddWithValue("@CompId", companyId);
                        var count = Convert.ToInt32(await checkCmd.ExecuteScalarAsync());
                        if (count > 0)
                        {
                            return new JsonResult(new { success = true, message = "Already mapped." });
                        }
                    }

                    // Insert
                    const string insertSql = @"
                        INSERT INTO public.tblattenderbranchmapping (""AttId"", ""TenantId"", ""CompanyId"")
                        VALUES (@AttId, @BranchId, @CompId)";
                    using (var insertCmd = new NpgsqlCommand(insertSql, con))
                    {
                        insertCmd.Parameters.AddWithValue("@AttId", attId);
                        insertCmd.Parameters.AddWithValue("@BranchId", branchId);
                        insertCmd.Parameters.AddWithValue("@CompId", companyId);
                        await insertCmd.ExecuteNonQueryAsync();
                    }

                    return new JsonResult(new { success = true, message = "Attender mapped to branch successfully." });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error mapping attender {AttId} to branch {BranchId}", attId, branchId);
                    return new JsonResult(new { success = false, message = ex.Message });
                }
            }
            else
            {
                if (!await _permissionService.CanDeleteAsync(User, "/AttenderBranchMapping_Master"))
                {
                    return new JsonResult(new { success = false, message = "Permission denied." });
                }

                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    await con.OpenAsync();
                    const string deleteSql = @"
                        DELETE FROM public.tblattenderbranchmapping 
                        WHERE ""AttId"" = @AttId AND ""TenantId"" = @BranchId AND ""CompanyId"" = @CompId";
                    using var cmd = new NpgsqlCommand(deleteSql, con);
                    cmd.Parameters.AddWithValue("@AttId", attId);
                    cmd.Parameters.AddWithValue("@BranchId", branchId);
                    cmd.Parameters.AddWithValue("@CompId", companyId);
                    await cmd.ExecuteNonQueryAsync();

                    return new JsonResult(new { success = true, message = "Attender unmapped from branch successfully." });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error unmapping attender {AttId} from branch {BranchId}", attId, branchId);
                    return new JsonResult(new { success = false, message = ex.Message });
                }
            }
        }

        private Guid GetCompanyId() => Guid.TryParse(User.FindFirst("CompanyId")?.Value, out var g) ? g : Guid.Empty;
    }
}
