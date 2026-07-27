using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class IcingGoodsMissing_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IcingGoodsMissing_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> CategoryList { get; set; } = new();
        public List<SelectListItem> BranchList { get; set; } = new();
        public List<SelectListItem> ItemList { get; set; } = new();
        public bool IsAdmin { get; set; }

        public IcingGoodsMissing_ReportModel(
            IConfiguration configuration, 
            ILogger<IcingGoodsMissing_ReportModel> logger, 
            ITenantAccessor tenantAccessor, 
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/IcingGoodsMissing_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadCategoriesAsync();
            await LoadBranchListAsync();
            await LoadItemListAsync();

            return Page();
        }

        private async Task LoadCategoriesAsync()
        {
            CategoryList = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT categoryid, category FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY category;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    CategoryList.Add(new SelectListItem
                    {
                        Value = reader["categoryid"].ToString(),
                        Text = reader["category"].ToString()
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories.");
            }
        }

        private async Task LoadBranchListAsync()
        {
            BranchList = new List<SelectListItem> { new SelectListItem { Value = "", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT DISTINCT ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var name = reader.GetString(0);
                    BranchList.Add(new SelectListItem
                    {
                        Value = name,
                        Text = name
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches");
            }
        }

        private async Task LoadItemListAsync()
        {
            ItemList = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT itemid, itemname FROM public.tblitems WHERE ""CompanyId"" = @CompanyId ORDER BY itemname;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ItemList.Add(new SelectListItem
                    {
                        Value = reader["itemid"].ToString(),
                        Text = reader["itemname"].ToString()
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading items.");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] string branchName,
            [FromForm] int categoryId,
            [FromForm] int itemId,
            [FromForm] string dateColumnType,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate)
        {
            if (!await _permissionService.CanViewAsync(User, "/IcingGoodsMissing_Report"))
            {
                return new JsonResult(new { success = false, message = "Access denied." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var reportRows = new List<dynamic>();
            var sqlBuilder = new StringBuilder();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string selectedBranchName = string.IsNullOrEmpty(branchName) ? "All Branch" : branchName;
            string selectedGroupName = "All Group";
            if (categoryId > 0)
            {
                using (var cmdName = new NpgsqlCommand(@"SELECT category FROM tblcategory WHERE categoryid = @CategoryId AND ""CompanyId"" = @cid LIMIT 1", con))
                {
                    cmdName.Parameters.AddWithValue("@CategoryId", categoryId);
                    cmdName.Parameters.AddWithValue("@cid", companyId);
                    var gRes = await cmdName.ExecuteScalarAsync();
                    if (gRes != null) selectedGroupName = gRes.ToString() ?? "All Group";
                }
            }

            string selectedItemName = "All Item";
            if (itemId > 0)
            {
                using (var cmdName = new NpgsqlCommand(@"SELECT itemname FROM tblitems WHERE itemid = @ItemId AND ""CompanyId"" = @cid LIMIT 1", con))
                {
                    cmdName.Parameters.AddWithValue("@ItemId", itemId);
                    cmdName.Parameters.AddWithValue("@cid", companyId);
                    var iRes = await cmdName.ExecuteScalarAsync();
                    if (iRes != null) selectedItemName = iRes.ToString() ?? "All Item";
                }
            }

            string dateTypeLabel = (dateColumnType == "dc") ? "DC Date" : "Accepted Date";
            string reportHeaderInfo = $"Icing Goods Missing Entry Report for {selectedBranchName}, {selectedGroupName} and {selectedItemName} filtered by {dateTypeLabel} from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy}";

            sqlBuilder.Append(@"
                SELECT 
                    tm.dc_no,
                    gr.recdate AS dc_date,
                    COALESCE(tr.branchcode, gr.branchcode, '') AS branch_name,
                    gr.branchreqno AS branch_req_no,
                    c.category AS category,
                    i.itemname AS item_name,
                    i.mrpprice AS mrp,
                    CAST(COALESCE(tr.order_qty, '0') AS NUMERIC) AS order_qty,
                    CAST(COALESCE(tr.received_qty, '0') AS NUMERIC) AS accepted_qty,
                    CAST(COALESCE(tr.damage_qty, '0') AS NUMERIC) AS damage_qty,
                    CAST(COALESCE(tr.missing_qty, '0') AS NUMERIC) AS missing_qty,
                    tm.stock_in_qty,
                    tm.remaining_missing_qty AS stock_missing_qty,
                    tm.acceptedby AS entry_by,
                    mr.recdate AS accepted_date,
                    tm.reason,
                    gt.sentby,
                    gt.status,
                    de.vehicleno,
                    de.employee AS driver_name,
                    (tm.remaining_missing_qty * i.mrpprice) AS total_amount
                FROM public.tbltransgoodsmissingreceived tm
                JOIN public.tblgoodsmissingreceived mr ON tm.recid = mr.recid
                JOIN public.tblitems i ON tm.itemid = i.itemid
                JOIN public.tblcategory c ON tm.categoryid = c.categoryid
                LEFT JOIN public.tblgoodreceived gr ON tm.dc_no = gr.dc_no AND tm.""CompanyId"" = gr.""CompanyId""
                LEFT JOIN public.tbltransgoodreceived tr ON tm.dc_no = tr.dc_no AND tm.itemid = tr.itemid AND gr.""TenantId"" = tr.""TenantId""
                JOIN public.tblgoodstransfer gt ON tm.dc_no = gt.dc_no AND tm.""CompanyId"" = gt.""CompanyId""
                LEFT JOIN public.tbldispatchentry de ON tm.dc_no = de.dispatchno::text AND tm.""CompanyId"" = de.""CompanyId""
                WHERE tm.""CompanyId"" = @CompanyId
                  AND gt.transferby = 'I'
            ");

            // Date filtering
            if (dateColumnType == "dc")
            {
                sqlBuilder.Append(@" AND CAST(gr.recdate AS TIMESTAMP) >= @FromDate AND CAST(gr.recdate AS TIMESTAMP) <= @ToDate");
            }
            else
            {
                sqlBuilder.Append(@" AND CAST(mr.recdate AS TIMESTAMP) >= @FromDate AND CAST(mr.recdate AS TIMESTAMP) <= @ToDate");
            }

            if (categoryId > 0)
            {
                sqlBuilder.Append(@" AND tm.categoryid = @CategoryId");
            }

            if (itemId > 0)
            {
                sqlBuilder.Append(@" AND tm.itemid = @ItemId");
            }

            if (!string.IsNullOrEmpty(branchName))
            {
                sqlBuilder.Append(@" AND COALESCE(tr.branchcode, gr.branchcode, '') = @BranchName");
            }

            sqlBuilder.Append(@" ORDER BY mr.recdate DESC;");

            try
            {
                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddTicks(-1));

                if (categoryId > 0)
                {
                    cmd.Parameters.AddWithValue("@CategoryId", categoryId);
                }

                if (itemId > 0)
                {
                    cmd.Parameters.AddWithValue("@ItemId", itemId);
                }

                if (!string.IsNullOrEmpty(branchName))
                {
                    cmd.Parameters.AddWithValue("@BranchName", branchName);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var dcNoVal = reader["dc_no"]?.ToString() ?? "";
                    var dcDateVal = reader.IsDBNull(reader.GetOrdinal("dc_date")) 
                        ? "" 
                        : Convert.ToDateTime(reader["dc_date"]).ToString("yyyy-MM-dd h:mm tt");
                    
                    var acceptedDateVal = reader.IsDBNull(reader.GetOrdinal("accepted_date"))
                        ? ""
                        : Convert.ToDateTime(reader["accepted_date"]).ToString("dd/MM/yyyy h:mm:ss tt");

                    var driver = reader["driver_name"]?.ToString() ?? "";
                    var vehicle = reader["vehicleno"]?.ToString() ?? "";
                    var vehicleTripVal = string.IsNullOrEmpty(driver) && string.IsNullOrEmpty(vehicle)
                        ? ""
                        : $"{driver} / {vehicle}";

                    reportRows.Add(new
                    {
                        branchName = reader["branch_name"]?.ToString() ?? "",
                        dcNo = dcNoVal,
                        dcDate = dcDateVal,
                        status = reader["status"]?.ToString() ?? "Received",
                        sentBy = reader["sentby"]?.ToString() ?? "",
                        vehicleNo = vehicleTripVal,
                        category = reader["category"]?.ToString() ?? "",
                        itemName = reader["item_name"]?.ToString() ?? "",
                        mrp = Convert.ToDecimal(reader["mrp"]),
                        orderQty = Convert.ToDecimal(reader["order_qty"]),
                        acceptedQty = Convert.ToDecimal(reader["accepted_qty"]),
                        damageQty = Convert.ToDecimal(reader["damage_qty"]),
                        missingQty = Convert.ToDecimal(reader["missing_qty"]),
                        stockInQty = Convert.ToDecimal(reader["stock_in_qty"]),
                        stockMissingQty = Convert.ToDecimal(reader["stock_missing_qty"]),
                        entryBy = reader["entry_by"]?.ToString() ?? "",
                        acceptedDate = acceptedDateVal,
                        reason = reader["reason"]?.ToString() ?? "",
                        totalAmount = Convert.ToDecimal(reader["total_amount"])
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating icing goods missing report");
                return new JsonResult(new { success = false, message = "Error generating report: " + ex.Message });
            }

            return new JsonResult(new { success = true, reportHeaderInfo = reportHeaderInfo, rows = reportRows });
        }
    }
}
