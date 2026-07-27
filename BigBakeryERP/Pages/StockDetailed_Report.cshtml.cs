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
    public class StockDetailed_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockDetailed_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> BranchList { get; set; } = new();
        public List<SelectListItem> CategoryList { get; set; } = new();

        public StockDetailed_ReportModel(IConfiguration configuration, ILogger<StockDetailed_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/StockDetailed_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchesAsync();
            await LoadCategoriesAsync();
            return Page();
        }

        private async Task LoadBranchesAsync()
        {
            BranchList = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            if (IsAdmin)
            {
                BranchList.Add(new SelectListItem { Value = "", Text = "All Branches" });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql;
                if (IsAdmin)
                {
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"CompanyId\" = @CompanyId ORDER BY \"BranchName\"";
                }
                else
                {
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"TenantId\" = @TenantId AND \"CompanyId\" = @CompanyId";
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (!IsAdmin)
                {
                    var userTenantId = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(userTenantId, out Guid tid))
                    {
                        cmd.Parameters.AddWithValue("@TenantId", tid);
                    }
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var item = new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    };

                    if (!IsAdmin)
                    {
                        item.Selected = true;
                    }

                    BranchList.Add(item);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branch list for StockDetailed_Report.");
            }
        }

        private async Task LoadCategoriesAsync()
        {
            CategoryList = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All Categories" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY ""category"";";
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
                _logger.LogError(ex, "Error loading categories for StockDetailed_Report.");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] Guid? branchId,
            [FromForm] int categoryId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate,
            [FromForm] string stockType, // "With0" or "Without0"
            [FromForm] string displayType // "All", "OnlyQuantity", "OnlyValue"
        )
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            bool isAdmin = role == "Admin";

            if (!isAdmin)
            {
                var userTenantId = User.FindFirst("TenantId")?.Value;
                if (Guid.TryParse(userTenantId, out Guid tid))
                {
                    branchId = tid;
                }
            }

            var reportRows = new List<dynamic>();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string selectedBranchName = "All Branches";
            if (branchId.HasValue)
            {
                using var cmdName = new NpgsqlCommand(@"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @Tid", con);
                cmdName.Parameters.AddWithValue("@Tid", branchId.Value);
                var bRes = await cmdName.ExecuteScalarAsync();
                if (bRes != null) selectedBranchName = bRes.ToString()!;
            }

            string storeInfo = $"Branch : {selectedBranchName} - Detailed Stock Flow Report from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";

            var sqlBuilder = new StringBuilder();

            sqlBuilder.Append(@"
                WITH cur_stock AS (
                    SELECT itemid, SUM(NULLIF(quantity, '')::numeric) AS qty
                    FROM tblstock
                    WHERE 1=1 ");

            if (branchId.HasValue)
                sqlBuilder.Append(@" AND ""TenantId"" = @BranchId ");

            sqlBuilder.Append(@"
                    GROUP BY itemid
                ),
                rec_period AS (
                    SELECT td.itemid, 
                           SUM(NULLIF(td.received_qty::text, '')::numeric) AS qty,
                           SUM(NULLIF(td.received_qty::text, '')::numeric * COALESCE(i.mrpprice, i.rate, 0)) AS amt
                    FROM tbltransgoodreceived td
                    JOIN tblgoodreceived th ON td.dc_no = th.dc_no
                    JOIN tblitems i ON td.itemid = i.itemid
                    WHERE th.recdate >= @FromDate AND th.recdate <= @ToDate ");

            if (branchId.HasValue)
                sqlBuilder.Append(@" AND th.""TenantId"" = @BranchId ");

            sqlBuilder.Append(@"
                    GROUP BY td.itemid
                ),
                rec_after AS (
                    SELECT td.itemid, 
                           SUM(NULLIF(td.received_qty::text, '')::numeric) AS qty
                    FROM tbltransgoodreceived td
                    JOIN tblgoodreceived th ON td.dc_no = th.dc_no
                    WHERE th.recdate > @ToDate ");

            if (branchId.HasValue)
                sqlBuilder.Append(@" AND th.""TenantId"" = @BranchId ");

            sqlBuilder.Append(@"
                    GROUP BY td.itemid
                ),
                sales_period AS (
                    SELECT td.itemid,
                           SUM(td.quantity::numeric) AS qty,
                           SUM(td.amount::numeric) AS amt
                    FROM tbltranssales td
                    JOIN tblsales th ON td.salesid = th.salesid
                    WHERE th.billdate >= @FromDate AND th.billdate <= @ToDate AND th.cancelstatus = false ");

            if (branchId.HasValue)
                sqlBuilder.Append(@" AND th.""TenantId"" = @BranchId ");

            sqlBuilder.Append(@"
                    GROUP BY td.itemid
                ),
                sales_after AS (
                    SELECT td.itemid,
                           SUM(td.quantity::numeric) AS qty
                    FROM tbltranssales td
                    JOIN tblsales th ON td.salesid = th.salesid
                    WHERE th.billdate > @ToDate AND th.cancelstatus = false ");

            if (branchId.HasValue)
                sqlBuilder.Append(@" AND th.""TenantId"" = @BranchId ");

            sqlBuilder.Append(@"
                    GROUP BY td.itemid
                ),
                ret_period AS (
                    SELECT td.stockid::int AS itemid,
                           SUM(NULLIF(td.quantity::text, '')::numeric) AS qty,
                           SUM(COALESCE(td.amount::numeric, NULLIF(td.quantity::text, '')::numeric * COALESCE(i.mrpprice, i.rate, 0))) AS amt
                    FROM tbltransstockreturn td
                    JOIN tblstockreturn th ON td.retno = th.retno
                    JOIN tblitems i ON td.stockid::int = i.itemid
                    WHERE th.retdate >= @FromDate AND th.retdate <= @ToDate ");

            if (branchId.HasValue)
                sqlBuilder.Append(@" AND th.""TenantId"" = @BranchId ");

            sqlBuilder.Append(@"
                    GROUP BY td.stockid::int
                ),
                ret_after AS (
                    SELECT td.stockid::int AS itemid,
                           SUM(NULLIF(td.quantity::text, '')::numeric) AS qty
                    FROM tbltransstockreturn td
                    JOIN tblstockreturn th ON td.retno = th.retno
                    WHERE th.retdate > @ToDate ");

            if (branchId.HasValue)
                sqlBuilder.Append(@" AND th.""TenantId"" = @BranchId ");

            sqlBuilder.Append(@"
                    GROUP BY td.stockid::int
                )
                SELECT 
                    c.category,
                    i.itemname,
                    COALESCE(i.mrpprice, i.rate, 0) AS unitprice,
                    COALESCE(cs.qty, 0) AS current_stock,
                    COALESCE(rp.qty, 0) AS rec_qty,
                    COALESCE(rp.amt, 0) AS rec_amt,
                    COALESCE(ra.qty, 0) AS rec_after_qty,
                    COALESCE(sp.qty, 0) AS sale_qty,
                    COALESCE(sp.amt, 0) AS sale_amt,
                    COALESCE(sa.qty, 0) AS sale_after_qty,
                    COALESCE(rtp.qty, 0) AS ret_qty,
                    COALESCE(rtp.amt, 0) AS ret_amt,
                    COALESCE(rta.qty, 0) AS ret_after_qty
                FROM tblitems i
                JOIN tblcategory c ON i.categoryid = c.categoryid
                LEFT JOIN cur_stock cs ON i.itemid = cs.itemid
                LEFT JOIN rec_period rp ON i.itemid = rp.itemid
                LEFT JOIN rec_after ra ON i.itemid = ra.itemid
                LEFT JOIN sales_period sp ON i.itemid = sp.itemid
                LEFT JOIN sales_after sa ON i.itemid = sa.itemid
                LEFT JOIN ret_period rtp ON i.itemid = rtp.itemid
                LEFT JOIN ret_after rta ON i.itemid = rta.itemid
                WHERE i.""CompanyId"" = @CompanyId
            ");

            if (categoryId > 0)
            {
                sqlBuilder.Append(@" AND i.categoryid = @CategoryId ");
            }

            sqlBuilder.Append(@" ORDER BY c.category, i.itemname;");

            await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

            if (branchId.HasValue)
                cmd.Parameters.AddWithValue("@BranchId", branchId.Value);

            if (categoryId > 0)
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);

            decimal totalOpQty = 0, totalOpAmt = 0;
            decimal totalRecQty = 0, totalRecAmt = 0;
            decimal totalSaleQty = 0, totalSaleAmt = 0;
            decimal totalRetQty = 0, totalRetAmt = 0;
            decimal totalCloseQty = 0, totalCloseAmt = 0;

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string category = reader["category"].ToString() ?? "";
                    string itemname = reader["itemname"].ToString() ?? "";
                    decimal unitprice = Convert.ToDecimal(reader["unitprice"]);

                    decimal currentStock = Convert.ToDecimal(reader["current_stock"]);
                    decimal recQty = Convert.ToDecimal(reader["rec_qty"]);
                    decimal recAmt = Convert.ToDecimal(reader["rec_amt"]);
                    if (recAmt == 0 && recQty > 0) recAmt = recQty * unitprice;

                    decimal recAfterQty = Convert.ToDecimal(reader["rec_after_qty"]);

                    decimal saleQty = Convert.ToDecimal(reader["sale_qty"]);
                    decimal saleAmt = Convert.ToDecimal(reader["sale_amt"]);
                    if (saleAmt == 0 && saleQty > 0) saleAmt = saleQty * unitprice;

                    decimal saleAfterQty = Convert.ToDecimal(reader["sale_after_qty"]);

                    decimal retQty = Convert.ToDecimal(reader["ret_qty"]);
                    decimal retAmt = Convert.ToDecimal(reader["ret_amt"]);
                    if (retAmt == 0 && retQty > 0) retAmt = retQty * unitprice;

                    decimal retAfterQty = Convert.ToDecimal(reader["ret_after_qty"]);

                    // Closing Stock at ToDate
                    decimal closingStockQty = currentStock + (saleAfterQty + retAfterQty - recAfterQty);
                    decimal closingStockAmt = closingStockQty * unitprice;

                    // OP Stock at FromDate
                    decimal opStockQty = closingStockQty - recQty + saleQty + retQty;
                    decimal opStockAmt = opStockQty * unitprice;

                    // Filter: StockType (Without0 filters out rows with closingStockQty == 0 && opStockQty == 0 && recQty == 0 && saleQty == 0)
                    if (stockType == "Without0")
                    {
                        if (closingStockQty == 0 && opStockQty == 0 && recQty == 0 && saleQty == 0 && retQty == 0)
                        {
                            continue;
                        }
                    }

                    totalOpQty += opStockQty;
                    totalOpAmt += opStockAmt;
                    totalRecQty += recQty;
                    totalRecAmt += recAmt;
                    totalSaleQty += saleQty;
                    totalSaleAmt += saleAmt;
                    totalRetQty += retQty;
                    totalRetAmt += retAmt;
                    totalCloseQty += closingStockQty;
                    totalCloseAmt += closingStockAmt;

                    reportRows.Add(new
                    {
                        category = category,
                        item = itemname,
                        unitPrice = unitprice,
                        opQty = opStockQty.ToString("0.##"),
                        opAmt = opStockAmt.ToString("0.00"),
                        recQty = recQty.ToString("0.##"),
                        recAmt = recAmt.ToString("0.00"),
                        saleQty = saleQty.ToString("0.##"),
                        saleAmt = saleAmt.ToString("0.00"),
                        retQty = retQty.ToString("0.##"),
                        retAmt = retAmt.ToString("0.00"),
                        closeQty = closingStockQty.ToString("0.##"),
                        closeAmt = closingStockAmt.ToString("0.00")
                    });
                }

                return new JsonResult(new
                {
                    success = true,
                    rows = reportRows,
                    storeInfo = storeInfo,
                    totals = new
                    {
                        opQty = totalOpQty.ToString("0.##"),
                        opAmt = totalOpAmt.ToString("0.00"),
                        recQty = totalRecQty.ToString("0.##"),
                        recAmt = totalRecAmt.ToString("0.00"),
                        saleQty = totalSaleQty.ToString("0.##"),
                        saleAmt = totalSaleAmt.ToString("0.00"),
                        retQty = totalRetQty.ToString("0.##"),
                        retAmt = totalRetAmt.ToString("0.00"),
                        closeQty = totalCloseQty.ToString("0.##"),
                        closeAmt = totalCloseAmt.ToString("0.00")
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating StockDetailed Report.");
                return new JsonResult(new { success = false, message = "An error occurred: " + ex.Message });
            }
        }
    }
}
