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
    public class BranchRequestMaster
    {
        public string ProdName { get; set; } = "PROD";
        public DateTime RequestDate { get; set; }
        public string RequestTime { get; set; }

        public long PId { get; set; }          // DB ID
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

    public class BranchRequestDetail
    {
        public string Category { get; set; }
        public string Item { get; set; }
        public decimal OrderQty { get; set; }
        public decimal ReceivedQty { get; set; }
    }

    public class StockRequestFromBranchesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockRequestFromBranchesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        public List<SelectListItem> Branches { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime SelectedDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public string SelectedRound { get; set; } = "All";

        [BindProperty(SupportsGet = true)]
        public string SelectedBranch { get; set; } = "";

        public List<BranchRequestMaster> MasterRequests { get; set; }

        public StockRequestFromBranchesModel(IConfiguration configuration, ILogger<StockRequestFromBranchesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            Branches = new List<SelectListItem>();
            MasterRequests = new List<BranchRequestMaster>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromBranches_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestFromBranches_Production");

            await Task.WhenAll(LoadBranchesAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        // --- MISSING HANDLER ADDED HERE ---
        // This handles the "Search" button click (POST) to reload the data
        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromBranches_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestFromBranches_Production");

            await Task.WhenAll(LoadBranchesAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        // --- NEW HANDLER: Securely Redirects to AcceptTransfer ---
        // --- UPDATED HANDLER: Accepts both RequestNo and PId ---
        public async Task<IActionResult> OnPostGoToTransfer(string requestNo, long pId)
        {
            if (!await _permissionService.CanAddAsync(User, "/StockRequestFromBranches_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (string.IsNullOrEmpty(requestNo) || pId == 0)
            {
                return Page();
            }

            // Store RequestNo (String) - Works fine
            TempData["SecureRequestNo"] = requestNo;

            // *** FIX: Convert 'long' to 'string' before storing ***
            TempData["SecurePId"] = pId.ToString();

            return RedirectToPage("/AcceptTransfer");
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

                // Fetch ProductionId for current tenant
                Guid? productionId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var prodCmd = new NpgsqlCommand(prodSql, con))
                    {
                        prodCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await prodCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            productionId = (Guid)result;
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
                        r.p_id,
                        
                        COALESCE((
                            SELECT SUM(t.received_qty) 
                            FROM public.tbltranspurchaserequest t 
                            WHERE t.requestid = r.requestno     -- Match String
                              AND t.""CompanyId"" = r.""CompanyId"" -- Match Company
                              AND t.""TenantId"" = r.""TenantId""   -- *** FIX: Match Branch/Tenant ***
                        ), 0) AS received_total,
                        (SELECT gr.receivedby FROM public.tblgoodreceived gr 
                         WHERE gr.requestno = r.requestno 
                           AND gr.""CompanyId"" = r.""CompanyId"" 
                           AND gr.""TenantId"" = r.""TenantId""
                         LIMIT 1) AS received_by

                    FROM public.tblpurchaserequest r
                    WHERE r.""CompanyId"" = @CompanyId
                      AND r.requestdate::date = @SelectedDate
                      AND r.prodbranch = 'P'
                ");

                await using var cmd = new NpgsqlCommand();
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@SelectedDate", SelectedDate.Date);

                // Filter by ProductionId if available
                if (productionId.HasValue)
                {
                    sqlBuilder.Append(@" AND r.productionid = @ProductionId");
                    cmd.Parameters.AddWithValue("@ProductionId", productionId.Value);
                }

                if (!string.IsNullOrEmpty(SelectedBranch) && Guid.TryParse(SelectedBranch, out var branchTenantId))
                {
                    sqlBuilder.Append(@" AND r.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", branchTenantId);
                }

                sqlBuilder.Append(@" ORDER BY r.p_id DESC;");
                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                await using var reader = await cmd.ExecuteReaderAsync();

                int dateOrd = reader.GetOrdinal("requestdate");
                int timeOrd = reader.GetOrdinal("requestentrytime");
                int noOrd = reader.GetOrdinal("requestno");
                int branchOrd = reader.GetOrdinal("branch");
                int byOrd = reader.GetOrdinal("requestby");
                int qtyOrd = reader.GetOrdinal("totalqty");
                int pidOrd = reader.GetOrdinal("p_id");
                int recvOrd = reader.GetOrdinal("received_total");
                int recvByOrd = reader.GetOrdinal("received_by");

                while (await reader.ReadAsync())
                {
                    string qtyString = reader.IsDBNull(qtyOrd) ? "0" : reader.GetString(qtyOrd);
                    decimal.TryParse(qtyString, out decimal orderQtyValue);
                    decimal recvQtyValue = reader.IsDBNull(recvOrd) ? 0 : reader.GetDecimal(recvOrd);

                    MasterRequests.Add(new BranchRequestMaster
                    {
                        RequestDate = reader.IsDBNull(dateOrd) ? default : reader.GetDateTime(dateOrd),
                        RequestTime = reader.IsDBNull(timeOrd) ? "" : reader.GetString(timeOrd),
                        RequestNo = reader.IsDBNull(noOrd) ? "" : reader.GetString(noOrd),
                        PId = reader.IsDBNull(pidOrd) ? 0 : reader.GetInt64(pidOrd),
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

        // --- REVISED: AJAX Handler using P_ID to isolate the correct Branch ---
        public async Task<JsonResult> OnGetDetailItemsAsync(long pId, string requestNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || pId == 0)
                return new JsonResult(new List<BranchRequestDetail>());

            var detailItems = new List<BranchRequestDetail>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Get the specific TenantId (Branch) for this P_ID
                // This ensures we only get items for THIS specific request instance
                Guid targetTenantId = Guid.Empty;
                const string getTenantSql = @"SELECT ""TenantId"" FROM public.tblpurchaserequest WHERE p_id = @PId";

                await using (var tCmd = new NpgsqlCommand(getTenantSql, con))
                {
                    tCmd.Parameters.AddWithValue("@PId", pId);
                    var result = await tCmd.ExecuteScalarAsync();
                    if (result != null) targetTenantId = (Guid)result;
                }

                if (targetTenantId == Guid.Empty)
                {
                    _logger.LogWarning("Could not find Tenant for P_ID {Id}", pId);
                    return new JsonResult(detailItems);
                }

                // 2. Fetch Details filtering by RequestNo AND TenantId
                var sql = @"
                    SELECT 
                        c.""category"", 
                        i.""itemname"", 
                        t.order_qty, 
                        t.received_qty
                    FROM public.tbltranspurchaserequest t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON t.categoryid = c.""categoryid""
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

                        detailItems.Add(new BranchRequestDetail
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
                _logger.LogError(ex, "Error fetching details for RequestNo: {ReqNo}, PId: {PId}", requestNo, pId);
            }

            return new JsonResult(detailItems);
        }
        // --- NEW HANDLER: Get Consolidated Qty for All Branches (or Selected Branch) ---
        public async Task<JsonResult> OnGetAllBranchItemsAsync(DateTime date, string branch = null)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new List<BranchRequestDetail>());

            var summaryItems = new List<BranchRequestDetail>();

            Guid? branchTenantId = null;
            if (!string.IsNullOrEmpty(branch) && Guid.TryParse(branch, out var bGuid))
            {
                branchTenantId = bGuid;
            }

            // Group by Category and Item to get totals
            var sql = @"
                SELECT 
                    c.""category"", 
                    i.""itemname"", 
                    SUM(t.order_qty) as total_order, 
                    SUM(t.received_qty) as total_received
                FROM public.tbltranspurchaserequest t
                JOIN public.tblpurchaserequest r ON t.requestid = r.requestno AND t.""TenantId"" = r.""TenantId""
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON t.categoryid = c.""categoryid""
                WHERE t.""CompanyId"" = @CompanyId
                  AND t.orderdate::date = @Date
                  AND r.prodbranch = 'P' -- Filter for Production requests only
                  AND (@BranchTenantId::uuid IS NULL OR r.""TenantId"" = @BranchTenantId::uuid)
                GROUP BY c.""category"", i.""itemname""
                HAVING SUM(t.order_qty) > SUM(t.received_qty)
                ORDER BY c.""category"", i.""itemname"";";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);

                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@Date", date);
                cmd.Parameters.Add("@BranchTenantId", NpgsqlTypes.NpgsqlDbType.Uuid).Value = branchTenantId.HasValue ? branchTenantId.Value : DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    summaryItems.Add(new BranchRequestDetail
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

        // --- NEW HANDLER: Get Transferred Items by Branches and DC No ---
        public async Task<JsonResult> OnGetTransferredBranchItemsAsync(DateTime date, string branch = null)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new List<object>());

            var items = new List<object>();

            // Fetch ProductionId for current tenant
            Guid? productionId = null;
            var tenantId = _tenantAccessor.Current?.Id;

            Guid? branchTenantId = null;
            if (!string.IsNullOrEmpty(branch) && Guid.TryParse(branch, out var bGuid))
            {
                branchTenantId = bGuid;
            }
            
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var prodCmd = new NpgsqlCommand(prodSql, con))
                    {
                        prodCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await prodCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            productionId = (Guid)result;
                        }
                    }
                }

                const string sql = @"
                    SELECT 
                        gt.branch, 
                        gt.dc_no, 
                        i.itemname, 
                        tgt.received_qty
                    FROM public.tblgoodstransfer gt
                    JOIN public.tbltransgoodstransfer tgt ON gt.dc_no = tgt.dc_no AND gt.""CompanyId"" = tgt.""CompanyId"" AND gt.""TenantId"" = tgt.""TenantId""
                    JOIN public.tblitems i ON tgt.itemid = i.itemid
                    WHERE gt.""CompanyId"" = @CompanyId 
                      AND gt.dc_date::date = @Date
                      AND gt.transferby = 'P'
                      AND (gt.productionid = @ProductionId OR @ProductionId IS NULL)
                      AND (@BranchTenantId::uuid IS NULL OR gt.""TenantId"" = @BranchTenantId::uuid)
                    ORDER BY gt.branch, gt.dc_no, i.itemname;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@Date", date.Date);
                cmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                cmd.Parameters.Add("@BranchTenantId", NpgsqlTypes.NpgsqlDbType.Uuid).Value = branchTenantId.HasValue ? branchTenantId.Value : DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        branch = reader.GetString(0),
                        dcNo = reader.GetString(1),
                        item = reader.GetString(2),
                        qty = reader.GetDecimal(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching transferred branch items for date: {Date}", date);
            }

            return new JsonResult(items);
        }

        // --- NEW HANDLER: Export Specific Request to Excel ---
        // --- NEW HANDLER: Export Specific Request to Excel ---
        // Update signature to accept pId
        public async Task<IActionResult> OnGetExportRequestAsync(long pId, string requestNo)
        {
            var companyId = GetCompanyId();

            // Check both pId and requestNo
            if (companyId == Guid.Empty || string.IsNullOrEmpty(requestNo) || pId == 0)
                return Page();

            // Fetch Data using BOTH parameters
            var data = await OnGetDetailItemsAsync(pId, requestNo);
            var items = (List<BranchRequestDetail>)data.Value;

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