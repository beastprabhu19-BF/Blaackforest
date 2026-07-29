using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class GRN_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<GRN_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public GRN_ReportModel(IConfiguration configuration, ILogger<GRN_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<SelectListItem> Categories { get; set; } = new();

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/GRN_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadCategoriesAsync();
            return Page();
        }

        private async Task LoadCategoriesAsync()
        {
            Categories = new List<SelectListItem>
            {
                new SelectListItem { Value = "0", Text = "Select Category" }
            };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT categoryid, category 
                    FROM tblcategory 
                    WHERE ""CompanyId"" = @cid 
                    ORDER BY category";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories list for GRN/Sales Report");
            }
        }

        public async Task<JsonResult> OnGetItemsByCategoryAsync(int categoryId)
        {
            var items = new List<object>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(items);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT itemid, itemname 
                    FROM tblitems 
                    WHERE ""CompanyId"" = @cid 
                      AND (CASE WHEN ""categoryid""::text ~ '^[0-9]+$' THEN CAST(""categoryid""::text AS INTEGER) ELSE NULL END) = @catId 
                    ORDER BY itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);
                cmd.Parameters.AddWithValue("@catId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        value = reader.GetInt32(0).ToString(),
                        text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading items list for category {CategoryId}", categoryId);
            }

            return new JsonResult(items);
        }

        public async Task<JsonResult> OnGetReportDataAsync(DateTime fromDate, DateTime toDate, int categoryId, int itemId)
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId == Guid.Empty || tenantId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session expired. Please log in again." });
            }

            var grnRows = new List<object>();
            var salesRows = new List<object>();
            string storeName = "Central Store";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Store Name
                const string storeSql = @"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @tid LIMIT 1";
                await using (var cmdStore = new NpgsqlCommand(storeSql, con))
                {
                    cmdStore.Parameters.AddWithValue("@tid", tenantId);
                    var res = await cmdStore.ExecuteScalarAsync();
                    if (res != null) storeName = res.ToString();
                }

                // 2. Fetch GRN Qty Table Data
                var grnSqlBuilder = new StringBuilder(@"
                    SELECT 
                        to_char(gr.recdate, 'DD/Mon/YYYY') as rec_date,
                        COALESCE(c.category, 'Uncategorized') as category_name,
                        COALESCE(i.itemname, '') as item_name,
                        COALESCE(CAST(NULLIF(tr.received_qty::varchar, '') AS NUMERIC), 0.0) as received_qty,
                        COALESCE(gr.receivedby, '') as received_by,
                        CASE 
                            WHEN gt.transferby = 'S' THEN 'Against From Store Request-PRODCNTRL'
                            WHEN gt.transferby = 'P' THEN 'Against Request-PROD'
                            WHEN gt.transferby = 'I' THEN 'Against Request-ICING'
                            ELSE 'Against Request-PROD'
                        END as grn_type,
                        COALESCE(gr.branchreqno, '') as branch_req_no,
                        COALESCE(gr.dc_no, '') as dc_no,
                        CASE 
                            WHEN gt.transferby = 'I' THEN 'Icing'
                            WHEN gt.transferby = 'S' THEN 'Store'
                            ELSE 'Production'
                        END as production_type
                    FROM public.tblgoodreceived gr
                    JOIN public.tbltransgoodreceived tr ON gr.dc_no = tr.dc_no AND gr.""TenantId"" = tr.""TenantId""
                    LEFT JOIN public.tblitems i ON tr.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON tr.categoryid = c.categoryid
                    LEFT JOIN public.tblgoodstransfer gt ON gr.dc_no = gt.dc_no AND gr.""CompanyId"" = gt.""CompanyId""
                    WHERE gr.""CompanyId"" = @CompanyId
                      AND gr.""TenantId"" = @TenantId
                      AND gr.recdate::date >= @FromDate AND gr.recdate::date <= @ToDate");

                if (categoryId > 0)
                {
                    grnSqlBuilder.Append(" AND tr.categoryid = @CategoryId");
                }
                if (itemId > 0)
                {
                    grnSqlBuilder.Append(" AND tr.itemid = @ItemId");
                }

                grnSqlBuilder.Append(" ORDER BY gr.recdate DESC, c.category, i.itemname");

                await using (var cmdGrn = new NpgsqlCommand(grnSqlBuilder.ToString(), con))
                {
                    cmdGrn.Parameters.AddWithValue("@CompanyId", companyId);
                    cmdGrn.Parameters.AddWithValue("@TenantId", tenantId);
                    cmdGrn.Parameters.AddWithValue("@FromDate", fromDate.Date);
                    cmdGrn.Parameters.AddWithValue("@ToDate", toDate.Date);
                    if (categoryId > 0) cmdGrn.Parameters.AddWithValue("@CategoryId", categoryId);
                    if (itemId > 0) cmdGrn.Parameters.AddWithValue("@ItemId", itemId);

                    await using var rdr = await cmdGrn.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        grnRows.Add(new
                        {
                            date = rdr.GetString(0),
                            group = rdr.GetString(1),
                            item = rdr.GetString(2),
                            qty = rdr.GetDecimal(3),
                            by = rdr.GetString(4),
                            type = rdr.GetString(5),
                            reqNo = rdr.GetString(6),
                            recNo = rdr.GetString(7),
                            prodType = rdr.GetString(8)
                        });
                    }
                }

                // 3. Fetch Sales Qty Table Data
                var salesSqlBuilder = new StringBuilder(@"
                    SELECT 
                        to_char(s.billdate, 'DD/Mon/YYYY') as bill_date,
                        COALESCE(c.category, 'Uncategorized') as category_name,
                        COALESCE(i.itemname, '') as item_name,
                        SUM(COALESCE(t.quantity, 0.0)) as sales_qty
                    FROM public.tblsales s
                    JOIN public.tbltranssales t ON s.salesid = t.salesid
                    LEFT JOIN public.tblitems i ON t.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON t.categoryid = c.categoryid
                    WHERE s.""CompanyId"" = @CompanyId
                      AND s.""TenantId"" = @TenantId
                      AND s.billdate::date >= @FromDate AND s.billdate::date <= @ToDate");

                if (categoryId > 0)
                {
                    salesSqlBuilder.Append(" AND t.categoryid = @CategoryId");
                }
                if (itemId > 0)
                {
                    salesSqlBuilder.Append(" AND t.itemid = @ItemId");
                }

                salesSqlBuilder.Append(" GROUP BY s.billdate, c.category, i.itemname ORDER BY s.billdate DESC, c.category, i.itemname");

                await using (var cmdSales = new NpgsqlCommand(salesSqlBuilder.ToString(), con))
                {
                    cmdSales.Parameters.AddWithValue("@CompanyId", companyId);
                    cmdSales.Parameters.AddWithValue("@TenantId", tenantId);
                    cmdSales.Parameters.AddWithValue("@FromDate", fromDate.Date);
                    cmdSales.Parameters.AddWithValue("@ToDate", toDate.Date);
                    if (categoryId > 0) cmdSales.Parameters.AddWithValue("@CategoryId", categoryId);
                    if (itemId > 0) cmdSales.Parameters.AddWithValue("@ItemId", itemId);

                    await using var rdr = await cmdSales.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        salesRows.Add(new
                        {
                            date = rdr.GetString(0),
                            group = rdr.GetString(1),
                            item = rdr.GetString(2),
                            qty = rdr.GetDecimal(3)
                        });
                    }
                }

                return new JsonResult(new { success = true, storeName = storeName, grnRows = grnRows, salesRows = salesRows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching side-by-side GRN/Sales report data");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }
}
