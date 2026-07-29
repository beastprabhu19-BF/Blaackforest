using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Data;
using System.Security.Claims;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Newtonsoft.Json;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class FinalSettlementPendingOrders_ReportModel : PageModel
    {
        private readonly string _connectionString;
        private readonly ILogger<FinalSettlementPendingOrders_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public FinalSettlementPendingOrders_ReportModel(
            IConfiguration configuration,
            ILogger<FinalSettlementPendingOrders_ReportModel> logger,
            ITenantAccessor tenantAccessor,
            IPermissionService permissionService)
        {
            _connectionString = configuration.GetConnectionString("MainDb") ?? "";
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Today;

        public List<BranchOption> Branches { get; set; } = new();
        public bool IsAdmin { get; set; }

        public class BranchOption
        {
            public Guid TenantId { get; set; }
            public string BranchName { get; set; } = "";
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId") ?? User.FindFirst("companyid");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId) && companyId != Guid.Empty)
            {
                return companyId;
            }
            return _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        }

        private bool IsUserAdmin()
        {
            var roleClaim = User.FindFirst(ClaimTypes.Role)?.Value 
                         ?? User.FindFirst("Role")?.Value 
                         ?? User.FindFirst("role")?.Value;

            return User.IsInRole("Admin") 
                || User.IsInRole("SuperAdmin") 
                || string.Equals(roleClaim, "Admin", StringComparison.OrdinalIgnoreCase) 
                || string.Equals(roleClaim, "SuperAdmin", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/FinalSettlementPendingOrders_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            IsAdmin = IsUserAdmin();

            await LoadBranches();
            return Page();
        }

        private async Task LoadBranches()
        {
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                await using var con = new NpgsqlConnection(_connectionString);
                await con.OpenAsync();

                const string sql = @"
                    SELECT ""TenantId"", ""BranchName""
                    FROM public.tblbranchmaster
                    WHERE ""CompanyId"" = @CompanyId AND COALESCE(isactive, true) = true
                    ORDER BY ""BranchName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Branches.Add(new BranchOption
                    {
                        TenantId = reader.GetGuid(0),
                        BranchName = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches for Pending Orders Audit Report");
            }
        }

        public async Task<IActionResult> OnGetReportDataAsync(DateTime fromDate, DateTime toDate, Guid? selectedBranchId)
        {
            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;
                if (!tenantId.HasValue || tenantId == Guid.Empty)
                {
                    var tClaim = User.FindFirst("TenantId");
                    if (tClaim != null && Guid.TryParse(tClaim.Value, out var guidT)) tenantId = guidT;
                }

                bool isAdmin = IsUserAdmin();

                Guid? filterTenantId = null;
                if (isAdmin)
                {
                    if (selectedBranchId.HasValue && selectedBranchId.Value != Guid.Empty)
                    {
                        filterTenantId = selectedBranchId.Value;
                    }
                }
                else
                {
                    filterTenantId = tenantId ?? Guid.Empty;
                }

                await using var con = new NpgsqlConnection(_connectionString);
                await con.OpenAsync();

                // Ensure table exists
                await using (var createCmd = new NpgsqlCommand(@"
                    CREATE TABLE IF NOT EXISTS public.tblfinalsettlement_audit (
                        auditid SERIAL PRIMARY KEY,
                        settlementdate DATE NOT NULL,
                        attempted_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                        attempted_by VARCHAR(100),
                        tenantid UUID NOT NULL,
                        companyid UUID NOT NULL,
                        unpaid_count INT,
                        unpaid_total_balance NUMERIC(18,2),
                        orders_snapshot JSONB
                    );
                    DO $$ 
                    BEGIN 
                        IF NOT EXISTS (
                            SELECT 1 FROM pg_constraint WHERE conname = 'uq_settlement_audit_date_tenant'
                        ) THEN
                            ALTER TABLE public.tblfinalsettlement_audit ADD CONSTRAINT uq_settlement_audit_date_tenant UNIQUE (settlementdate, tenantid);
                        END IF;
                    EXCEPTION WHEN OTHERS THEN END $$;", con))
                {
                    await createCmd.ExecuteNonQueryAsync();
                }

                string sql = @"
                    SELECT 
                        a.auditid,
                        a.settlementdate,
                        a.attempted_at,
                        COALESCE(a.attempted_by, 'Attender') as attempted_by,
                        COALESCE(b.""BranchName"", 'Store') as branchname,
                        a.unpaid_count,
                        a.unpaid_total_balance,
                        a.orders_snapshot::text
                    FROM public.tblfinalsettlement_audit a
                    LEFT JOIN public.tblbranchmaster b ON a.tenantid = b.""TenantId""
                    WHERE a.companyid = @CompanyId
                      AND a.settlementdate BETWEEN @FromDate AND @ToDate";

                if (filterTenantId.HasValue && filterTenantId.Value != Guid.Empty)
                {
                    sql += " AND a.tenantid = @TenantId";
                }

                sql += " ORDER BY a.attempted_at DESC;";

                var auditLogs = new List<object>();

                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                    cmd.Parameters.AddWithValue("@ToDate", toDate.Date);
                    if (filterTenantId.HasValue && filterTenantId.Value != Guid.Empty)
                    {
                        cmd.Parameters.AddWithValue("@TenantId", filterTenantId.Value);
                    }

                    await using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        string snapshotJson = rdr.IsDBNull(7) ? "" : rdr.GetString(7);
                        object? ordersList = null;
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(snapshotJson))
                            {
                                ordersList = JsonConvert.DeserializeObject<List<Dictionary<string, object>>>(snapshotJson);
                            }
                        }
                        catch { }

                        auditLogs.Add(new
                        {
                            auditId = rdr.GetInt32(0),
                            settlementDate = rdr.GetDateTime(1).ToString("dd-MMM-yyyy"),
                            attemptedAt = rdr.GetDateTime(2).ToString("dd-MMM-yyyy hh:mm:ss tt"),
                            attemptedBy = rdr.GetString(3),
                            branchName = rdr.GetString(4),
                            unpaidCount = rdr.GetInt32(5),
                            unpaidTotalBalance = rdr.GetDecimal(6),
                            orders = ordersList
                        });
                    }
                }

                return new JsonResult(new { success = true, logs = auditLogs });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching pending orders audit report data");
                return new JsonResult(new { success = false, message = "Error fetching report data: " + ex.Message });
            }
        }
    }
}
