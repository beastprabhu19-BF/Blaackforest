using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System.Security.Claims;
using System.Text.Json;

namespace BigBakeryERP.Pages
{
    public class OrderItemDetailDto
    {
        public string ItemName { get; set; }
        public decimal Qty { get; set; }
    }

    public class OrderWiseProductionRow
    {
        public string OrderNo { get; set; }
        public List<OrderItemDetailDto> ItemDetails { get; set; } = new();
        public string BookNo { get; set; }
        public string Branch { get; set; }
        public string OrderDate { get; set; }
        public string DeliveryDate { get; set; }
        public string DeliveryTime { get; set; }
        public string DeliveryStatus { get; set; }
    }

    public class OrderWiseProductionReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OrderWiseProductionReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> Branches { get; set; } = new();

        public OrderWiseProductionReportModel(IConfiguration configuration, ILogger<OrderWiseProductionReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/OrderWiseProduction_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchesAsync();
            return Page();
        }

        private async Task LoadBranchesAsync()
        {
            Branches = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            var userTenantId = User.FindFirst("TenantId")?.Value;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                Branches.Add(new SelectListItem { Value = "", Text = "All Branches" });
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName"";";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var tenantIdStr = reader.GetGuid(reader.GetOrdinal("TenantId")).ToString();
                    Branches.Add(new SelectListItem
                    {
                        Value = tenantIdStr,
                        Text = reader.GetString(reader.GetOrdinal("BranchName")),
                        Selected = (!string.IsNullOrEmpty(userTenantId) && userTenantId.Equals(tenantIdStr, StringComparison.OrdinalIgnoreCase))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches.");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] string branchTenantId,
            [FromForm] string status,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate,
            [FromForm] string dateType)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var reportRows = new List<OrderWiseProductionRow>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        o.orderno,
                        COALESCE(json_agg(json_build_object('ItemName', COALESCE(t.setnarration, ''), 'Qty', COALESCE(t.qty, 0.0))) FILTER (WHERE t.setnarration IS NOT NULL), '[]'::json) as item_details,
                        o.bookno,
                        bm.""BranchName"" as branch_name,
                        o.orderdate,
                        o.deliverydate,
                        o.deliverytime,
                        COALESCE(os.deliverstatus, 'Pending') as delivery_status
                    FROM tblorder o
                    LEFT JOIN tblordersummary os ON o.orderid = os.orderid
                    LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                    LEFT JOIN tbltransorder t ON o.orderid = t.orderid
                    WHERE o.""CompanyId"" = @CompanyId
                      AND o.pbranch = 'P'
                      AND (o.iscancel IS NULL OR o.iscancel != 1)
                ");

                if (dateType == "OrderDate")
                {
                    sqlBuilder.Append(" AND o.orderdate BETWEEN @FromDate AND @ToDate");
                }
                else
                {
                    sqlBuilder.Append(" AND o.deliverydate BETWEEN @FromDate AND @ToDate");
                }

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
                {
                    sqlBuilder.Append(@" AND o.""TenantId"" = @TenantId");
                }

                if (!string.IsNullOrEmpty(status) && status != "All")
                {
                    sqlBuilder.Append(@" AND COALESCE(os.deliverstatus, 'Pending') = @Status");
                }

                sqlBuilder.Append(@" 
                    GROUP BY o.orderid, o.orderno, o.bookno, bm.""BranchName"", o.orderdate, o.deliverydate, o.deliverytime, os.deliverstatus
                    ORDER BY o.deliverydate DESC, o.deliverytime DESC;
                ");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId2))
                {
                    cmd.Parameters.AddWithValue("@TenantId", tenantId2);
                }

                if (!string.IsNullOrEmpty(status) && status != "All")
                {
                    cmd.Parameters.AddWithValue("@Status", status);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var itemsJson = reader.IsDBNull(1) ? "[]" : reader.GetValue(1).ToString();
                    var items = JsonSerializer.Deserialize<List<OrderItemDetailDto>>(itemsJson) ?? new List<OrderItemDetailDto>();

                    reportRows.Add(new OrderWiseProductionRow
                    {
                        OrderNo = reader.IsDBNull(0) ? "" : reader.GetValue(0).ToString(),
                        ItemDetails = items,
                        BookNo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        Branch = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        OrderDate = reader.IsDBNull(4) ? "" : Convert.ToDateTime(reader[4]).ToString("dd/MMM/yyyy"),
                        DeliveryDate = reader.IsDBNull(5) ? "" : Convert.ToDateTime(reader[5]).ToString("dd/MMM/yyyy"),
                        DeliveryTime = reader.IsDBNull(6) ? "" : reader.GetString(6),
                        DeliveryStatus = reader.IsDBNull(7) ? "" : reader.GetString(7)
                    });
                }

                return new JsonResult(new { success = true, rows = reportRows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Order Wise Production Report.");
                return new JsonResult(new { success = false, message = "An error occurred while loading the report." });
            }
        }
    }
}
