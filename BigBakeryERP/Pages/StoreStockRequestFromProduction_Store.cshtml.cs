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
    public class StoreProductionRequestMaster
    {
        public DateTime RequestDate { get; set; }
        public string RequestTime { get; set; }
        
        public string RequestNo { get; set; }  // Key Identifier
        
        public string ProdBranch { get; set; } // "Production" or Branch Name
        public string RequestBy { get; set; }
        public string Department { get; set; }
        public decimal OrderQty { get; set; }
        public decimal RecvQty { get; set; } = 0;
        public string ReceivedBy { get; set; } = "";

        public bool IsPending => RecvQty == 0;
        public bool IsCompleted => RecvQty > 0 && RecvQty >= OrderQty;
    }

    public class StoreProductionRequestDetail
    {
        public string Category { get; set; }
        public string Item { get; set; }
        public decimal OrderQty { get; set; }
        public decimal ReceivedQty { get; set; }
    }

    public class StoreStockRequestFromProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreStockRequestFromProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanView { get; set; }
        public bool CanAdd { get; set; }

        public List<SelectListItem> ProductionUnits { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Today;



        [BindProperty(SupportsGet = true)]
        public string SelectedProduction { get; set; } = ""; // TenantId of Production Unit

        public List<StoreProductionRequestMaster> MasterRequests { get; set; }

        public StoreStockRequestFromProductionModel(IConfiguration configuration, ILogger<StoreStockRequestFromProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            ProductionUnits = new List<SelectListItem>();
            MasterRequests = new List<StoreProductionRequestMaster>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/StoreStockRequestFromProduction_Store");
            if (!CanView)
                return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreStockRequestFromProduction_Store");

            await Task.WhenAll(LoadProductionUnitsAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/StoreStockRequestFromProduction_Store");
            if (!CanView)
                return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreStockRequestFromProduction_Store");

            await Task.WhenAll(LoadProductionUnitsAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        // Redirect to Transfer Page (Warning: This assumes StoreAcceptTransfer can handle logic, if not it needs update)
        // For now, we will redirect, but the user might need to create a Production Transfer page next.
        public async Task<IActionResult> OnPostGoToTransfer(string requestNo)
        {
            if (!await _permissionService.CanAddAsync(User, "/StoreStockRequestFromProduction_Store"))
                return RedirectToPage("/AccessDenied");

            if (string.IsNullOrEmpty(requestNo))
            {
                return Page();
            }

            // Storing RequestNo
            TempData["SecureRequestNo"] = requestNo;
            TempData["IsProductionRequest"] = "true"; // Flag for the destination page to know

            // We don't have SpId, so we won't set it, or set to 0
            TempData["SecureSpId"] = "0";

            return RedirectToPage("/StoreAcceptTransfer"); 
        }

        private async Task LoadProductionUnitsAsync()
        {
            ProductionUnits = new List<SelectListItem> { new SelectListItem { Value = "", Text = "All Production Units", Selected = string.IsNullOrEmpty(SelectedProduction) } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            // UPDATED: Load from tblproduction as requested
            const string sql = @"SELECT productionid, productionname FROM public.tblproduction WHERE companyid = @CompanyId ORDER BY productionname;";
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var prodId = reader.GetGuid(0).ToString();
                    ProductionUnits.Add(new SelectListItem { Value = prodId, Text = reader.GetString(1), Selected = SelectedProduction == prodId });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading production units."); }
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
                
                // Fetch StoreId for current tenant (The Store User)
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

                // Query tblproductionstockrequest with Quoted Identifiers
                sqlBuilder.Append(@"
                    SELECT
                        r.""RequestDate"",
                        r.""RequestEntryTime"",
                        r.""RequestNo"",
                        r.""ProdBranch"",
                        r.""RequestBy"",
                        r.""Department"",
                        r.""TotalQty"",
                        
                        COALESCE((
                            SELECT SUM(t.""Received_Qty"") 
                            FROM public.tbltransproductionstockrequest t 
                            WHERE t.""RequestId"" = r.""RequestNo""
                              AND t.""CompanyId"" = r.""CompanyId"" 
                              AND t.""TenantId"" = r.""TenantId""
                        ), 0) AS received_total,
                        '' AS received_by

                    FROM public.tblproductionstockrequest r
                    WHERE r.""CompanyId"" = @CompanyId
                      AND r.""RequestDate""::date >= @FromDate
                      AND r.""RequestDate""::date <= @ToDate
                ");

                await using var cmd = new NpgsqlCommand();
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);

                // Filter by StoreId if available (Store User sees requests meant for their Store)
                if (storeId.HasValue)
                {
                    sqlBuilder.Append(@" AND r.""StoreId"" = @StoreId");
                    cmd.Parameters.AddWithValue("@StoreId", storeId.Value);
                }

                // UPDATED FILTER: Filter by ProductionId -> Resolve to TenantId(s)
                if (!string.IsNullOrEmpty(SelectedProduction) && Guid.TryParse(SelectedProduction, out var prodId))
                {
                    // Find all TenantIds associated with this ProductionId
                    // Assuming tblbranchmaster has 'productionid' column as verified in ProductionReportModel
                    sqlBuilder.Append(@" AND r.""TenantId"" IN (
                        SELECT ""TenantId"" FROM public.tblbranchmaster 
                        WHERE productionid = @ProductionId
                    )");
                    cmd.Parameters.AddWithValue("@ProductionId", prodId);
                }

                sqlBuilder.Append(@" ORDER BY r.""RequestNo"" DESC;");
                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                await using var reader = await cmd.ExecuteReaderAsync();

                int dateOrd = reader.GetOrdinal("RequestDate");
                int timeOrd = reader.GetOrdinal("RequestEntryTime");
                int noOrd = reader.GetOrdinal("RequestNo");
                int branchOrd = reader.GetOrdinal("ProdBranch");
                int byOrd = reader.GetOrdinal("RequestBy");
                int deptOrd = reader.GetOrdinal("Department");
                int qtyOrd = reader.GetOrdinal("TotalQty");
                int recvOrd = reader.GetOrdinal("received_total");
                int recvByOrd = reader.GetOrdinal("received_by");

                while (await reader.ReadAsync())
                {
                    decimal orderQtyValue = reader.IsDBNull(qtyOrd) ? 0 : reader.GetDecimal(qtyOrd);
                    decimal recvQtyValue = reader.IsDBNull(recvOrd) ? 0 : reader.GetDecimal(recvOrd);

                    MasterRequests.Add(new StoreProductionRequestMaster
                    {
                        RequestDate = reader.IsDBNull(dateOrd) ? default : reader.GetDateTime(dateOrd),
                        RequestTime = reader.IsDBNull(timeOrd) ? "" : reader.GetString(timeOrd),
                        RequestNo = reader.IsDBNull(noOrd) ? "" : reader.GetString(noOrd),
                        ProdBranch = reader.IsDBNull(branchOrd) ? "" : reader.GetString(branchOrd),
                        RequestBy = reader.IsDBNull(byOrd) ? "" : reader.GetString(byOrd),
                        Department = reader.IsDBNull(deptOrd) ? "" : reader.GetString(deptOrd),
                        OrderQty = orderQtyValue,
                        RecvQty = recvQtyValue,
                        ReceivedBy = reader.IsDBNull(recvByOrd) ? "" : reader.GetString(recvByOrd)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in LoadMasterRequestsAsync (Production)");
            }
        }

        public async Task<JsonResult> OnGetDetailItemsAsync(string requestNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || string.IsNullOrEmpty(requestNo))
                return new JsonResult(new List<StoreProductionRequestDetail>());

            var detailItems = new List<StoreProductionRequestDetail>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch Details filtering by RequestNo AND CompanyId
                // Using Quoted Identifiers
                var sql = @"
                    SELECT 
                        c.""IngreCategory"" as category, 
                        i.""IngredientName"" as itemname, 
                        t.""Order_Qty"", 
                        t.""Received_Qty""
                    FROM public.tbltransproductionstockrequest t
                    JOIN public.tblingridents i ON t.""ItemId"" = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.""CategoryId"" = c.""IngCatID""
                    WHERE t.""RequestId"" = @RequestNo 
                      AND t.""CompanyId"" = @CompanyId";

                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@RequestNo", requestNo);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var orderQty = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2);
                        var recvQty = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3);

                        detailItems.Add(new StoreProductionRequestDetail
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
                _logger.LogError(ex, "Error fetching details for Prod RequestNo: {ReqNo}", requestNo);
            }

            return new JsonResult(detailItems);
        }

        public async Task<JsonResult> OnGetAllBranchItemsAsync(DateTime date)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new List<StoreProductionRequestDetail>());

            var summaryItems = new List<StoreProductionRequestDetail>();

            // Consolidated summary from tbltransproductionstockrequest
            var sql = @"
                SELECT 
                    c.""IngreCategory"" as category, 
                    i.""IngredientName"" as itemname, 
                    SUM(t.""Order_Qty"") as total_order, 
                    SUM(t.""Received_Qty"") as total_received
                FROM public.tbltransproductionstockrequest t
                JOIN public.tblingridents i ON t.""ItemId"" = i.""IngridID""
                JOIN public.tblingridentscategory c ON t.""CategoryId"" = c.""IngCatID""
                WHERE t.""CompanyId"" = @CompanyId
                  AND t.""OrderDate"" = @Date
                GROUP BY c.""IngreCategory"", i.""IngredientName""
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
                    summaryItems.Add(new StoreProductionRequestDetail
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
                _logger.LogError(ex, "Error fetching all production items for date: {Date}", date);
            }

            return new JsonResult(summaryItems);
        }

        public async Task<IActionResult> OnGetExportRequestAsync(string requestNo)
        {
            var companyId = GetCompanyId();

            if (companyId == Guid.Empty || string.IsNullOrEmpty(requestNo))
                return Page();

            var data = await OnGetDetailItemsAsync(requestNo);
            var items = (List<StoreProductionRequestDetail>)data.Value;

            var sb = new StringBuilder();
            sb.AppendLine("Category,Item Name,Order Qty,Received Qty");

            foreach (var item in items)
            {
                sb.AppendLine($"{item.Category},{item.Item},{item.OrderQty},{item.ReceivedQty}");
            }

            var fileName = $"ProdRequest_{requestNo}.csv";
            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", fileName);
        }
    }
}
