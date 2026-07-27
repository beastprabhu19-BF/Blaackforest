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
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class StockRequestFromIcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockRequestFromIcingModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        public List<SelectListItem> IcingUnits { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime SelectedDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public Guid? SelectedIcingId { get; set; }

        public List<IcingRequestMaster> MasterRequests { get; set; } = new List<IcingRequestMaster>();

        public StockRequestFromIcingModel(IConfiguration configuration, ILogger<StockRequestFromIcingModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromIcing_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestFromIcing_Production");

            await Task.WhenAll(LoadIcingUnitsAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestFromIcing_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await Task.WhenAll(LoadIcingUnitsAsync(), LoadMasterRequestsAsync());
            return Page();
        }

        private async Task LoadIcingUnitsAsync()
        {
            IcingUnits = new List<SelectListItem> { new SelectListItem { Value = "", Text = "All Icing Units" } };
            var companyId = GetCompanyId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT icingid, icingname FROM public.tblicing WHERE companyid = @CompanyId ORDER BY icingname;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var id = reader.GetGuid(0);
                    IcingUnits.Add(new SelectListItem { Value = id.ToString(), Text = reader.GetString(1), Selected = SelectedIcingId == id });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading icing units."); }
        }

        private async Task LoadMasterRequestsAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Get ProductionId for current unit
                Guid? productionId = null;
                const string prodSql = @"SELECT productionid FROM public.tblbranchmaster WHERE ""TenantId"" = @Tid LIMIT 1;";
                await using (var cmd = new NpgsqlCommand(prodSql, con))
                {
                    cmd.Parameters.AddWithValue("@Tid", tenantId);
                    var res = await cmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value) productionId = (Guid)res;
                }

                if (productionId == null) return;

                var sqlBuilder = new StringBuilder();
                sqlBuilder.Append(@"
                    SELECT r.requestno, r.requestdate, r.requestentrytime, r.requestby, r.totalqty, r.status, i.icingname, r.requestid,
                           COALESCE((
                               SELECT SUM(t.received_qty) 
                               FROM public.tbltransicingproductionrequest t 
                               WHERE t.requestid = r.requestno AND t.""CompanyId"" = r.""CompanyId"" AND t.icingid = r.icingid
                           ), 0) AS received_total
                    FROM public.tblicingproductionrequest r
                    JOIN public.tblicing i ON r.icingid = i.icingid
                    WHERE r.""CompanyId"" = @Cid AND r.productionid = @Pid AND r.requestdate = @Date
                ");

                if (SelectedIcingId.HasValue && SelectedIcingId != Guid.Empty)
                {
                    sqlBuilder.Append(" AND r.icingid = @IcingId");
                }

                sqlBuilder.Append(" ORDER BY r.requestid DESC;");

                await using var cmdReq = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmdReq.Parameters.AddWithValue("@Cid", companyId);
                cmdReq.Parameters.AddWithValue("@Pid", productionId.Value);
                cmdReq.Parameters.AddWithValue("@Date", SelectedDate.Date);
                if (SelectedIcingId.HasValue && SelectedIcingId != Guid.Empty) cmdReq.Parameters.AddWithValue("@IcingId", SelectedIcingId.Value);

                await using var reader = await cmdReq.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    MasterRequests.Add(new IcingRequestMaster
                    {
                        RequestNo = reader.GetString(0),
                        RequestDate = reader.GetDateTime(1),
                        RequestTime = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        RequestBy = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        TotalQty = decimal.TryParse(reader.GetString(4), out var q) ? q : 0,
                        Status = reader.GetString(5),
                        IcingName = reader.GetString(6),
                        RequestId = reader.GetInt32(7),
                        RecvQty = reader.IsDBNull(8) ? 0 : reader.GetDecimal(8)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading icing requests."); }
        }

        public async Task<JsonResult> OnGetDetailItemsAsync(int requestId)
        {
            var companyId = GetCompanyId();
            var details = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT c.category, i.itemname, t.order_qty, t.received_qty, t.units
                    FROM public.tbltransicingproductionrequest t
                    JOIN public.tblicingproductionrequest r ON t.requestid = r.requestno 
                                                           AND t.icingid = r.icingid 
                                                           AND t.""CompanyId"" = r.""CompanyId""
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON t.categoryid = c.categoryid
                    WHERE r.requestid = @Rid AND r.""CompanyId"" = @Cid";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Rid", requestId);
                cmd.Parameters.AddWithValue("@Cid", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new
                    {
                        category = reader.GetString(0),
                        item = reader.GetString(1),
                        orderQty = reader.GetDecimal(2),
                        receivedQty = reader.GetDecimal(3),
                        unit = reader.GetString(4)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading request details."); }
            return new JsonResult(details);
        }

        public async Task<JsonResult> OnGetAllIcingItemsAsync(DateTime date)
        {
            var companyId = GetCompanyId();
            var summaryItems = new List<object>();
            const string sql = @"
                SELECT c.category, i.itemname, SUM(t.order_qty), SUM(t.received_qty)
                FROM public.tbltransicingproductionrequest t
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON t.categoryid = c.categoryid
                WHERE t.""CompanyId"" = @Cid AND t.orderdate = @Date
                GROUP BY c.category, i.itemname
                ORDER BY c.category, i.itemname";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@Date", date.Date);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    summaryItems.Add(new
                    {
                        category = reader.GetString(0),
                        item = reader.GetString(1),
                        orderQty = reader.GetDecimal(2),
                        receivedQty = reader.GetDecimal(3)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching all icing items."); }
            return new JsonResult(summaryItems);
        }


        public async Task<IActionResult> OnPostGoToTransfer(string requestNo, int requestId)
        {
            if (!await _permissionService.CanAddAsync(User, "/StockRequestFromIcing_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            TempData["SecureRequestNo"] = requestNo;
            TempData["SecurePId"] = requestId.ToString();

            return RedirectToPage("/IcingAcceptTransfer");
        }

        public async Task<JsonResult> OnGetTransferredIcingItemsAsync(DateTime date)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new List<object>());

            var items = new List<object>();

            // Fetch ProductionId for current tenant
            Guid? productionId = null;
            var tenantId = GetTenantId();
            
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (tenantId != Guid.Empty)
                {
                    const string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var prodCmd = new NpgsqlCommand(prodSql, con))
                    {
                        prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        var result = await prodCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            productionId = (Guid)result;
                        }
                    }
                }

                const string sql = @"
                    SELECT 
                        ic.icingname, 
                        gt.dc_no, 
                        i.itemname, 
                        tgt.received_qty
                    FROM public.tblprodicingtransfer gt
                    JOIN public.tbltransprodicingtransfer tgt ON gt.dc_no = tgt.dc_no AND gt.""CompanyId"" = tgt.""CompanyId"" AND gt.icingid = tgt.icingid
                    JOIN public.tblitems i ON tgt.itemid = i.itemid
                    JOIN public.tblicing ic ON gt.icingid = ic.icingid
                    WHERE gt.""CompanyId"" = @CompanyId 
                      AND gt.dc_date::date = @Date
                      AND (gt.productionid = @ProductionId OR @ProductionId IS NULL)
                    ORDER BY ic.icingname, gt.dc_no, i.itemname;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@Date", date.Date);
                cmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);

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
                _logger.LogError(ex, "Error fetching transferred icing items for date: {Date}", date);
            }

            return new JsonResult(items);
        }
    }

    public class IcingRequestMaster
    {
        public string RequestNo { get; set; }
        public DateTime RequestDate { get; set; }
        public string RequestTime { get; set; }
        public string RequestBy { get; set; }
        public decimal TotalQty { get; set; }
        public decimal RecvQty { get; set; }
        public string Status { get; set; }
        public string IcingName { get; set; }
        public int RequestId { get; set; }
    }
}
