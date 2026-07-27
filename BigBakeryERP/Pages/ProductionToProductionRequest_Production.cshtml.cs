using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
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
    public class ProductionToProductionRequest_ProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionToProductionRequest_ProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public ProductionToProductionRequest_ProductionModel(IConfiguration configuration, ILogger<ProductionToProductionRequest_ProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<ProductionRequestSummary> RecentRequests { get; set; } = new();
        public List<SelectListItem> TargetProductions { get; set; } = new();
        public List<SelectListItem> Categories { get; set; } = new();
        public string RequestNo { get; set; }
        public bool CanAdd { get; set; }

        [BindProperty(SupportsGet = true)] public DateTime FilterFromDate { get; set; } = DateTime.Today;
        [BindProperty(SupportsGet = true)] public DateTime FilterToDate { get; set; } = DateTime.Today;
        [BindProperty(SupportsGet = true)] public string FilterStatus { get; set; }
        [BindProperty(SupportsGet = true)] public string FilterReqNo { get; set; }

        private Guid GetCompanyId()
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty)
            {
                var claim = User.FindFirst("CompanyId");
                if (claim != null && Guid.TryParse(claim.Value, out var id))
                {
                    companyId = id;
                }
            }
            return companyId;
        }

        private async Task<Guid> GetLoggedProductionIdAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            
            if (!tenantId.HasValue || tenantId.Value == Guid.Empty)
            {
                var tenantStr = User.FindFirst("TenantId")?.Value;
                if (!Guid.TryParse(tenantStr, out Guid parsedId))
                {
                    return Guid.Empty;
                }
                tenantId = parsedId;
            }
                
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT productionid FROM public.tblbranchmaster WHERE ""TenantId"" = @Tid LIMIT 1";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Tid", tenantId.Value);
                var result = await cmd.ExecuteScalarAsync();
                
                if (result != null && result != DBNull.Value) 
                {
                    Guid prodId = (Guid)result;
                    _logger.LogInformation("GetLoggedProductionIdAsync: TenantId {TenantId} successfully mapped to ProductionId {ProdId}", tenantId.Value, prodId);
                    return prodId;
                }
                else
                {
                    _logger.LogWarning("GetLoggedProductionIdAsync: TenantId {TenantId} found NO matching ProductionId in tblbranchmaster.", tenantId.Value);
                }
            } catch (Exception ex) { 
                _logger.LogError(ex, "Error fetching productionid"); 
            }
            
            return Guid.Empty; 
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // Permission removed for easy testing as requested earlier, or use standard checking:
            // if (!await _permissionService.CanViewAsync(User, "/ProductionToProductionRequest_Production"))
            //     return RedirectToPage("/AccessDenied");

            CanAdd = true; // Temporary bypass for testing
            
            await LoadRequestsAsync();
            await LoadTargetProductionsAsync();
            await LoadCategoriesAsync();
            RequestNo = await GetNextRequestNoAsync();
            return Page();
        }

        private async Task<string> GetNextRequestNoAsync()
        {
            var companyId = GetCompanyId();
            var fromProdId = await GetLoggedProductionIdAsync();
            if (companyId == Guid.Empty || fromProdId == Guid.Empty) return "1";
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT COALESCE(MAX(requestno), 0) + 1 FROM public.tblproductionproductionrequest WHERE ""CompanyId"" = @Cid AND fromproductionid = @FromPid";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@FromPid", fromProdId);
                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString() ?? "1";
            } catch { return "1"; }
        }

        private async Task LoadRequestsAsync()
        {
            var companyId = GetCompanyId();
            var fromProdId = await GetLoggedProductionIdAsync();
            if (companyId == Guid.Empty || fromProdId == Guid.Empty) 
            {
                return;
            }
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT r.requestno, r.requestdate, r.status, r.totalqty, p.productionname, r.requestby
                    FROM public.tblproductionproductionrequest r
                    JOIN public.tblproduction p ON r.toproductionid = p.productionid AND r.""CompanyId"" = p.companyid
                    WHERE r.fromproductionid = @FromPid AND r.""CompanyId"" = @Cid AND r.requestdate::date >= @From AND r.requestdate::date <= @To";

                if (!string.IsNullOrEmpty(FilterStatus)) sql += " AND r.status = @Status";
                if (!string.IsNullOrEmpty(FilterReqNo)) sql += " AND CAST(r.requestno AS TEXT) ILIKE @ReqNo";
                sql += " ORDER BY r.requestdate DESC";

                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    cmd.Parameters.AddWithValue("@FromPid", fromProdId);
                    cmd.Parameters.AddWithValue("@From", FilterFromDate);
                    cmd.Parameters.AddWithValue("@To", FilterToDate);
                    if (!string.IsNullOrEmpty(FilterStatus)) cmd.Parameters.AddWithValue("@Status", FilterStatus);
                    if (!string.IsNullOrEmpty(FilterReqNo)) cmd.Parameters.AddWithValue("@ReqNo", $"%{FilterReqNo}%");

                    await using var reader = await cmd.ExecuteReaderAsync();
                    int count = 0;
                    while (await reader.ReadAsync())
                    {
                        count++;
                        RecentRequests.Add(new ProductionRequestSummary {
                            RequestNo = reader.GetInt32(0).ToString(), 
                            Date = reader.GetDateTime(1),
                            Status = reader.IsDBNull(2) ? "Pending" : reader.GetString(2), 
                            Qty = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3), 
                            TargetProduction = reader.GetString(4),
                            CreatedBy = reader.IsDBNull(5) ? "" : reader.GetString(5)
                        });
                    }
                    _logger.LogInformation("LoadRequestsAsync: Loaded {Count} requests for FromProductionId {FromPid} and CompanyId {CompanyId}", count, fromProdId, companyId);
                }
            } catch (Exception ex) { _logger.LogError(ex, "Error loading requests"); }
        }

        private async Task LoadTargetProductionsAsync()
        {
            var companyId = GetCompanyId();
            var fromProdId = await GetLoggedProductionIdAsync();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT productionid, productionname FROM public.tblproduction WHERE companyid = @Cid AND productionid != @Pid ORDER BY productionname";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@Pid", fromProdId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) TargetProductions.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1) });
            } catch (Exception ex) { _logger.LogError(ex, "Error loading target productions"); }
        }

        private async Task LoadCategoriesAsync()
        {
            var companyId = GetCompanyId();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT categoryid, category FROM public.tblcategory ORDER BY category";
                await using var cmd = new NpgsqlCommand(sql, con);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) Categories.Add(new SelectListItem { Value = reader.GetInt32(0).ToString(), Text = reader.GetString(1) });
            } catch (Exception ex) { _logger.LogError(ex, "Error loading categories"); }
        }

        public async Task<JsonResult> OnGetCategoryItemsAsync(int categoryId)
        {
            var items = new List<object>();
            var companyId = GetCompanyId();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                string sql = @"
                    SELECT i.itemid, i.itemname, COALESCE(u.""UomName"", i.uom, 'Nos'), c.category, i.categoryid
                    FROM public.tblitems i
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE i.""CompanyId"" = @Cid AND i.isactive = true";
                
                if (categoryId > 0) sql += " AND i.categoryid = @CatId";
                sql += " ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                if (categoryId > 0) cmd.Parameters.AddWithValue("@CatId", categoryId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) items.Add(new { 
                    itemid = reader.GetInt32(0), 
                    itemname = reader.GetString(1), 
                    unit = reader.IsDBNull(2) ? "Nos" : reader.GetString(2), 
                    category = reader.GetString(3),
                    categoryid = reader.GetInt32(4) 
                });
            } catch (Exception ex) { _logger.LogError(ex, "Error loading items"); }
            return new JsonResult(items);
        }

        public async Task<JsonResult> OnGetRequestDetailsAsync(int requestNo)
        {
            var items = new List<object>();
            var companyId = GetCompanyId();
            var fromProdId = await GetLoggedProductionIdAsync();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT c.category, i.itemname, ts.order_qty, COALESCE(u.""UomName"", i.uom, ts.units, 'Nos')
                    FROM public.tbltransproductionproductionrequest ts
                    JOIN public.tblitems i ON ts.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON ts.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE ts.requestid = @No AND ts.""CompanyId"" = @Cid AND ts.fromproductionid = @FromPid";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@No", requestNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@FromPid", fromProdId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) items.Add(new { category = reader.IsDBNull(0) ? "" : reader.GetString(0), itemName = reader.GetString(1), qty = reader.GetDecimal(2), unit = reader.IsDBNull(3) ? "" : reader.GetString(3) });
            } catch (Exception ex) { _logger.LogError(ex, "Error loading request details"); }
            return new JsonResult(items);
        }

        public async Task<IActionResult> OnPostSubmitAsync([FromBody] ProdReqSubmission submission)
        {
            var companyId = GetCompanyId();
            var fromProdId = await GetLoggedProductionIdAsync();
            var requestBy = User.Identity?.Name ?? "Unknown";

            if (submission == null || string.IsNullOrWhiteSpace(submission.OrderBy))
            {
                return new JsonResult(new { success = false, message = "Order By field is required." });
            }

            if (companyId == Guid.Empty || fromProdId == Guid.Empty) return new JsonResult(new { success = false, message = "Session expired or invalid Production ID" });
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var trans = await con.BeginTransactionAsync();
                try {
                    // Re-calculate RequestNo
                    int finalRequestNo = 1;
                    const string nextNoSql = @"SELECT COALESCE(MAX(requestno), 0) + 1 FROM public.tblproductionproductionrequest WHERE ""CompanyId"" = @Cid AND fromproductionid = @FromPid";
                    await using (var cmdNo = new NpgsqlCommand(nextNoSql, con, trans))
                    {
                        cmdNo.Parameters.AddWithValue("@Cid", companyId);
                        cmdNo.Parameters.AddWithValue("@FromPid", fromProdId);
                        var result = await cmdNo.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value) finalRequestNo = Convert.ToInt32(result);
                    }

                    const string insertH = @"
                        INSERT INTO public.tblproductionproductionrequest 
                        (requestno, requestdate, totalqty, status, iscancel, isaccepted, ""CompanyId"", requestby, requestentrytime, fromproductionid, toproductionid) 
                        VALUES (@No, @Date, @Qty, 'Pending', 0, 0, @Cid, @User, @Time, @FromPid, @ToPid)";
                    
                    await using (var cmd = new NpgsqlCommand(insertH, con, trans)) {
                        cmd.Parameters.AddWithValue("@No", finalRequestNo);
                        cmd.Parameters.AddWithValue("@Date", submission.ReqDate);
                        cmd.Parameters.AddWithValue("@Qty", submission.TotalQty);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@User", submission.OrderBy ?? requestBy);
                        cmd.Parameters.AddWithValue("@Time", DateTime.Now);
                        cmd.Parameters.AddWithValue("@FromPid", fromProdId);
                        cmd.Parameters.AddWithValue("@ToPid", Guid.Parse(submission.ToProductionId));
                        await cmd.ExecuteNonQueryAsync();
                    }
                    
                    foreach (var item in submission.Items) {
                        const string insertD = @"
                            INSERT INTO public.tbltransproductionproductionrequest 
                            (requestid, itemid, categoryid, units, received_qty, order_qty, orderdate, delaydate, ""CompanyId"", fromproductionid) 
                            VALUES (@ReqId, @ItemId, @CatId, @Unit, 0, @Qty, @Date, @Date, @Cid, @FromPid)";
                        await using (var cmd = new NpgsqlCommand(insertD, con, trans)) {
                            cmd.Parameters.AddWithValue("@ReqId", finalRequestNo); 
                            cmd.Parameters.AddWithValue("@ItemId", item.ItemId); 
                            cmd.Parameters.AddWithValue("@CatId", item.CategoryId); 
                            cmd.Parameters.AddWithValue("@Unit", item.UnitName ?? ""); 
                            cmd.Parameters.AddWithValue("@Qty", item.Qty); 
                            cmd.Parameters.AddWithValue("@Date", submission.ReqDate);
                            cmd.Parameters.AddWithValue("@Cid", companyId);
                            cmd.Parameters.AddWithValue("@FromPid", fromProdId);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                    await trans.CommitAsync();
                    return new JsonResult(new { success = true });
                } catch (Exception ex) { await trans.RollbackAsync(); throw; }
            } catch (Exception ex) { return new JsonResult(new { success = false, message = ex.Message }); }
        }

        public class ProductionRequestSummary { public string RequestNo { get; set; } public DateTime Date { get; set; } public string Status { get; set; } public decimal Qty { get; set; } public string TargetProduction { get; set; } public string CreatedBy { get; set; } }
        public class ProdReqSubmission { public int RequestNo { get; set; } public DateTime ReqDate { get; set; } public string OrderBy { get; set; } public string ToProductionId { get; set; } public decimal TotalQty { get; set; } public List<ProdReqItem> Items { get; set; } }
        public class ProdReqItem { public int ItemId { get; set; } public int CategoryId { get; set; } public decimal Qty { get; set; } public string UnitName { get; set; } }
    }
}
