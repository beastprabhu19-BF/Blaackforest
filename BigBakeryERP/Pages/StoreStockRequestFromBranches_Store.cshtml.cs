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
using System.Text;

namespace BigBakeryERP.Pages
{
    public class StoreBranchRequestMaster
    {
        public string ProdName { get; set; } = "PROD";
        public DateTime RequestDate { get; set; }
        public string RequestTime { get; set; }

        public long SpId { get; set; }          // DB ID
        public string RequestNo { get; set; }  // String Code

        public string Branch { get; set; }
        public string ByNo { get; set; }
        public string RequestBy { get; set; }
        public decimal OrderQty { get; set; }
        public decimal RecvQty { get; set; } = 0;
        public string ReceivedBy { get; set; } = "";

        public bool IsPending => RecvQty == 0;
        public bool IsCompleted => RecvQty > 0 && RecvQty >= OrderQty;
    }

    public class StoreBranchRequestDetail
    {
        public string Category { get; set; }
        public string Item { get; set; }
        public decimal OrderQty { get; set; }
        public decimal ReceivedQty { get; set; }
    }

    public class StoreStockRequestFromBranchesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreStockRequestFromBranchesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanView { get; set; }
        public bool CanAdd { get; set; }

        public List<SelectListItem> Branches { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public string SelectedRound { get; set; } = "All";

        [BindProperty(SupportsGet = true)]
        public string SelectedBranch { get; set; } = "";

        public List<StoreBranchRequestMaster> MasterRequests { get; set; }

        public StoreStockRequestFromBranchesModel(IConfiguration configuration, ILogger<StoreStockRequestFromBranchesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            Branches = new List<SelectListItem>();
            MasterRequests = new List<StoreBranchRequestMaster>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/StoreStockRequestFromBranches_Store");
            if (!CanView)
                return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreStockRequestFromBranches_Store");

            await Task.WhenAll(LoadBranchesAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        // --- MISSING HANDLER ADDED HERE ---
        // This handles the "Search" button click (POST) to reload the data
        public async Task<IActionResult> OnPostAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/StoreStockRequestFromBranches_Store");
            if (!CanView)
                return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreStockRequestFromBranches_Store");

            await Task.WhenAll(LoadBranchesAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        // --- NEW HANDLER: Securely Redirects to AcceptTransfer ---
        // --- UPDATED HANDLER: Accepts both RequestNo and SpId ---
        public async Task<IActionResult> OnPostGoToTransfer(string requestNo, long spId)
        {
            // Check Add permission
            if (!await _permissionService.CanAddAsync(User, "/StoreStockRequestFromBranches_Store"))
                return RedirectToPage("/AccessDenied");

            if (string.IsNullOrEmpty(requestNo) || spId == 0)
            {
                return Page();
            }

            // Store RequestNo (String) - Works fine
            TempData["SecureRequestNo"] = requestNo;

            // *** FIX: Convert 'long' to 'string' before storing ***
            TempData["SecureSpId"] = spId.ToString();

            return RedirectToPage("/StoreAcceptTransfer");
        }

        private async Task LoadBranchesAsync()
        {
            Branches = new List<SelectListItem> { new SelectListItem { Value = "", Text = "All Branches", Selected = string.IsNullOrEmpty(SelectedBranch) } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;
            const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName"";";
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var tenantId = reader.GetGuid(0).ToString();
                    Branches.Add(new SelectListItem { Value = tenantId, Text = reader.GetString(1), Selected = SelectedBranch == tenantId });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading branches."); }
        }

        private async Task LoadMasterRequestsAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            var sqlBuilder = new StringBuilder();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch StoreId for current tenant
                Guid? storeId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var storeCmd = new NpgsqlCommand(storeSql, con))
                    {
                        storeCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await storeCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            storeId = (Guid)result;
                        }
                    }
                }

                sqlBuilder.Append(@"
                    SELECT
                        r.requestdate,
                        r.requestentrytime,
                        r.requestno,
                        r.branch,
                        r.requestby,
                        r.totalqty,
                        r.sp_id,
                        
                        COALESCE((
                            SELECT SUM(t.received_qty) 
                            FROM public.tbltransstockpurchaserequest t 
                            WHERE t.requestid = r.requestno     -- Match String
                              AND t.""CompanyId"" = r.""CompanyId"" -- Match Company
                              AND t.""TenantId"" = r.""TenantId""   -- *** FIX: Match Branch/Tenant ***
                        ), 0) AS received_total,
                        (SELECT gr.receivedby FROM public.tblstockgoodreceived gr 
                         WHERE gr.requestno = r.requestno 
                           AND gr.""CompanyId"" = r.""CompanyId"" 
                           AND gr.""TenantId"" = r.""TenantId""
                         LIMIT 1) AS received_by

                    FROM public.tblstockpurchaserequest r
                    WHERE r.""CompanyId"" = @CompanyId
                      AND r.requestdate::date >= @FromDate
                      AND r.requestdate::date <= @ToDate
                ");

                await using var cmd = new NpgsqlCommand();
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);

                // Filter by StoreId if available
                if (storeId.HasValue)
                {
                    sqlBuilder.Append(@" AND r.storeid = @StoreId");
                    cmd.Parameters.AddWithValue("@StoreId", storeId.Value);
                }

                if (!string.IsNullOrEmpty(SelectedBranch) && Guid.TryParse(SelectedBranch, out var branchTenantId))
                {
                    sqlBuilder.Append(@" AND r.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", branchTenantId);
                }

                sqlBuilder.Append(@" ORDER BY r.sp_id DESC;");
                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                await using var reader = await cmd.ExecuteReaderAsync();

                int dateOrd = reader.GetOrdinal("requestdate");
                int timeOrd = reader.GetOrdinal("requestentrytime");
                int noOrd = reader.GetOrdinal("requestno");
                int branchOrd = reader.GetOrdinal("branch");
                int byOrd = reader.GetOrdinal("requestby");
                int qtyOrd = reader.GetOrdinal("totalqty");
                int spidOrd = reader.GetOrdinal("sp_id");
                int recvOrd = reader.GetOrdinal("received_total");
                int recvByOrd = reader.GetOrdinal("received_by");

                while (await reader.ReadAsync())
                {
                    decimal orderQtyValue = reader.IsDBNull(qtyOrd) ? 0 : Convert.ToDecimal(reader.GetValue(qtyOrd));
                    decimal recvQtyValue = reader.IsDBNull(recvOrd) ? 0 : reader.GetDecimal(recvOrd);

                    MasterRequests.Add(new StoreBranchRequestMaster
                    {
                        RequestDate = reader.IsDBNull(dateOrd) ? default : reader.GetDateTime(dateOrd),
                        RequestTime = reader.IsDBNull(timeOrd) ? "" : reader.GetString(timeOrd),
                        RequestNo = reader.IsDBNull(noOrd) ? "" : reader.GetString(noOrd),
                        SpId = reader.IsDBNull(spidOrd) ? 0 : Convert.ToInt64(reader.GetValue(spidOrd)),
                        Branch = reader.IsDBNull(branchOrd) ? "" : reader.GetString(branchOrd),
                        RequestBy = reader.IsDBNull(byOrd) ? "" : reader.GetString(byOrd),
                        OrderQty = orderQtyValue,
                        RecvQty = recvQtyValue,
                        ReceivedBy = (recvQtyValue > 0 && !reader.IsDBNull(recvByOrd)) ? reader.GetString(recvByOrd) : ""
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in LoadMasterRequestsAsync");
            }
        }

        // --- REVISED: AJAX Handler using SpId to isolate the correct Branch ---
        public async Task<JsonResult> OnGetDetailItemsAsync(long spId, string requestNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || spId == 0)
                return new JsonResult(new List<StoreBranchRequestDetail>());

            var detailItems = new List<StoreBranchRequestDetail>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Get the specific TenantId (Branch) for this SpId
                // This ensures we only get items for THIS specific request instance
                Guid targetTenantId = Guid.Empty;
                const string getTenantSql = @"SELECT ""TenantId"" FROM public.tblstockpurchaserequest WHERE sp_id = @SpId";

                await using (var tCmd = new NpgsqlCommand(getTenantSql, con))
                {
                    tCmd.Parameters.AddWithValue("@SpId", spId);
                    var result = await tCmd.ExecuteScalarAsync();
                    if (result != null) targetTenantId = (Guid)result;
                }

                if (targetTenantId == Guid.Empty)
                {
                    _logger.LogWarning("Could not find Tenant for SpId {Id}", spId);
                    return new JsonResult(detailItems);
                }

                // 2. Fetch Details filtering by RequestNo AND TenantId
                var sql = @"
                    SELECT 
                        c.""IngreCategory"" as category, 
                        i.""IngredientName"" as itemname, 
                        t.order_qty, 
                        t.received_qty
                    FROM public.tbltransstockpurchaserequest t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    WHERE t.requestid = @RequestNo 
                      AND t.""CompanyId"" = @CompanyId
                      AND t.""TenantId"" = @TargetTenantId"; // <--- CRITICAL FILTER

                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@RequestNo", requestNo);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@TargetTenantId", targetTenantId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var orderQty = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2);
                        var recvQty = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3);

                        detailItems.Add(new StoreBranchRequestDetail
                        {
                            Category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                            Item = reader.IsDBNull(1) ? "" : reader.GetString(1),
                            OrderQty = orderQty,
                            ReceivedQty = recvQty
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching details for RequestNo: {ReqNo}, SpId: {SpId}", requestNo, spId);
            }

            return new JsonResult(detailItems);
        }
        // --- NEW HANDLER: Get Consolidated Qty for All Branches ---
        public async Task<JsonResult> OnGetAllBranchItemsAsync(DateTime date)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new List<StoreBranchRequestDetail>());

            var summaryItems = new List<StoreBranchRequestDetail>();

            // Group by Category and Item to get totals
            var sql = @"
                SELECT 
                    c.""IngreCategory"" as category, 
                    i.""IngredientName"" as itemname, 
                    SUM(t.order_qty) as total_order, 
                    SUM(t.received_qty) as total_received
                FROM public.tbltransstockpurchaserequest t
                JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                WHERE t.""CompanyId"" = @CompanyId
                  AND t.orderdate::date = @Date
                GROUP BY c.""IngreCategory"", i.""IngredientName""
                HAVING SUM(t.order_qty) > SUM(t.received_qty)
                ORDER BY c.""IngreCategory"", i.""IngredientName"";";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);

                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@Date", date);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    summaryItems.Add(new StoreBranchRequestDetail
                    {
                        Category = reader.GetString(0),
                        Item = reader.GetString(1),
                        OrderQty = reader.GetDecimal(2),
                        ReceivedQty = reader.GetDecimal(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching all branch items for date: {Date}", date);
            }

            return new JsonResult(summaryItems);
        }
        // --- NEW HANDLER: Export Specific Request to Excel ---
        // --- NEW HANDLER: Export Specific Request to Excel ---
        // Update signature to accept spId
        public async Task<IActionResult> OnGetExportRequestAsync(long spId, string requestNo)
        {
            var companyId = GetCompanyId();

            // Check both spId and requestNo
            if (companyId == Guid.Empty || string.IsNullOrEmpty(requestNo) || spId == 0)
                return Page();

            // Fetch Data using BOTH parameters
            var data = await OnGetDetailItemsAsync(spId, requestNo);
            var items = (List<StoreBranchRequestDetail>)data.Value;

            // Create CSV Content
            var sb = new StringBuilder();
            sb.AppendLine("Category,Item Name,Order Qty,Received Qty");

            foreach (var item in items)
            {
                sb.AppendLine($"{item.Category},{item.Item},{item.OrderQty},{item.ReceivedQty}");
            }

            // Return File
            var fileName = $"Request_{requestNo}.csv";
            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", fileName);
        }

    }
}
