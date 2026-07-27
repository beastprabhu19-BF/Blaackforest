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
    public class IcingStoreReceivedMasterModel
    {
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string Status { get; set; }
        public string StoreName { get; set; }
    }

    [Authorize]
    public class StoreGoodsReceived_IcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreGoodsReceived_IcingModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedDC { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        public List<SelectListItem> DcList { get; set; } = new();
        public List<IcingStoreReceivedMasterModel> ReceivedList { get; set; } = new();
        
        public Guid CurrentIcingId { get; set; }
        public string CurrentIcingName { get; set; }

        public StoreGoodsReceived_IcingModel(IConfiguration configuration, ILogger<StoreGoodsReceived_IcingModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/StoreGoodsReceived_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreGoodsReceived_Icing");

            await LoadCurrentIcingDetailsAsync();
            if(CurrentIcingId != Guid.Empty)
            {
                await LoadDcDropdown();
                await LoadReceivedList();
            }
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            CanAdd = await _permissionService.CanAddAsync(User, "/StoreGoodsReceived_Icing");

            await LoadCurrentIcingDetailsAsync();
            if(CurrentIcingId != Guid.Empty)
            {
                await LoadDcDropdown();
                await LoadReceivedList();
            }
            return Page();
        }

        private async Task LoadCurrentIcingDetailsAsync()
        {
            var tenantId = GetTenantId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT icingid, ""BranchName"" FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId LIMIT 1;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    if (!reader.IsDBNull(0)) CurrentIcingId = reader.GetGuid(0);
                    CurrentIcingName = reader.IsDBNull(1) ? "" : reader.GetString(1);
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading icing details."); }
        }

        private async Task LoadDcDropdown()
        {
            var companyId = GetCompanyId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT DISTINCT dc_no FROM public.tblstoretoicingtransfer WHERE ""CompanyId"" = @CompanyId AND icingid = @IcingId AND status = 'Dispatched' ORDER BY dc_no DESC";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@IcingId", CurrentIcingId);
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
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT t.dc_no, t.dc_date, t.status, s.storename
                    FROM public.tblstoretoicingtransfer t
                    LEFT JOIN public.tblstore s ON t.storeid = s.storeid
                    WHERE t.""CompanyId"" = @CompanyId
                      AND t.icingid = @IcingId
                      AND t.dc_date::date = @FromDate
                      AND t.status IN ('Dispatched', 'Received')";

                if (!string.IsNullOrEmpty(SelectedDC))
                    sql += " AND t.dc_no = @SelectedDC";

                sql += " ORDER BY t.dc_date DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@IcingId", CurrentIcingId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);

                if (!string.IsNullOrEmpty(SelectedDC))
                    cmd.Parameters.AddWithValue("@SelectedDC", SelectedDC);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ReceivedList.Add(new IcingStoreReceivedMasterModel
                    {
                        DcNo = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        DcDate = reader.IsDBNull(1) ? DateTime.MinValue : reader.GetDateTime(1),
                        Status = reader.IsDBNull(2) ? "Pending" : reader.GetString(2),
                        StoreName = reader.IsDBNull(3) ? "Store" : reader.GetString(3)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading received list"); }
        }

        public async Task<JsonResult> OnGetDCDetailsAsync(string dcNo)
        {
            var items = new List<object>();
            var header = new { shopName = "", receivedBy = "", recDate = "", day = "", dcNo = dcNo };
            var companyId = GetCompanyId();
            if (string.IsNullOrEmpty(dcNo) || companyId == Guid.Empty)
                return new JsonResult(new { header, items });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                await LoadCurrentIcingDetailsAsync();

                const string headerSql = @"
                    SELECT dc_date
                    FROM public.tblstoretoicingtransfer
                    WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId
                    LIMIT 1";

                await using (var cmdHead = new NpgsqlCommand(headerSql, con))
                {
                    cmdHead.Parameters.AddWithValue("@DcNo", dcNo);
                    cmdHead.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var readerHead = await cmdHead.ExecuteReaderAsync();
                    if (await readerHead.ReadAsync())
                    {
                        if(!readerHead.IsDBNull(0)){
                            DateTime dcDate = readerHead.GetDateTime(0);
                            header = new
                            {
                                shopName = CurrentIcingName,
                                receivedBy = "",
                                recDate = dcDate.ToString("dd-MM-yyyy"),
                                day = dcDate.DayOfWeek.ToString(),
                                dcNo = dcNo
                            };
                        }
                    }
                }

                const string sql = @"
                    SELECT c.""IngreCategory"" as category, i.""IngredientName"" as itemname, t.transfer_qty, p.status, t.unit
                    FROM public.tbltransstoretoicingtransfer t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    JOIN public.tblstoretoicingtransfer p ON t.dc_no = p.dc_no AND t.""CompanyId"" = p.""CompanyId""
                    WHERE t.dc_no = @DcNo AND t.""CompanyId"" = @CompanyId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        group = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        item = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        qty = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                        status = reader.IsDBNull(3) ? "Pending" : reader.GetString(3),
                        unit = reader.IsDBNull(4) ? "" : reader.GetString(4)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching DC details"); }
            return new JsonResult(new { header, items });
        }

        public async Task<IActionResult> OnPostGoToEntry(string dcNo)
        {
            if (!await _permissionService.CanAddAsync(User, "/StoreGoodsReceived_Icing"))
                return RedirectToPage("/AccessDenied");

            if (string.IsNullOrEmpty(dcNo)) return Page();
            TempData["SecureDcNo"] = dcNo;
            return RedirectToPage("/StoreGoodsReceivedEntry_Icing");
        }
    }
}
