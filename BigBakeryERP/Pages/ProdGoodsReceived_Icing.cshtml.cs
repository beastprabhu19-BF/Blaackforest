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
    public class IcingReceivedMasterModel
    {
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string RequestNo { get; set; }
        public string Status { get; set; }
    }

    [Authorize]
    public class ProdGoodsReceived_IcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProdGoodsReceived_IcingModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedDC { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        public List<SelectListItem> DcList { get; set; } = new();
        public List<IcingReceivedMasterModel> ReceivedList { get; set; } = new();
        
        public Guid CurrentIcingId { get; set; }
        public string CurrentIcingName { get; set; }

        public ProdGoodsReceived_IcingModel(IConfiguration configuration, ILogger<ProdGoodsReceived_IcingModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/ProdGoodsReceived_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/ProdGoodsReceived_Icing");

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
            CanAdd = await _permissionService.CanAddAsync(User, "/ProdGoodsReceived_Icing");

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
                const string sql = @"
                    SELECT DISTINCT dc_no 
                    FROM (
                        SELECT dc_no FROM public.tblprodicingtransfer WHERE ""CompanyId"" = @CompanyId AND icingid = @IcingId AND dispatched = true
                        UNION ALL
                        SELECT dc_no FROM public.tblproductiontoicingdirect WHERE ""CompanyId"" = @CompanyId AND to_icingid = @IcingId AND status = 'Dispatched'
                    ) combined
                    ORDER BY dc_no DESC";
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
                    SELECT dc_no, dc_date, requestno, status
                    FROM (
                        SELECT dc_no, dc_date, requestno, status, ""CompanyId"", icingid FROM public.tblprodicingtransfer WHERE dispatched = true
                        UNION ALL
                        SELECT dc_no, dc_date, '' as requestno, status, ""CompanyId"", to_icingid as icingid FROM public.tblproductiontoicingdirect WHERE status IN ('Dispatched', 'Received')
                    ) combined
                    WHERE ""CompanyId"" = @CompanyId
                      AND icingid = @IcingId
                      AND dc_date::date = @FromDate";

                if (!string.IsNullOrEmpty(SelectedDC))
                    sql += " AND dc_no = @SelectedDC";

                sql += " ORDER BY dc_date DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@IcingId", CurrentIcingId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);

                if (!string.IsNullOrEmpty(SelectedDC))
                    cmd.Parameters.AddWithValue("@SelectedDC", SelectedDC);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    DateTime dcDateValue = DateTime.MinValue;
                    if (!reader.IsDBNull(1)) dcDateValue = reader.GetDateTime(1);

                    ReceivedList.Add(new IcingReceivedMasterModel
                    {
                        DcNo = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        DcDate = dcDateValue,
                        RequestNo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        Status = reader.IsDBNull(3) ? "Pending" : reader.GetString(3)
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
                    SELECT dc_date FROM public.tblprodicingtransfer WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId
                    UNION ALL
                    SELECT dc_date FROM public.tblproductiontoicingdirect WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId
                    LIMIT 1";

                await using (var cmdHead = new NpgsqlCommand(headerSql, con))
                {
                    cmdHead.Parameters.AddWithValue("@DcNo", dcNo);
                    cmdHead.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var readerHead = await cmdHead.ExecuteReaderAsync();
                    if (await readerHead.ReadAsync())
                    {
                        string dDateStr = readerHead.IsDBNull(0) ? "" : readerHead.GetDateTime(0).ToString();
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
                    SELECT c.category, i.itemname, t.received_qty, p.status
                    FROM public.tbltransprodicingtransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblprodicingtransfer p ON t.dc_no = p.dc_no AND t.""CompanyId"" = p.""CompanyId""
                    WHERE t.dc_no = @DcNo AND t.""CompanyId"" = @CompanyId
                    
                    UNION ALL
                    
                    SELECT c.category, i.itemname, t.transfer_qty as received_qty, p.status
                    FROM public.tbltransproductiontoicingdirect t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblproductiontoicingdirect p ON t.dc_no = p.dc_no AND t.""CompanyId"" = p.""CompanyId""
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
                        status = reader.IsDBNull(3) ? "Pending" : reader.GetString(3) 
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching DC details"); }
            return new JsonResult(new { header, items });
        }

        public async Task<IActionResult> OnPostGoToEntry(string dcNo)
        {
            if (!await _permissionService.CanAddAsync(User, "/ProdGoodsReceived_Icing"))
                return RedirectToPage("/AccessDenied");

            if (string.IsNullOrEmpty(dcNo)) return Page();
            TempData["SecureDcNo"] = dcNo;
            return RedirectToPage("/ProdGoodsReceivedEntry_Icing");
        }
    }
}
