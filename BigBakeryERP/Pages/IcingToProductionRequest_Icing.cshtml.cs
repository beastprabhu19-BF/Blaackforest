using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Services;
using Npgsql;
using System.Text;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class IcingToProductionRequestModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IcingToProductionRequestModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> ProductionUnits { get; set; }

        [BindProperty] public string ReqNo { get; set; }
        [BindProperty] public DateTime ReqDate { get; set; } = DateTime.Today;
        [BindProperty] public string OrderBy { get; set; }
        [BindProperty] public Guid? SelectedProductionId { get; set; }
        [BindProperty] public List<StockRequestItem> RequestItems { get; set; }

        [BindProperty(SupportsGet = true)] public DateTime FilterFromDate { get; set; } = DateTime.Today;
        [BindProperty(SupportsGet = true)] public DateTime FilterToDate { get; set; } = DateTime.Today;

        public List<StockRequestRow> RecentRequests { get; set; } = new List<StockRequestRow>();
        public Guid CurrentIcingId { get; set; }
        public string CurrentIcingName { get; set; }

        public IcingToProductionRequestModel(IConfiguration configuration, ILogger<IcingToProductionRequestModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            Categories = new List<SelectListItem>();
            ProductionUnits = new List<SelectListItem>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/IcingToProductionRequest_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/IcingToProductionRequest_Icing");

            await LoadCurrentIcingDetailsAsync();
            ReqNo = await GetNextRequestNoAsync();

            await Task.WhenAll(
                LoadCategoriesAsync(),
                LoadProductionUnitsAsync(),
                LoadRecentRequestsAsync()
            );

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

        private async Task<string> GetNextRequestNoAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || CurrentIcingId == Guid.Empty) return "1";
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT COALESCE(MAX(CAST(requestno AS INTEGER)), 0) + 1 FROM public.tblicingproductionrequest WHERE icingid = @IcingId AND ""CompanyId"" = @CompanyId AND prodbranch = 'IP'";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@IcingId", CurrentIcingId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString() ?? "1";
            }
            catch { return "1"; }
        }

        private async Task LoadCategoriesAsync()
        {
            Categories = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All Categories" } };
            var companyId = GetCompanyId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId AND ""ProductionType"" = 'P' ORDER BY ""category"";";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem { Value = reader.GetInt32(0).ToString(), Text = reader.GetString(1) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading categories."); }
        }

        private async Task LoadProductionUnitsAsync()
        {
            ProductionUnits = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- Select Production Unit --" } };
            var companyId = GetCompanyId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT productionid, productionname FROM public.tblproduction WHERE companyid = @CompanyId ORDER BY productionname;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ProductionUnits.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading production units."); }
        }

        public async Task<JsonResult> OnGetItemsAsync(int categoryId)
        {
            var companyId = GetCompanyId();
            var items = new List<StockRequestItem>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                var sqlBuilder = new StringBuilder(@"
                    SELECT i.""itemid"", i.""itemname"", c.""category"", i.""categoryid"", COALESCE(u.""UomName"", i.uom, 'Nos') AS Unit
                    FROM public.tblitems i
                    JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE i.""CompanyId"" = @CompanyId AND c.""ProductionType"" = 'P'
                ");
                if (categoryId > 0) sqlBuilder.Append(@" AND i.""categoryid"" = @CategoryId");
                sqlBuilder.Append(@" ORDER BY i.""itemname"";");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                if (categoryId > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new StockRequestItem
                    {
                        ItemId = reader.GetInt32(0),
                        Item = reader.GetString(1),
                        Category = reader.GetString(2),
                        CategoryId = reader.GetInt32(3),
                        Unit = reader.GetString(4),
                        Qty = 0
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items."); }
            return new JsonResult(items);
        }

        public async Task<JsonResult> OnPostSubmitRequestAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/IcingToProductionRequest_Icing"))
                return new JsonResult(new { success = false, message = "Access Denied" });

            var companyId = GetCompanyId();

            if (RequestItems == null || !RequestItems.Any())
                return new JsonResult(new { success = false, message = "No items in the request." });

            if (SelectedProductionId == null || SelectedProductionId == Guid.Empty)
                return new JsonResult(new { success = false, message = "Production Unit is required." });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await LoadCurrentIcingDetailsAsync();
            if (CurrentIcingId == Guid.Empty)
                return new JsonResult(new { success = false, message = "Current user is not associated with an Icing Unit." });

            await using var transaction = await con.BeginTransactionAsync();
            try
            {
                decimal totalQty = RequestItems.Sum(x => x.Qty);
                string entryTime = DateTime.Now.ToString("hh:mm tt");

                const string headerSql = @"
                    INSERT INTO public.tblicingproductionrequest (requestno, requestdate, totalqty, status, iscancel, isaccepted, ""CompanyId"", requestby, prodbranch, requestentrytime, productionid, icingid)
                    VALUES (@No, @Date, @Qty, 'Pending', 0, 0, @Cid, @By, 'IP', @Time, @Pid, @IcingId)";

                await using (var cmd = new NpgsqlCommand(headerSql, con, transaction))
                {
                    cmd.Parameters.AddWithValue("@No", ReqNo);
                    cmd.Parameters.AddWithValue("@Date", ReqDate);
                    cmd.Parameters.AddWithValue("@Qty", totalQty.ToString());
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    cmd.Parameters.AddWithValue("@By", OrderBy ?? "");
                    cmd.Parameters.AddWithValue("@Time", entryTime);
                    cmd.Parameters.AddWithValue("@Pid", SelectedProductionId);
                    cmd.Parameters.AddWithValue("@IcingId", CurrentIcingId);
                    await cmd.ExecuteNonQueryAsync();
                }

                const string detailSql = @"
                    INSERT INTO public.tbltransicingproductionrequest (requestid, categoryid, itemid, units, received_qty, order_qty, orderdate, delaydate, ""CompanyId"", icingid)
                    VALUES (@Rid, @Cid, @Iid, @Unit, 0, @Qty, @Date, @Date, @CompId, @IcingId)";

                foreach (var item in RequestItems)
                {
                    await using (var cmd = new NpgsqlCommand(detailSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Rid", ReqNo);
                        cmd.Parameters.AddWithValue("@Cid", item.CategoryId);
                        cmd.Parameters.AddWithValue("@Iid", item.ItemId);
                        cmd.Parameters.AddWithValue("@Unit", item.Unit ?? "");
                        cmd.Parameters.AddWithValue("@Qty", item.Qty);
                        cmd.Parameters.AddWithValue("@Date", ReqDate);
                        cmd.Parameters.AddWithValue("@CompId", companyId);
                        cmd.Parameters.AddWithValue("@IcingId", CurrentIcingId);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, message = "Request submitted successfully!" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error submitting icing production request.");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }

        private async Task LoadRecentRequestsAsync()
        {
            RecentRequests.Clear();
            var companyId = GetCompanyId();
            try
            {
                await LoadCurrentIcingDetailsAsync();
                if (CurrentIcingId == Guid.Empty) return;

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT requestno, requestdate, totalqty, status, requestby
                    FROM public.tblicingproductionrequest
                    WHERE ""CompanyId"" = @Cid AND icingid = @IcingId AND prodbranch = 'IP'
                      AND requestdate >= @From AND requestdate <= @To
                    ORDER BY CAST(requestno AS INTEGER) DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@IcingId", CurrentIcingId);
                cmd.Parameters.AddWithValue("@From", FilterFromDate);
                cmd.Parameters.AddWithValue("@To", FilterToDate);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    RecentRequests.Add(new StockRequestRow
                    {
                        RequestNo = reader.GetString(0),
                        RequestDate = reader.GetDateTime(1),
                        TotalQty = decimal.TryParse(reader.GetString(2), out var q) ? q : 0,
                        Status = reader.GetString(3),
                        RequestBy = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        BranchName = CurrentIcingName,
                        ProdBranch = "IP"
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading recent requests."); }
        }

        public async Task<JsonResult> OnGetDetailItemsAsync(string requestNo)
        {
            var companyId = GetCompanyId();
            var details = new List<object>();
            try
            {
                await LoadCurrentIcingDetailsAsync();
                var icingId = CurrentIcingId;

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT c.category, i.itemname, t.order_qty, t.received_qty, t.units
                    FROM public.tbltransicingproductionrequest t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON t.categoryid = c.categoryid
                    WHERE t.requestid = @No AND t.""CompanyId"" = @Cid AND t.icingid = @IcingId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@No", requestNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@IcingId", icingId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new {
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
    }
}
