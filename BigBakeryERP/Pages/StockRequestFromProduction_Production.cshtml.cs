using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using BigBakeryERP.Models;
using BigBakeryERP.Api.Services;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class StockRequestFromProduction_ProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockRequestFromProduction_ProductionModel> _logger;
        private readonly IPermissionService _permissionService;
        private readonly ITenantAccessor _tenantAccessor;

        public StockRequestFromProduction_ProductionModel(
            IConfiguration configuration,
            ILogger<StockRequestFromProduction_ProductionModel> logger,
            IPermissionService permissionService,
            ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            _tenantAccessor = tenantAccessor;
            
            SelectedDate = DateTime.Today;
        }

        public bool CanAdd { get; set; } = false;

        [BindProperty(SupportsGet = true)]
        public DateTime SelectedDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedProduction { get; set; }

        public List<SelectListItem> Productions { get; set; } = new();
        public List<ProdMasterRequest> MasterRequests { get; set; } = new();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private async Task<Guid> GetLoggedProductionIdAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (!tenantId.HasValue || tenantId.Value == Guid.Empty)
            {
                var tenantStr = User.FindFirst("TenantId")?.Value;
                if (!Guid.TryParse(tenantStr, out Guid parsedId)) return Guid.Empty;
                tenantId = parsedId;
            }
                
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT productionid FROM public.tblbranchmaster WHERE ""TenantId"" = @Tid LIMIT 1";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Tid", tenantId.Value);
                var result = await cmd.ExecuteScalarAsync();
                if (result != null && result != DBNull.Value) return (Guid)result;
            } catch (Exception ex) { _logger.LogError(ex, "Error fetching productionid"); }
            
            return Guid.Empty; 
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // if (!await _permissionService.CanViewAsync(User, "/StockRequestFromProduction_Production")) return RedirectToPage("/AccessDenied");
            // CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestFromProduction_Production");
            CanAdd = true; // Temp bypass

            await LoadProductionsAsync();
            await LoadMasterRequestsAsync();

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            CanAdd = true; // Temp bypass
            await LoadProductionsAsync();
            await LoadMasterRequestsAsync();
            return Page();
        }

        private async Task LoadProductionsAsync()
        {
            var companyId = GetCompanyId();
            var myProdId = await GetLoggedProductionIdAsync();
            if (companyId == Guid.Empty || myProdId == Guid.Empty) return;

            Productions.Add(new SelectListItem { Value = "All", Text = "-- All Productions --" });
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                // Load productions that can request from this production unit
                const string sql = @"SELECT productionid, productionname FROM public.tblproduction WHERE companyid = @Cid AND productionid != @MyPid ORDER BY productionname";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@MyPid", myProdId);
                
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Productions.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading productions."); }
        }

        private async Task LoadMasterRequestsAsync()
        {
            var companyId = GetCompanyId();
            var myProdId = await GetLoggedProductionIdAsync();
            if (companyId == Guid.Empty || myProdId == Guid.Empty) return;

            MasterRequests.Clear();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT 
                        r.requestdate,
                        r.requestentrytime,
                        r.fromproductionid,
                        p.productionname,
                        r.requestno,
                        r.requestby,
                        r.totalqty,
                        COALESCE((SELECT SUM(received_qty) FROM public.tbltransproductionproductionrequest WHERE requestid = r.requestno AND fromproductionid = r.fromproductionid AND ""CompanyId"" = r.""CompanyId""), 0) AS RecvQty,
                        r.status
                    FROM public.tblproductionproductionrequest r
                    JOIN public.tblproduction p ON r.fromproductionid = p.productionid AND p.companyid = r.""CompanyId""
                    WHERE r.""CompanyId"" = @CompanyId
                      AND r.toproductionid = @MyProdId
                      AND r.requestdate = @ReqDate
                ";

                if (!string.IsNullOrEmpty(SelectedProduction) && SelectedProduction != "All")
                {
                    sql += " AND r.fromproductionid = @FromProdId";
                }

                sql += " ORDER BY r.requestentrytime DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@MyProdId", myProdId);
                cmd.Parameters.AddWithValue("@ReqDate", SelectedDate);

                if (!string.IsNullOrEmpty(SelectedProduction) && SelectedProduction != "All")
                {
                    if (Guid.TryParse(SelectedProduction, out Guid fromPid))
                        cmd.Parameters.AddWithValue("@FromProdId", fromPid);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string status = reader.IsDBNull(8) ? "Pending" : reader.GetString(8);
                    MasterRequests.Add(new ProdMasterRequest
                    {
                        RequestDate = reader.GetDateTime(0),
                        RequestTime = reader.IsDBNull(1) ? "" : reader.GetDateTime(1).ToString("hh:mm tt"),
                        PId = reader.GetGuid(2).ToString(),
                        ProductionName = reader.GetString(3),
                        RequestNo = reader.GetInt32(4),
                        RequestBy = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        OrderQty = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6),
                        RecvQty = reader.IsDBNull(7) ? 0 : reader.GetDecimal(7),
                        IsPending = status.Equals("Pending", StringComparison.OrdinalIgnoreCase),
                        IsCompleted = status.Equals("Received", StringComparison.OrdinalIgnoreCase) || status.Equals("Completed", StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading master requests.");
            }
        }

        public async Task<JsonResult> OnGetDetailItemsAsync(int requestNo, string pId)
        {
            var companyId = GetCompanyId();
            var myProdId = await GetLoggedProductionIdAsync();
            var items = new List<object>();

            if (companyId == Guid.Empty || myProdId == Guid.Empty || !Guid.TryParse(pId, out Guid fromPid))
                return new JsonResult(items);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        c.category,
                        i.itemname,
                        t.order_qty,
                        t.received_qty
                    FROM public.tbltransproductionproductionrequest t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON t.categoryid = c.categoryid
                    WHERE t.""CompanyId"" = @CompanyId
                      AND t.requestid = @ReqNo
                      AND t.fromproductionid = @FromPid
                    ORDER BY c.category, i.itemname
                ";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@ReqNo", requestNo);
                cmd.Parameters.AddWithValue("@FromPid", fromPid);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        category = reader.IsDBNull(0) ? "Uncategorized" : reader.GetString(0),
                        item = reader.GetString(1),
                        orderQty = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                        receivedQty = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching details."); }

            return new JsonResult(items);
        }

        public IActionResult OnPostGoToTransfer(int requestNo, string pId)
        {
            return RedirectToPage("/ProductionToProductionTransfer", new { requestNo = requestNo, pId = pId });
        }

        public class ProdMasterRequest
        {
            public DateTime RequestDate { get; set; }
            public string RequestTime { get; set; }
            public string PId { get; set; }
            public string ProductionName { get; set; }
            public int RequestNo { get; set; }
            public string RequestBy { get; set; }
            public decimal OrderQty { get; set; }
            public decimal RecvQty { get; set; }
            public bool IsPending { get; set; }
            public bool IsCompleted { get; set; }
        }
    }
}
