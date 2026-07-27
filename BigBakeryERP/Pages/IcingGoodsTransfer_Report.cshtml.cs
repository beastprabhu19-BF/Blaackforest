using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class IcingGoodsTransfer_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IcingGoodsTransfer_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> CategoryList { get; set; } = new();
        public List<SelectListItem> BranchList { get; set; } = new();
        public List<SelectListItem> ItemList { get; set; } = new();
        public bool IsAdmin { get; set; }

        public IcingGoodsTransfer_ReportModel(IConfiguration configuration, ILogger<IcingGoodsTransfer_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/IcingGoodsTransfer_Report"))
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
                const string sql = @"SELECT ""BranchCode"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    BranchList.Add(new SelectListItem
                    {
                        Value = reader.GetString(0),
                        Text = reader.GetString(1)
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
            [FromForm] int categoryId,
            [FromForm] string branchCode,
            [FromForm] int itemId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate)
        {
            if (!await _permissionService.CanViewAsync(User, "/IcingGoodsTransfer_Report"))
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

            string selectedBranchName = string.IsNullOrEmpty(branchCode) ? "AllBranch" : "BranchCode";
            if (!string.IsNullOrEmpty(branchCode))
            {
                using (var cmdName = new NpgsqlCommand(@"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""BranchCode"" = @bcode AND ""CompanyId"" = @cid LIMIT 1", con))
                {
                    cmdName.Parameters.AddWithValue("@bcode", branchCode);
                    cmdName.Parameters.AddWithValue("@cid", companyId);
                    var bRes = await cmdName.ExecuteScalarAsync();
                    if (bRes != null) selectedBranchName = bRes.ToString() ?? branchCode;
                }
            }

            string selectedGroupName = "AllGroup";
            if (categoryId > 0)
            {
                using (var cmdName = new NpgsqlCommand(@"SELECT category FROM tblcategory WHERE categoryid = @CategoryId AND ""CompanyId"" = @cid LIMIT 1", con))
                {
                    cmdName.Parameters.AddWithValue("@CategoryId", categoryId);
                    cmdName.Parameters.AddWithValue("@cid", companyId);
                    var gRes = await cmdName.ExecuteScalarAsync();
                    if (gRes != null) selectedGroupName = gRes.ToString() ?? "AllGroup";
                }
            }

            string selectedItemName = "AllItem";
            if (itemId > 0)
            {
                using (var cmdName = new NpgsqlCommand(@"SELECT itemname FROM tblitems WHERE itemid = @ItemId AND ""CompanyId"" = @cid LIMIT 1", con))
                {
                    cmdName.Parameters.AddWithValue("@ItemId", itemId);
                    cmdName.Parameters.AddWithValue("@cid", companyId);
                    var iRes = await cmdName.ExecuteScalarAsync();
                    if (iRes != null) selectedItemName = iRes.ToString() ?? "AllItem";
                }
            }

            string reportHeaderInfo = $"Icing Goods Transfer/Damage/Missing Details Report for {selectedBranchName}, {selectedGroupName} and {selectedItemName} from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy}";

            sqlBuilder.Append(@"
                SELECT 
                    h.dc_no,
                    h.dc_date,
                    h.branchcode AS transferred_to,
                    h.requestno AS branch_req_no,
                    c.category AS category,
                    i.itemname AS item_name,
                    i.mrpprice AS mrp,
                    COALESCE(CAST(NULLIF(t.order_qty::varchar, '') AS NUMERIC), 0) AS requested_qty,
                    COALESCE(CAST(NULLIF(t.received_qty::varchar, '') AS NUMERIC), 0) AS transfer_qty,
                    COALESCE(CAST(NULLIF(r.damage_qty::varchar, '') AS NUMERIC), 0) AS damage_qty,
                    COALESCE(CAST(NULLIF(r.missing_qty::varchar, '') AS NUMERIC), 0) AS missing_qty,
                    (COALESCE(CAST(NULLIF(t.received_qty::varchar, '') AS NUMERIC), 0) * COALESCE(i.mrpprice, 0)) AS amount
                FROM public.tbltransgoodstransfer t
                JOIN public.tblgoodstransfer h ON t.dc_no = h.dc_no AND t.""CompanyId"" = h.""CompanyId""
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON t.categoryid = c.categoryid
                LEFT JOIN public.tbltransgoodreceived r ON t.dc_no = r.dc_no AND t.itemid = r.itemid
                LEFT JOIN public.tblgoodreceived gr ON r.dc_no = gr.dc_no AND r.""TenantId"" = gr.""TenantId"" AND gr.""CompanyId"" = t.""CompanyId""
                WHERE t.""CompanyId"" = @CompanyId
                  AND h.transferby = 'I'
                  AND CAST(h.dc_date AS TIMESTAMP) >= @FromDate 
                  AND CAST(h.dc_date AS TIMESTAMP) <= @ToDate
            ");

            if (categoryId > 0)
            {
                sqlBuilder.Append(@" AND t.categoryid = @CategoryId");
            }

            if (!string.IsNullOrEmpty(branchCode))
            {
                sqlBuilder.Append(@" AND h.branchcode = @BranchCode");
            }

            if (itemId > 0)
            {
                sqlBuilder.Append(@" AND t.itemid = @ItemId");
            }

            sqlBuilder.Append(@" ORDER BY h.dc_date DESC, h.dc_no, i.itemname");

            await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

            if (categoryId > 0)
            {
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);
            }

            if (!string.IsNullOrEmpty(branchCode))
            {
                cmd.Parameters.AddWithValue("@BranchCode", branchCode);
            }

            if (itemId > 0)
            {
                cmd.Parameters.AddWithValue("@ItemId", itemId);
            }

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    DateTime dcDateValue = DateTime.MinValue;
                    if (!reader.IsDBNull(1))
                    {
                        var rawDate = reader.GetValue(1);
                        if (rawDate is DateTime dt)
                        {
                            dcDateValue = dt;
                        }
                        else if (rawDate != null)
                        {
                            DateTime.TryParse(rawDate.ToString(), out dcDateValue);
                        }
                    }

                    reportRows.Add(new
                    {
                        dcNo = reader["dc_no"].ToString(),
                        dcDate = dcDateValue == DateTime.MinValue ? "" : dcDateValue.ToString("yyyy-MM-dd h:mm tt"),
                        transferredTo = reader["transferred_to"].ToString(),
                        branchReqNo = reader["branch_req_no"].ToString(),
                        category = reader["category"].ToString(),
                        itemName = reader["item_name"].ToString(),
                        mrp = Convert.ToDecimal(reader["mrp"]).ToString("0.00"),
                        requestedQty = Convert.ToDecimal(reader["requested_qty"]).ToString("0.000"),
                        transferQty = Convert.ToDecimal(reader["transfer_qty"]).ToString("0.000"),
                        damageQty = Convert.ToDecimal(reader["damage_qty"]).ToString("0.000"),
                        missingQty = Convert.ToDecimal(reader["missing_qty"]).ToString("0.000"),
                        amount = Convert.ToDecimal(reader["amount"]).ToString("0.00")
                    });
                }

                return new JsonResult(new { success = true, rows = reportRows, reportHeaderInfo = reportHeaderInfo });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Icing Goods Transfer Report.");
                return new JsonResult(new { success = false, message = "An error occurred while loading data." });
            }
        }
    }
}
