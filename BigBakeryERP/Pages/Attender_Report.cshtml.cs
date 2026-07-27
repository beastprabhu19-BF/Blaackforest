using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.Text;

namespace BigBakeryERP.Pages
{
    public class AttenderReportRow
    {
        public int AttId { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string BranchName { get; set; }
        public int BillsCount { get; set; }
        public decimal BillsAmount { get; set; }
        public int OrdersCount { get; set; }
        public decimal OrdersAmount { get; set; }
        public decimal TotalAmount { get; set; }
    }

    public class AttenderLookupItem
    {
        public string Value { get; set; }
        public string Text { get; set; }
        public string TenantId { get; set; }
    }

    public class AttenderReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<AttenderReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> Branches { get; set; } = new();
        public List<AttenderLookupItem> Attenders { get; set; } = new();
        public bool IsAdmin { get; set; }

        public AttenderReportModel(IConfiguration configuration, ILogger<AttenderReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/Attender_Report"))
            {
                return Forbid();
            }

            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchesAsync();
            await LoadAttendersAsync();

            return Page();
        }

        private async Task LoadBranchesAsync()
        {
            Branches.Clear();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            var userTenantId = User.FindFirst("TenantId")?.Value;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (role == "Admin")
                {
                    Branches.Add(new SelectListItem { Value = "", Text = "All Branches" });
                    const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName"";";
                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        Branches.Add(new SelectListItem
                        {
                            Value = reader.GetGuid(0).ToString(),
                            Text = reader.GetString(1)
                        });
                    }
                }
                else if (!string.IsNullOrEmpty(userTenantId) && Guid.TryParse(userTenantId, out var tenantId))
                {
                    const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId;";
                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Branches.Add(new SelectListItem
                        {
                            Value = reader.GetGuid(0).ToString(),
                            Text = reader.GetString(1),
                            Selected = true
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches for Attender Report");
            }
        }

        private async Task LoadAttendersAsync()
        {
            Attenders.Clear();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Select distinct codes, aggregate names and TenantIds
                const string sql = @"
                    SELECT 
                        a.code, 
                        MAX(a.name) AS name,
                        string_agg(DISTINCT m.""TenantId""::text, ',') AS tenants
                    FROM tblattender a
                    LEFT JOIN public.tblattenderbranchmapping m ON a.attid = m.""AttId""
                    WHERE a.""CompanyId"" = @CompanyId AND a.isactive = true AND a.code IS NOT NULL AND a.code != ''
                    GROUP BY a.code
                    ORDER BY name;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string code = reader.GetString(0);
                    string name = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    string tenantsStr = reader.IsDBNull(2) ? "" : reader.GetString(2);

                    Attenders.Add(new AttenderLookupItem
                    {
                        Value = code,
                        Text = $"{code} - {name}",
                        TenantId = tenantsStr
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading attenders lookup for Attender Report");
            }
        }

        public async Task<JsonResult> OnGetReportDataAsync(string branchTenantId, string attCode, string fromDate, string toDate, bool branchBreakdown)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            // Ensure non-admin users can only query their own branch
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            bool allBranches = false;

            if (role != "Admin")
            {
                var userTenantId = User.FindFirst("TenantId")?.Value;
                branchTenantId = userTenantId;
                allBranches = false;
            }
            else
            {
                allBranches = string.IsNullOrEmpty(branchTenantId);
            }

            DateTime start = DateTime.TryParse(fromDate, out var s) ? s.Date : DateTime.Today;
            DateTime end = DateTime.TryParse(toDate, out var e) ? e.Date.AddDays(1).AddSeconds(-1) : DateTime.Today.AddDays(1).AddSeconds(-1);

            var reportRows = new List<AttenderReportRow>();
            string selectedBranchName = allBranches ? "All Branches" : "All Branches";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                Guid? parsedBranchId = null;
                if (!allBranches && !string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
                {
                    parsedBranchId = tenantId;
                    
                    // Fetch actual branch name
                    const string branchNameSql = @"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                    await using (var branchCmd = new NpgsqlCommand(branchNameSql, con))
                    {
                        branchCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        branchCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var bName = await branchCmd.ExecuteScalarAsync();
                        if (bName != null) selectedBranchName = bName.ToString();
                    }
                }
                else if (allBranches)
                {
                    selectedBranchName = "All Branches";
                }

                // Dynamic SQL pieces
                string branchFilterSales = parsedBranchId.HasValue ? @"AND ""TenantId"" = @TenantId" : "";
                string branchFilterOrder = parsedBranchId.HasValue ? @"AND ""TenantId"" = @TenantId" : "";
                string branchFilterAttender = parsedBranchId.HasValue ? @"AND m.""TenantId"" = @TenantId" : "";
                string attenderFilter = !string.IsNullOrEmpty(attCode) ? "AND a.code = @AttCode" : "";

                string query = "";
                if (branchBreakdown)
                {
                    query = $@"
                        SELECT 
                            MAX(a.attid) AS attid,
                            a.code,
                            MAX(a.name) AS name,
                            b.""BranchName"" AS BranchName,
                            COALESCE(SUM(s.bills_count), 0)::int AS bills_count,
                            COALESCE(SUM(s.bills_amount), 0) AS bills_amount,
                            COALESCE(SUM(o.orders_count), 0)::int AS orders_count,
                            COALESCE(SUM(o.orders_amount), 0) AS orders_amount,
                            (COALESCE(SUM(s.bills_amount), 0) + COALESCE(SUM(o.orders_amount), 0)) AS total_amount
                        FROM public.tblattender a
                        JOIN public.tblattenderbranchmapping m ON a.attid = m.""AttId""
                        JOIN public.tblbranchmaster b ON m.""TenantId"" = b.""TenantId""
                        LEFT JOIN (
                            SELECT 
                                attid, 
                                COUNT(salesid) AS bills_count, 
                                SUM(total) AS bills_amount
                            FROM public.tblsales
                            WHERE ""CompanyId"" = @CompanyId 
                              AND billdate BETWEEN @FromDate AND @ToDate
                              AND (cancelstatus = false OR cancelstatus IS NULL)
                              {branchFilterSales}
                            GROUP BY attid
                        ) s ON a.attid = s.attid
                        LEFT JOIN (
                            SELECT 
                                ordertakenbyid, 
                                COUNT(orderid) AS orders_count, 
                                SUM(total) AS orders_amount
                            FROM public.tblorder
                            WHERE ""CompanyId"" = @CompanyId 
                              AND orderdate BETWEEN @FromDate AND @ToDate
                              AND LOWER(COALESCE(status, '')) NOT IN ('cancelled', 'canceled')
                              {branchFilterOrder}
                            GROUP BY ordertakenbyid
                        ) o ON a.attid = o.ordertakenbyid
                        WHERE a.""CompanyId"" = @CompanyId
                          AND a.code IS NOT NULL AND a.code != ''
                          {branchFilterAttender}
                          {attenderFilter}
                        GROUP BY a.code, b.""BranchName""
                        ORDER BY total_amount DESC, a.code ASC, name ASC;";
                }
                else
                {
                    query = $@"
                        SELECT 
                            MAX(a.attid) AS attid,
                            a.code,
                            MAX(a.name) AS name,
                            CASE WHEN COUNT(DISTINCT b.""BranchName"") > 1 THEN 'Multiple Branches' ELSE MAX(b.""BranchName"") END AS BranchName,
                            COALESCE(SUM(s.bills_count), 0)::int AS bills_count,
                            COALESCE(SUM(s.bills_amount), 0) AS bills_amount,
                            COALESCE(SUM(o.orders_count), 0)::int AS orders_count,
                            COALESCE(SUM(o.orders_amount), 0) AS orders_amount,
                            (COALESCE(SUM(s.bills_amount), 0) + COALESCE(SUM(o.orders_amount), 0)) AS total_amount
                        FROM public.tblattender a
                        JOIN public.tblattenderbranchmapping m ON a.attid = m.""AttId""
                        JOIN public.tblbranchmaster b ON m.""TenantId"" = b.""TenantId""
                        LEFT JOIN (
                            SELECT 
                                attid, 
                                COUNT(salesid) AS bills_count, 
                                SUM(total) AS bills_amount
                            FROM public.tblsales
                            WHERE ""CompanyId"" = @CompanyId 
                              AND billdate BETWEEN @FromDate AND @ToDate
                              AND (cancelstatus = false OR cancelstatus IS NULL)
                              {branchFilterSales}
                            GROUP BY attid
                        ) s ON a.attid = s.attid
                        LEFT JOIN (
                            SELECT 
                                ordertakenbyid, 
                                COUNT(orderid) AS orders_count, 
                                SUM(total) AS orders_amount
                            FROM public.tblorder
                            WHERE ""CompanyId"" = @CompanyId 
                              AND orderdate BETWEEN @FromDate AND @ToDate
                              AND LOWER(COALESCE(status, '')) NOT IN ('cancelled', 'canceled')
                              {branchFilterOrder}
                            GROUP BY ordertakenbyid
                        ) o ON a.attid = o.ordertakenbyid
                        WHERE a.""CompanyId"" = @CompanyId
                          AND a.code IS NOT NULL AND a.code != ''
                          {branchFilterAttender}
                          {attenderFilter}
                        GROUP BY a.code
                        ORDER BY total_amount DESC, name ASC;";
                }

                await using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", start);
                cmd.Parameters.AddWithValue("@ToDate", end);

                if (parsedBranchId.HasValue)
                {
                    cmd.Parameters.AddWithValue("@TenantId", parsedBranchId.Value);
                }

                if (!string.IsNullOrEmpty(attCode))
                {
                    cmd.Parameters.AddWithValue("@AttCode", attCode);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    reportRows.Add(new AttenderReportRow
                    {
                        AttId = reader.GetInt32(0),
                        Code = reader.GetString(1),
                        Name = reader.GetString(2),
                        BranchName = reader.GetString(3),
                        BillsCount = reader.GetInt32(4),
                        BillsAmount = Math.Round(reader.GetDecimal(5), 2),
                        OrdersCount = reader.GetInt32(6),
                        OrdersAmount = Math.Round(reader.GetDecimal(7), 2),
                        TotalAmount = Math.Round(reader.GetDecimal(8), 2)
                    });
                }

                return new JsonResult(new
                {
                    success = true,
                    rows = reportRows,
                    storeInfo = $"Store : {selectedBranchName} - Attender Report from {start:dd/MM/yyyy} to {end:dd/MM/yyyy}"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating attender report");
                return new JsonResult(new { success = false, message = "An error occurred while generating the report: " + ex.Message });
            }
        }
    }
}
