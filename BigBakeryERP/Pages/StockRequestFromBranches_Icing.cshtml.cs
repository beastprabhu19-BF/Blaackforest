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
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    public class BranchRequestMasterIcing // Renamed class for clarity, though usage is same
    {
        public string ProdName { get; set; } = "ICING";
        public DateTime RequestDate { get; set; }
        public string RequestTime { get; set; }

        public long PId { get; set; }          // DB ID
        public string RequestNo { get; set; }  // String Code

        public string Branch { get; set; }
        public string ByNo { get; set; }
        public string RequestBy { get; set; }
        public decimal OrderQty { get; set; }
        public decimal RecvQty { get; set; } = 0;

        public bool IsPending => RecvQty == 0;
        public bool IsCompleted => RecvQty > 0 && RecvQty >= OrderQty;
    }

    // Reuse Detail Class if possible, or define new one
    public class BranchRequestDetailIcing 
    {
        public string Category { get; set; }
        public string Item { get; set; }
        public decimal OrderQty { get; set; }
        public decimal ReceivedQty { get; set; }
    }

    [Authorize]
    public class StockRequestFromBranchesIcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockRequestFromBranchesIcingModel> _logger;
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

        public List<BranchRequestMasterIcing> MasterRequests { get; set; }

        public StockRequestFromBranchesIcingModel(IConfiguration configuration, ILogger<StockRequestFromBranchesIcingModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            Branches = new List<SelectListItem>();
            MasterRequests = new List<BranchRequestMasterIcing>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            // Permission Check: Same as Production or Separate? Assuming separate for Icing specific access if needed, or same.
            // Using same permission path for now as requested page name implies same module context, OR use new path if defined in DB.
            // Let's use the page name as the permission key for safety.
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromBranches_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestFromBranches_Icing");

            await Task.WhenAll(LoadBranchesAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromBranches_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestFromBranches_Icing");

            await Task.WhenAll(LoadBranchesAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        public async Task<IActionResult> OnPostGoToTransfer(string requestNo, long pId)
        {
            if (!await _permissionService.CanAddAsync(User, "/StockRequestFromBranches_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (string.IsNullOrEmpty(requestNo) || pId == 0)
            {
                return Page();
            }

            TempData["SecureRequestNo"] = requestNo;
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

                // Fetch IcingId for current tenant - branches store the selected icingid
                // in tblpurchaserequest.productionid when creating icing requests.
                Guid? productionId = null;
                var currentUserTenantId = _tenantAccessor.Current?.Id;
                if (currentUserTenantId.HasValue && currentUserTenantId.Value != Guid.Empty)
                {
                    const string prodSql = @"SELECT icingid FROM tblbranchmaster WHERE ""TenantId"" = @tid LIMIT 1";
                    using (var pCmd = new NpgsqlCommand(prodSql, con))
                    {
                        pCmd.Parameters.AddWithValue("@tid", currentUserTenantId.Value);
                        using (var pReader = await pCmd.ExecuteReaderAsync())
                        {
                            if (await pReader.ReadAsync())
                            {
                                if (!pReader.IsDBNull(0))
                                {
                                    productionId = pReader.GetGuid(0);
                                }
                            }
                        }
                    }
                    if (productionId == null || productionId == Guid.Empty)
                    {
                        productionId = currentUserTenantId;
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
                            WHERE t.requestid = r.requestno 
                              AND t.""CompanyId"" = r.""CompanyId""
                              AND t.""TenantId"" = r.""TenantId""
                        ), 0) AS received_total

                    FROM public.tblpurchaserequest r
                    WHERE r.""CompanyId"" = @CompanyId
                      AND r.requestdate::date = @SelectedDate
                      AND r.prodbranch = 'I'
                ");

                if (productionId.HasValue)
                {
                    sqlBuilder.Append(" AND r.productionid = @pid");
                }
                else
                {
                    sqlBuilder.Append(" AND 1=0");
                }

                await using var cmd = new NpgsqlCommand();
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@SelectedDate", SelectedDate.Date);
                if (productionId.HasValue) cmd.Parameters.AddWithValue("@pid", productionId.Value);

                if (!string.IsNullOrEmpty(SelectedBranch) && Guid.TryParse(SelectedBranch, out var filterTenantId))
                {
                    sqlBuilder.Append(@" AND r.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", filterTenantId);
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

                while (await reader.ReadAsync())
                {
                    string qtyString = reader.IsDBNull(qtyOrd) ? "0" : reader.GetString(qtyOrd);
                    decimal.TryParse(qtyString, out decimal orderQtyValue);
                    decimal recvQtyValue = reader.IsDBNull(recvOrd) ? 0 : reader.GetDecimal(recvOrd);

                    MasterRequests.Add(new BranchRequestMasterIcing
                    {
                        RequestDate = reader.IsDBNull(dateOrd) ? default : reader.GetDateTime(dateOrd),
                        RequestTime = reader.IsDBNull(timeOrd) ? "" : reader.GetString(timeOrd),
                        RequestNo = reader.IsDBNull(noOrd) ? "" : reader.GetString(noOrd),
                        PId = reader.IsDBNull(pidOrd) ? 0 : reader.GetInt64(pidOrd),
                        Branch = reader.IsDBNull(branchOrd) ? "" : reader.GetString(branchOrd),
                        RequestBy = reader.IsDBNull(byOrd) ? "" : reader.GetString(byOrd),
                        OrderQty = orderQtyValue,
                        RecvQty = recvQtyValue
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in LoadMasterRequestsAsync (Icing)");
            }
        }

        public async Task<JsonResult> OnGetDetailItemsAsync(long pId, string requestNo)
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromBranches_Icing"))
            {
                return new JsonResult(new { success = false, message = "Access denied" });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || pId == 0)
                return new JsonResult(new List<BranchRequestDetailIcing>());

            var detailItems = new List<BranchRequestDetailIcing>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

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
                    return new JsonResult(detailItems);
                }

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
                      AND t.""TenantId"" = @TargetTenantId";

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

                        detailItems.Add(new BranchRequestDetailIcing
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
                _logger.LogError(ex, "Error fetching Icing details");
            }

            return new JsonResult(detailItems);
        }

        public async Task<JsonResult> OnGetAllBranchItemsAsync(DateTime date)
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromBranches_Icing"))
            {
                 return new JsonResult(new { success = false, message = "Access denied" });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new List<BranchRequestDetailIcing>());

            var summaryItems = new List<BranchRequestDetailIcing>();

            // For ALL Branch Items, do we also filter by Icing only?
            // Assuming YES, only show Icing items in the Icing page summary.
            // But we can't easily filter by 'prodbranch' from the transaction table alone...
            // Need to join header.
            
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
                  AND r.prodbranch = 'I' -- Filter for Icing
                GROUP BY c.""category"", i.""itemname""
                ORDER BY c.""category"", i.""itemname"";";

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
                    summaryItems.Add(new BranchRequestDetailIcing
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
                _logger.LogError(ex, "Error fetching all branch icing items");
            }

            return new JsonResult(summaryItems);
        }

        public async Task<IActionResult> OnGetExportRequestAsync(long pId, string requestNo)
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromBranches_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();

            if (companyId == Guid.Empty || string.IsNullOrEmpty(requestNo) || pId == 0)
                return Page();

            var data = await OnGetDetailItemsAsync(pId, requestNo);
            var items = (List<BranchRequestDetailIcing>)data.Value;

            var sb = new StringBuilder();
            sb.AppendLine("Category,Item Name,Order Qty,Received Qty");

            foreach (var item in items)
            {
                sb.AppendLine($"{item.Category},{item.Item},{item.OrderQty},{item.ReceivedQty}");
            }

            var fileName = $"IcingRequest_{requestNo}.csv";
            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", fileName);
        }
    }
}
