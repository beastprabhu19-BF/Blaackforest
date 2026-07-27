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

namespace BigBakeryERP.Pages
{
    public class StockReturnReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockReturnReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> ReasonList { get; set; } = new();
        public List<SelectListItem> BranchList { get; set; } = new();

        public StockReturnReportModel(IConfiguration configuration, ILogger<StockReturnReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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

        public bool IsAdmin { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockReturn_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }
            
            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadReasonsAsync();
            await LoadBranchesAsync();
            return Page();
        }

        private async Task LoadReasonsAsync()
        {
            ReasonList = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                const string sql = @"SELECT reasonid, reason FROM tblreturnreason ORDER BY reason";
                
                await using var cmd = new NpgsqlCommand(sql, con);
                
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ReasonList.Add(new SelectListItem
                    {
                        Value = reader["reasonid"].ToString(),
                        Text = reader["reason"].ToString()
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading reasons.");
            }
        }

        private async Task LoadBranchesAsync()
        {
            BranchList = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;
            
            if (IsAdmin)
            {
                BranchList.Add(new SelectListItem { Value = "", Text = "All Branches" });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                string sql;
                if (IsAdmin)
                {
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"CompanyId\" = @CompanyId ORDER BY \"BranchName\"";
                }
                else
                {
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"TenantId\" = @TenantId AND \"CompanyId\" = @CompanyId";
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                
                if (!IsAdmin)
                {
                    var userTenantId = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(userTenantId, out Guid tid))
                    {
                        cmd.Parameters.AddWithValue("@TenantId", tid);
                    }
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var item = new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    };

                    if (!IsAdmin)
                    {
                        item.Selected = true;
                        // Frontend might need binding, but for AJAX report generation we rely on form submit or override
                    }

                    BranchList.Add(item);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branch list");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] int reasonId,
            [FromForm] Guid? branchId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            bool isAdmin = role == "Admin";

            // Security: Enforce BranchId for Non-Admins
            if (!isAdmin)
            {
                 var userTenantId = User.FindFirst("TenantId")?.Value;
                 if (Guid.TryParse(userTenantId, out Guid tid))
                 {
                     branchId = tid;
                 }
            }

            var reportRows = new List<dynamic>();
            var sqlBuilder = new StringBuilder();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string selectedBranchName = "All Branches";
            if (branchId.HasValue)
            {
                using (var cmdName = new NpgsqlCommand(@"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @Tid", con))
                {
                    cmdName.Parameters.AddWithValue("@Tid", branchId.Value);
                    var bRes = await cmdName.ExecuteScalarAsync();
                    if (bRes != null) selectedBranchName = bRes.ToString();
                }
            }
            string storeInfo = $"Store : {selectedBranchName} - Stock Return Report from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";
            
            sqlBuilder.Append(@"
                SELECT 
                    h.retdate,
                    c.category,
                    i.itemname,
                    d.quantity as qty,
                    d.amount,
                    r.reason,
                    COALESCE(h.notes, '') AS notes,
                    h.name,
                    b.""BranchName""
                FROM tblstockreturn h
                JOIN tbltransstockreturn d ON h.retno = d.retno
                JOIN tblitems i ON d.stockid::int = i.itemid
                LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                LEFT JOIN tblreturnreason r ON h.reasonid = r.reasonid
                LEFT JOIN tblbranchmaster b ON h.""TenantId"" = b.""TenantId""
                WHERE h.""CompanyId"" = @CompanyId
                  AND h.retdate >= @FromDate 
                  AND h.retdate <= @ToDate
            ");

            if (reasonId > 0)
            {
                sqlBuilder.Append(@" AND h.reasonid = @ReasonId");
            }

            if (branchId.HasValue)
            {
                sqlBuilder.Append(@" AND h.""TenantId"" = @BranchId");
            }

            sqlBuilder.Append(@" ORDER BY h.retdate DESC, h.retno");

            await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date); 
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));
            
            if (reasonId > 0)
            {
                cmd.Parameters.AddWithValue("@ReasonId", reasonId);
            }

            if (branchId.HasValue)
            {
                cmd.Parameters.AddWithValue("@BranchId", branchId.Value);
            }

            decimal totalAmount = 0;

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    decimal amount = Convert.ToDecimal(reader["amount"]);
                    totalAmount += amount;

                    reportRows.Add(new
                    {
                        date = Convert.ToDateTime(reader["retdate"]).ToString("dd/MMM/yy"),
                        group = reader["category"].ToString(),
                        item = reader["itemname"].ToString(),
                        qty = Convert.ToDecimal(reader["qty"]).ToString("0.##"),
                        amount = amount.ToString("0.00"),
                        reason = reader["reason"].ToString(),
                        notes = reader["notes"]?.ToString() ?? "",
                        name = reader["name"].ToString(),
                        branch = reader["BranchName"].ToString()
                    });
                }

                return new JsonResult(new { success = true, rows = reportRows, total = totalAmount.ToString("0.00"), storeInfo = storeInfo });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Stock Return Report.");
                if (ex.Message.Contains("relation") && ex.Message.Contains("tbltransstockreturn")) {
                     return new JsonResult(new { success = false, message = "System Error: Detail table 'tbltransstockreturn' not found. Please contact support." });
                }
                return new JsonResult(new { success = false, message = "An error occurred. " + ex.Message });
            }
        }
    }
}
