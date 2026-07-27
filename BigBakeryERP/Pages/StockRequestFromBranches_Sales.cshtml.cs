using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class StockRequestFromBranchesSalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockRequestFromBranchesSalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public StockRequestFromBranchesSalesModel(IConfiguration configuration, ILogger<StockRequestFromBranchesSalesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<BranchRequestSummary> ReceivedRequests { get; set; } = new();
        public List<SelectListItem> SourceBranches { get; set; } = new();

        [BindProperty(SupportsGet = true)] public DateTime SelectDate { get; set; } = DateTime.Today;
        [BindProperty(SupportsGet = true)] public string SelectBranch { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromBranches_Sales"))
                return RedirectToPage("/AccessDenied");

            var branchType = User.FindFirst("BranchType")?.Value;
            if (string.Equals(branchType, "Franchise", StringComparison.OrdinalIgnoreCase))
                return RedirectToPage("/AccessDenied");

            await LoadBranchesAsync();
            await LoadReceivedRequestsAsync();
            return Page();
        }

        private async Task LoadBranchesAsync()
        {
            var companyId = _tenantAccessor.Current?.CompanyId;
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @Cid ORDER BY ""BranchName""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId ?? Guid.Empty);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) SourceBranches.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1) });
            } catch { }
        }

        private async Task LoadReceivedRequestsAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return;
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT r.requestid, r.requestno, r.requestdate, r.status, r.total_qty, b.""BranchName"", r.createdby
                    FROM public.tblbranchtobranchrequest r
                    JOIN public.tblbranchmaster b ON r.from_tenantid = b.""TenantId""
                    WHERE r.to_tenantid = @Tid AND r.requestdate::date = @Date";

                if (!string.IsNullOrEmpty(SelectBranch)) sql += " AND r.from_tenantid = @FromId";
                sql += " ORDER BY r.requestdate DESC";

                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@Tid", tenantId);
                    cmd.Parameters.AddWithValue("@Date", SelectDate);
                    if (!string.IsNullOrEmpty(SelectBranch)) cmd.Parameters.AddWithValue("@FromId", Guid.Parse(SelectBranch));

                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        ReceivedRequests.Add(new BranchRequestSummary {
                            RequestId = reader.GetInt32(0), 
                            RequestNo = reader.GetString(1), 
                            Date = reader.GetDateTime(2),
                            Status = reader.GetString(3), 
                            Qty = reader.GetDecimal(4), 
                            BranchName = reader.GetString(5),
                            CreatedBy = reader.IsDBNull(6) ? "Unknown" : reader.GetString(6)
                        });
                    }
                }
            } 
            catch (Exception ex) { _logger.LogError(ex, "Error loading received requests"); }
        }

        public async Task<IActionResult> OnPostGoToTransfer(string requestNo, int requestId)
        {
            if (!await _permissionService.CanAddAsync(User, "/StockRequestFromBranches_Sales"))
                return RedirectToPage("/AccessDenied");

            var branchType = User.FindFirst("BranchType")?.Value;
            if (string.Equals(branchType, "Franchise", StringComparison.OrdinalIgnoreCase))
                return RedirectToPage("/AccessDenied");

            if (string.IsNullOrEmpty(requestNo) || requestId == 0)
                return Page();

            TempData["SecureRequestNo"] = requestNo;
            TempData["SecurePId"] = requestId.ToString();

            return RedirectToPage("/AcceptTransferSales");
        }

        public async Task<JsonResult> OnGetRequestDetailsAsync(string requestNo)
        {
            var items = new List<object>();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT c.category, i.itemname, ts.request_qty, COALESCE(u.""UomName"", i.uom, 'Nos')
                    FROM public.tbltransbranchtobranchrequest ts
                    JOIN public.tblbranchtobranchrequest r ON ts.requestid = r.requestid
                    JOIN public.tblitems i ON ts.itemid = i.itemid
                    JOIN public.tblcategory c ON ts.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE r.requestno = @No";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@No", requestNo);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) items.Add(new { category = reader.GetString(0), itemName = reader.GetString(1), qty = reader.GetDecimal(2), unit = reader.GetString(3) });
            } catch { }
            return new JsonResult(items);
        }

        public class BranchRequestSummary { 
            public int RequestId { get; set; } 
            public string RequestNo { get; set; } 
            public DateTime Date { get; set; } 
            public string Status { get; set; } 
            public decimal Qty { get; set; } 
            public string BranchName { get; set; } 
            public string CreatedBy { get; set; } 
        }
    }
}
