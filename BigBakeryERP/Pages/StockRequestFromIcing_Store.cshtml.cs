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
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class IcingStoreRequestMaster
    {
        public DateTime RequestDate { get; set; }
        public string RequestTime { get; set; }
        public string RequestNo { get; set; }
        public string ProdBranch { get; set; } // Icing Unit Name
        public string RequestBy { get; set; }
        public string Department { get; set; }
        public decimal OrderQty { get; set; }
        public decimal RecvQty { get; set; } = 0;
        public string Status { get; set; }
        public string ReceivedBy { get; set; } = "";

        public bool IsPending => RecvQty == 0;
        public bool IsCompleted => RecvQty > 0 && RecvQty >= OrderQty;
    }

    public class IcingStoreRequestDetail
    {
        public string Category { get; set; }
        public string Item { get; set; }
        public decimal OrderQty { get; set; }
        public decimal ReceivedQty { get; set; }
        public string Unit { get; set; }
    }

    public class StockRequestFromIcingStoreModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockRequestFromIcingStoreModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanView { get; set; }
        public bool CanAdd { get; set; }

        public List<SelectListItem> IcingUnits { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime SelectedDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public string SelectedIcing { get; set; } = ""; // IcingId

        public List<IcingStoreRequestMaster> MasterRequests { get; set; }

        public StockRequestFromIcingStoreModel(IConfiguration configuration, ILogger<StockRequestFromIcingStoreModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            IcingUnits = new List<SelectListItem>();
            MasterRequests = new List<IcingStoreRequestMaster>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/StockRequestFromIcing_Store");
            if (!CanView) return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestFromIcing_Store");

            await LoadIcingUnitsAsync();
            await LoadMasterRequestsAsync();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/StockRequestFromIcing_Store");
            if (!CanView) return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestFromIcing_Store");

            await LoadIcingUnitsAsync();
            await LoadMasterRequestsAsync();
            return Page();
        }

        public async Task<IActionResult> OnPostGoToTransfer(string requestNo)
        {
            if (!await _permissionService.CanAddAsync(User, "/StockRequestFromIcing_Store"))
                return RedirectToPage("/AccessDenied");

            if (string.IsNullOrEmpty(requestNo)) return Page();

            TempData["SecureRequestNo"] = requestNo;
            // Clear other flags to avoid confusion if navigating back/forth
            TempData.Remove("IsProductionRequest");
            TempData.Remove("SecureSpId");

            return RedirectToPage("/StoreAcceptTransfer1"); 
        }

        private async Task LoadIcingUnitsAsync()
        {
            IcingUnits = new List<SelectListItem> { new SelectListItem { Value = "", Text = "All Icing Units", Selected = string.IsNullOrEmpty(SelectedIcing) } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            const string sql = @"SELECT icingid, icingname FROM public.tblicing WHERE companyid = @CompanyId ORDER BY icingname;";
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var id = reader.GetGuid(0).ToString();
                    IcingUnits.Add(new SelectListItem { Value = id, Text = reader.GetString(1), Selected = SelectedIcing == id });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading icing units."); }
        }

        private async Task LoadMasterRequestsAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                Guid? storeId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var storeCmd = new NpgsqlCommand(storeSql, con))
                    {
                        storeCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await storeCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value) storeId = (Guid)result;
                    }
                }

                var sqlBuilder = new StringBuilder(@"
                    SELECT
                        r.""RequestDate"",
                        r.""RequestEntryTime"",
                        r.""RequestNo"",
                        r.""Branch"",
                        r.""RequestBy"",
                        r.""Department"",
                        r.""TotalQty"",
                        r.""Status"",
                        COALESCE((
                            SELECT SUM(t.""Received_Qty"") 
                            FROM public.tbltransingstorestockrequest t 
                            WHERE t.""RequestId"" = r.""RequestNo""
                              AND t.""CompanyId"" = r.""CompanyId"" 
                              AND t.""TenantId"" = r.""TenantId""
                        ), 0) AS received_total,
                        '' AS received_by
                    FROM public.tblingstorestockrequest r
                    WHERE r.""CompanyId"" = @CompanyId
                      AND r.""RequestDate"" = @SelectedDate
                ");

                var cmd = new NpgsqlCommand();
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@SelectedDate", SelectedDate);

                if (storeId.HasValue)
                {
                    sqlBuilder.Append(@" AND r.""StoreId"" = @StoreId");
                    cmd.Parameters.AddWithValue("@StoreId", storeId.Value);
                }

                if (!string.IsNullOrEmpty(SelectedIcing) && Guid.TryParse(SelectedIcing, out var icingId))
                {
                    sqlBuilder.Append(@" AND r.""IcingId"" = @IcingId");
                    cmd.Parameters.AddWithValue("@IcingId", icingId);
                }

                sqlBuilder.Append(@" ORDER BY r.""RequestNo"" DESC;");
                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    MasterRequests.Add(new IcingStoreRequestMaster
                    {
                        RequestDate = reader.GetDateTime(0),
                        RequestTime = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        RequestNo = reader.GetString(2),
                        ProdBranch = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        RequestBy = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        Department = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        OrderQty = reader.GetDecimal(6),
                        Status = reader.IsDBNull(7) ? "" : reader.GetString(7),
                        RecvQty = reader.GetDecimal(8),
                        ReceivedBy = reader.IsDBNull(9) ? "" : reader.GetString(9)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error in LoadMasterRequestsAsync (Icing)"); }
        }

        public async Task<JsonResult> OnGetDetailItemsAsync(string requestNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || string.IsNullOrEmpty(requestNo)) return new JsonResult(new List<IcingStoreRequestDetail>());

            var detailItems = new List<IcingStoreRequestDetail>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                var sql = @"
                    SELECT 
                        c.""IngreCategory"" as category, 
                        i.""IngredientName"" as itemname, 
                        t.""Order_Qty"", 
                        t.""Received_Qty"",
                        t.""Units""
                    FROM public.tbltransingstorestockrequest t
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
                        detailItems.Add(new IcingStoreRequestDetail
                        {
                            Category = reader.GetString(0),
                            Item = reader.GetString(1),
                            OrderQty = reader.GetDecimal(2),
                            ReceivedQty = reader.GetDecimal(3),
                            Unit = reader.IsDBNull(4) ? "" : reader.GetString(4)
                        });
                    }
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching details for Icing RequestNo: {ReqNo}", requestNo); }
            return new JsonResult(detailItems);
        }

        public async Task<JsonResult> OnGetAllItemsSummaryAsync(DateTime date)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new List<IcingStoreRequestDetail>());

            var summaryItems = new List<IcingStoreRequestDetail>();
            var sql = @"
                SELECT 
                    c.""IngreCategory"" as category, 
                    i.""IngredientName"" as itemname, 
                    SUM(t.""Order_Qty"") as total_order, 
                    SUM(t.""Received_Qty"") as total_received,
                    t.""Units""
                FROM public.tbltransingstorestockrequest t
                JOIN public.tblingridents i ON t.""ItemId"" = i.""IngridID""
                JOIN public.tblingridentscategory c ON t.""CategoryId"" = c.""IngCatID""
                WHERE t.""CompanyId"" = @CompanyId
                  AND t.""OrderDate"" = @Date
                GROUP BY c.""IngreCategory"", i.""IngredientName"", t.""Units""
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
                    summaryItems.Add(new IcingStoreRequestDetail
                    {
                        Category = reader.GetString(0),
                        Item = reader.GetString(1),
                        OrderQty = reader.GetDecimal(2),
                        ReceivedQty = reader.GetDecimal(3),
                        Unit = reader.IsDBNull(4) ? "" : reader.GetString(4)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching all icing items for date: {Date}", date); }
            return new JsonResult(summaryItems);
        }
    }
}
