using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Rendering;
using BigBakeryERP.Api.Services;
using System.Text;
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class OrderVariant_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OrderVariant_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public List<SelectListItem> Branches { get; set; } = new List<SelectListItem>();
        public bool IsAdmin { get; set; } = false;

        public OrderVariant_ReportModel(IConfiguration configuration, ILogger<OrderVariant_ReportModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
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

        public async Task OnGetAsync()
        {
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";
            await LoadBranchesAsync();
        }

        private async Task LoadBranchesAsync()
        {
            Branches = new List<SelectListItem>();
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
                            Value = reader.GetGuid(reader.GetOrdinal("TenantId")).ToString(),
                            Text = reader.GetString(reader.GetOrdinal("BranchName"))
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
                            Value = reader.GetGuid(reader.GetOrdinal("TenantId")).ToString(),
                            Text = reader.GetString(reader.GetOrdinal("BranchName")),
                            Selected = true
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches.");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] string branchTenantId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            // Security: Non-admins only see their own branch
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            if (role != "Admin")
            {
                branchTenantId = User.FindFirst("TenantId")?.Value;
            }

            var reportRows = new List<dynamic>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // SQL Query to aggregate orders by flavor and qty (variant)
                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        c.""category"" as CategoryName,
                        f.flavourname as FlavourName, 
                        t.qty as Variant, 
                        COUNT(t.transid) as SaleCount,
                        SUM(t.qty) as TotalWeight
                    FROM tbltransorder t
                    JOIN tblorder o ON t.orderid = o.orderid
                    LEFT JOIN tblflavourmaster f ON t.flavour = f.flavourid
                    LEFT JOIN tblcategory c ON (CASE WHEN t.categoryid ~ '^[0-9]+$' THEN CAST(t.categoryid AS INTEGER) ELSE NULL END) = c.""categoryid""
                    WHERE t.""CompanyId"" = @CompanyId 
                      AND t.cattype = 'Order Item'
                      AND o.orderdate BETWEEN @FromDate AND @ToDate
                      AND o.status != 'Deleted'
                ");

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tid))
                {
                    sqlBuilder.Append(@" AND o.""TenantId"" = @TenantId");
                }

                sqlBuilder.Append(@" GROUP BY c.""category"", f.flavourname, t.qty ORDER BY c.""category"", f.flavourname, t.qty;");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tid2))
                {
                    cmd.Parameters.AddWithValue("@TenantId", tid2);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    reportRows.Add(new
                    {
                        category = reader.IsDBNull(0) ? "N/A" : reader.GetString(0),
                        flavour = reader.IsDBNull(1) ? "N/A" : reader.GetString(1),
                        variant = Convert.ToDecimal(reader["Variant"]),
                        saleCount = Convert.ToInt64(reader["SaleCount"]),
                        totalWeight = Convert.ToDecimal(reader["TotalWeight"])
                    });
                }

                // Calculate Variant-wise summary (e.g., total kgs for 0.5, 1.0, etc)
                var variantSummary = reportRows
                    .GroupBy(r => (decimal)r.variant)
                    .Select(g => new {
                        variant = g.Key,
                        totalCount = g.Sum(x => (long)x.saleCount),
                        totalWeight = g.Sum(x => (decimal)x.totalWeight)
                    })
                    .OrderBy(x => x.variant)
                    .ToList();

                return new JsonResult(new
                {
                    success = true,
                    rows = reportRows,
                    summary = variantSummary,
                    info = $"Order Variant Report from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy}"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Order Variant Report.");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }
    }
}
