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

namespace BigBakeryERP.Pages
{
    // Model for the Master List (Left Table)
    public class StoreReceivedMasterModel
    {
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string FromStoreName { get; set; }
        public string SentBy { get; set; }
        public string Status { get; set; }
        public int TransferId { get; set; }
    }

    public class StoreGoodsReceivedStoreModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreGoodsReceivedStoreModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedDC { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        public List<SelectListItem> DcList { get; set; } = new();
        public List<StoreReceivedMasterModel> ReceivedList { get; set; } = new();

        public StoreGoodsReceivedStoreModel(IConfiguration configuration, ILogger<StoreGoodsReceivedStoreModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreGoodsReceived_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreGoodsReceived_Store");

            await LoadDcDropdown();
            await LoadReceivedList();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            CanAdd = await _permissionService.CanAddAsync(User, "/StoreGoodsReceived_Store");
            await LoadDcDropdown();
            await LoadReceivedList();
            return Page();
        }

        private async Task<Guid?> GetUserStoreIdAsync(NpgsqlConnection con)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null || tenantId == Guid.Empty) return null;

            const string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
            await using var storeCmd = new NpgsqlCommand(storeSql, con);
            storeCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
            var result = await storeCmd.ExecuteScalarAsync();
            if (result != null && result != DBNull.Value)
            {
                return (Guid)result;
            }
            return null;
        }

        private async Task LoadDcDropdown()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                var storeId = await GetUserStoreIdAsync(con);

                const string sql = @"SELECT DISTINCT dc_no FROM public.tblstoretransfer 
                                     WHERE ""CompanyId"" = @CompanyId 
                                       AND dc_date::date = @FromDate 
                                       AND status = 'Dispatched'
                                       AND (to_storeid = @StoreId OR @StoreId IS NULL)
                                     ORDER BY dc_no DESC";
                                     
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string dc = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    if (!string.IsNullOrEmpty(dc)) DcList.Add(new SelectListItem { Value = dc, Text = dc });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading DC dropdown"); }
        }

        private async Task LoadReceivedList()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                var storeId = await GetUserStoreIdAsync(con);

                var sql = @"
                    SELECT 
                        t.dc_no,          -- 0
                        t.dc_date,        -- 1
                        t.from_store_name,-- 2
                        t.sent_by,        -- 3
                        t.status,         -- 4
                        t.transfer_id     -- 5
                    FROM public.tblstoretransfer t
                    WHERE t.""CompanyId"" = @CompanyId
                      AND t.dc_date::date = @FromDate
                      AND t.status IN ('Dispatched', 'Received')
                      AND (t.to_storeid = @StoreId OR @StoreId IS NULL)
";

                if (!string.IsNullOrEmpty(SelectedDC))
                {
                    sql += " AND t.dc_no = @SelectedDC";
                }

                sql += " ORDER BY t.dc_date DESC, t.transfer_id DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);

                if (!string.IsNullOrEmpty(SelectedDC))
                {
                    cmd.Parameters.AddWithValue("@SelectedDC", SelectedDC);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    DateTime dcDateValue = DateTime.MinValue;
                    if (!reader.IsDBNull(1))
                    {
                        var dateObj = reader.GetValue(1);
                        if (dateObj is DateTime dt) dcDateValue = dt;
                        else DateTime.TryParse(dateObj.ToString(), out dcDateValue);
                    }

                    ReceivedList.Add(new StoreReceivedMasterModel
                    {
                        DcNo = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        DcDate = dcDateValue,
                        FromStoreName = reader.IsDBNull(2) ? "Unknown Store" : reader.GetString(2),
                        SentBy = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        Status = reader.IsDBNull(4) ? "Dispatched" : reader.GetString(4),
                        TransferId = reader.IsDBNull(5) ? 0 : reader.GetInt32(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading received list");
            }
        }

        public async Task<JsonResult> OnGetDCDetailsAsync(string dcNo)
        {
            var details = new List<object>();
            var companyId = GetCompanyId();

            if (string.IsNullOrEmpty(dcNo) || companyId == Guid.Empty)
                return new JsonResult(details);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        c.""IngreCategory"" as category, 
                        i.""IngredientName"" as itemname, 
                        t.transfer_qty,
                        g.status
                    FROM public.tbltransstoretransfer t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    JOIN public.tblstoretransfer g ON t.transfer_id = g.transfer_id AND t.""CompanyId"" = g.""CompanyId""
                    WHERE g.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new
                    {
                        category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        itemname = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        qty = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                        status = reader.IsDBNull(3) ? "Pending" : reader.GetString(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching DC details for {DcNo}", dcNo);
            }

            return new JsonResult(details);
        }

        public async Task<IActionResult> OnPostGoToEntry(string dcNo)
        {
            if (!await _permissionService.CanAddAsync(User, "/StoreGoodsReceived_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (string.IsNullOrEmpty(dcNo))
            {
                return Page();
            }

            // Store DC in TempData
            TempData["SecureDcNo"] = dcNo;

            return RedirectToPage("/StoreGoodsReceivedEntry_Store");
        }
    }
}
