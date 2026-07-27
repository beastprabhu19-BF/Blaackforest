using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class ProductionDispatchDetailedReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionDispatchDetailedReportModel> _logger;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> CategoryList { get; set; } = new();

        public ProductionDispatchDetailedReportModel(IConfiguration configuration, ILogger<ProductionDispatchDetailedReportModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out var id))
            {
                return id;
            }
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/ProductionDispatchDetailed_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Page();

            await LoadCategoriesAsync(companyId);
            return Page();
        }

        private async Task LoadCategoriesAsync(Guid companyId)
        {
            CategoryList = new List<SelectListItem>();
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
                _logger.LogError(ex, "Error loading categories for detailed dispatch report.");
            }
        }

        private async Task<List<BranchColumn>> LoadBranchColumnsAsync(NpgsqlConnection con, Guid companyId)
        {
            var branches = new List<BranchColumn>();
            const string sql = @"
                SELECT ""BranchCode"", ""BranchName"" 
                FROM public.tblbranchmaster 
                WHERE ""CompanyId"" = @CompanyId AND ""BranchCode"" IS NOT NULL AND ""BranchCode"" != ''
                ORDER BY ""BranchName""";
            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                branches.Add(new BranchColumn
                {
                    BranchCode = reader.GetString(0),
                    BranchName = reader.GetString(1)
                });
            }
            return branches;
        }

        public async Task<JsonResult> OnGetGenerateReportAsync(string dateStr, string categoryIds)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session expired or invalid company." });
            }

            if (!DateTime.TryParse(dateStr, out var selectedDate))
            {
                selectedDate = DateTime.Today;
            }

            var catIds = new List<int>();
            if (!string.IsNullOrEmpty(categoryIds))
            {
                catIds = categoryIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                    .Select(int.Parse)
                                    .ToList();
            }

            try
            {
                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();

                    var branches = await LoadBranchColumnsAsync(con, companyId);
                    var reportRows = await FetchReportRowsAsync(selectedDate, catIds, companyId);

                    // Filter columns: show branch when it has data on any item, otherwise don't show.
                    var activeBranchCodes = reportRows
                        .SelectMany(r => r.BranchQuantities)
                        .Where(bq => bq.Value > 0)
                        .Select(bq => bq.Key.Trim())
                        .Distinct()
                        .ToList();

                    var activeBranches = new List<BranchColumn>();
                    foreach (var code in activeBranchCodes)
                    {
                        var br = branches.FirstOrDefault(b => string.Equals(b.BranchCode.Trim(), code, StringComparison.OrdinalIgnoreCase));
                        if (br != null)
                        {
                            activeBranches.Add(br);
                        }
                        else
                        {
                            activeBranches.Add(new BranchColumn { BranchCode = code, BranchName = code });
                        }
                    }
                    activeBranches = activeBranches.OrderBy(b => b.BranchName).ToList();

                    return new JsonResult(new
                    {
                        success = true,
                        branches = activeBranches.Select(b => new { b.BranchCode, b.BranchName }).ToList(),
                        rows = reportRows
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating dynamic dispatch detailed report.");
                return new JsonResult(new { success = false, message = "An error occurred while loading report data." });
            }
        }

        private async Task<List<DispatchDetailRow>> FetchReportRowsAsync(DateTime selectedDate, List<int> catIds, Guid companyId)
        {
            var list = new List<RawDispatchItem>();

            var sqlBuilder = new StringBuilder(@"
                SELECT 
                    category,
                    subcategory,
                    itemname,
                    itemid,
                    uom,
                    branchcode,
                    qty,
                    avl_qty,
                    categoryid
                FROM (
                    -- 1. Production/Icing Transfers to Branch
                    SELECT 
                        c.category::text as category,
                        sc.""SubCategoryName""::text as subcategory,
                        i.itemname::text as itemname,
                        i.itemid as itemid,
                        COALESCE(u.""UomName"", i.uom, 'Nos')::text as uom,
                        g.branchcode::text as branchcode,
                        t.received_qty::numeric as qty,
                        COALESCE(
                            (SELECT SUM(pq.prod_qty) 
                             FROM tblproductionqty pq 
                             WHERE pq.itemid = i.itemid AND pq.""CompanyId"" = de.""CompanyId""), 
                            0
                        )::numeric as avl_qty,
                        i.categoryid as categoryid
                    FROM tbldispatchentry de
                    INNER JOIN tbltransdispatchentry tde ON de.dispatchid = tde.dispatchid
                    INNER JOIN tblgoodstransfer g ON tde.goodstransferid = g.p_id
                    INNER JOIN tbltransgoodstransfer t ON g.dc_no = t.dc_no AND g.""CompanyId"" = t.""CompanyId""
                    INNER JOIN tblitems i ON t.itemid = i.itemid
                    LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN tblsubcategory sc ON i.subcategoryid = sc.""SubCategoryId""
                    LEFT JOIN tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE de.""CompanyId"" = @CompanyId
                      AND de.dispatchdate::date = @SelectedDate::date
                      AND de.""from"" = 'Production'
                      AND tde.goodstype = 'P'

                    UNION ALL

                    -- 2. Cake Orders (from Production)
                    SELECT 
                        c.category::text as category,
                        '-'::text as subcategory,
                        COALESCE(tro.setnarration, tro.itemtype, 'Cake Order')::text as itemname,
                        COALESCE(o_i.itemid, 0) as itemid,
                        'PCS'::text as uom,
                        COALESCE(bm.""BranchCode"", o.pickuplocation)::text as branchcode,
                        tro.qty::numeric as qty,
                        COALESCE(
                            (SELECT SUM(pq.prod_qty) 
                             FROM tblproductionqty pq 
                             WHERE pq.itemid = o_i.itemid AND pq.""CompanyId"" = de.""CompanyId""), 
                            0
                        )::numeric as avl_qty,
                        COALESCE(o_i.categoryid, 0) as categoryid
                    FROM tbltransdispatchentry tde
                    INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                    INNER JOIN tblorder o ON tde.goodstransferid = o.orderid
                    INNER JOIN tbltransorder tro ON o.orderid = tro.orderid
                    LEFT JOIN LATERAL (
                        SELECT bm2.""BranchCode"", bm2.""TenantId""
                        FROM tblbranchmaster bm2
                        WHERE bm2.""CompanyId"" = de.""CompanyId""
                          AND (
                              bm2.""TenantId"" = o.""TenantId"" OR 
                              LOWER(TRIM(bm2.""BranchCode"")) = LOWER(TRIM(o.pickuplocation)) OR 
                              LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(o.pickuplocation))
                          )
                        ORDER BY 
                          CASE WHEN bm2.""TenantId"" = o.""TenantId"" THEN 1
                               WHEN LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(o.pickuplocation)) THEN 2
                               WHEN LOWER(TRIM(bm2.""BranchCode"")) = LOWER(TRIM(o.pickuplocation)) THEN 3
                               ELSE 4 END
                        LIMIT 1
                    ) bm ON true
                    LEFT JOIN tblitems o_i ON LOWER(TRIM(o_i.itemname)) = LOWER(TRIM(COALESCE(tro.setnarration, tro.itemtype))) AND o_i.""CompanyId"" = de.""CompanyId""
                    LEFT JOIN tblcategory c ON o_i.categoryid = c.categoryid
                    WHERE de.""CompanyId"" = @CompanyId
                      AND de.dispatchdate::date = @SelectedDate::date
                      AND de.""from"" = 'Production'
                      AND tde.goodstype = 'O'
                ) combined
                WHERE 1=1
            ");

            if (catIds != null && catIds.Count > 0)
            {
                sqlBuilder.Append(" AND categoryid = ANY(@CategoryIds)");
            }

            sqlBuilder.Append(" ORDER BY category, subcategory, itemname");

            using (var con = new NpgsqlConnection(_conn))
            {
                await con.OpenAsync();
                using (var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@SelectedDate", selectedDate.Date);

                    if (catIds != null && catIds.Count > 0)
                    {
                        cmd.Parameters.AddWithValue("@CategoryIds", catIds.ToArray());
                    }

                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            list.Add(new RawDispatchItem
                            {
                                Category = reader.IsDBNull(0) ? "-" : reader.GetString(0),
                                SubCategory = reader.IsDBNull(1) ? "-" : reader.GetString(1),
                                ItemName = reader.IsDBNull(2) ? "-" : reader.GetString(2),
                                ItemId = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                                Uom = reader.IsDBNull(4) ? "Nos" : reader.GetString(4),
                                BranchCode = reader.IsDBNull(5) ? "" : reader.GetString(5).Trim(),
                                Qty = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6),
                                AvlQty = reader.IsDBNull(7) ? 0 : reader.GetDecimal(7)
                            });
                        }
                    }
                }
            }

            // Pivot the list in memory
            var grouped = list
                .GroupBy(r => new { r.Category, r.SubCategory, r.ItemName, r.ItemId, r.Uom, r.AvlQty })
                .Select(g => new DispatchDetailRow
                {
                    Category = g.Key.Category,
                    SubCategory = g.Key.SubCategory,
                    ItemName = g.Key.ItemName,
                    ItemId = g.Key.ItemId,
                    Uom = g.Key.Uom,
                    AvlQty = g.Key.AvlQty,
                    BranchQuantities = g.GroupBy(x => x.BranchCode.Trim())
                                       .ToDictionary(k => k.Key, v => v.Sum(x => x.Qty))
                })
                .ToList();

            return grouped;
        }

        public async Task<IActionResult> OnPostExportToExcelAsync(string dateStr, string categoryIds)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Page();

            if (!DateTime.TryParse(dateStr, out var selectedDate))
            {
                selectedDate = DateTime.Today;
            }

            var catIds = new List<int>();
            if (!string.IsNullOrEmpty(categoryIds))
            {
                catIds = categoryIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                    .Select(int.Parse)
                                    .ToList();
            }

            List<BranchColumn> branches;
            using (var con = new NpgsqlConnection(_conn))
            {
                await con.OpenAsync();
                branches = await LoadBranchColumnsAsync(con, companyId);
            }

            var reportRows = await FetchReportRowsAsync(selectedDate, catIds, companyId);

            // Filter columns: show branch when it has data on any item, otherwise don't show.
            var activeBranchCodes = reportRows
                .SelectMany(r => r.BranchQuantities)
                .Where(bq => bq.Value > 0)
                .Select(bq => bq.Key.Trim())
                .Distinct()
                .ToList();

            var activeBranches = new List<BranchColumn>();
            foreach (var code in activeBranchCodes)
            {
                var br = branches.FirstOrDefault(b => string.Equals(b.BranchCode.Trim(), code, StringComparison.OrdinalIgnoreCase));
                if (br != null)
                {
                    activeBranches.Add(br);
                }
                else
                {
                    activeBranches.Add(new BranchColumn { BranchCode = code, BranchName = code });
                }
            }
            activeBranches = activeBranches.OrderBy(b => b.BranchName).ToList();

            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Dispatch Detailed");
                
                // Add header info
                worksheet.Cell(1, 1).Value = "DISPATCH DETAILED REPORT";
                worksheet.Cell(1, 1).Style.Font.Bold = true;
                worksheet.Cell(1, 1).Style.Font.FontSize = 14;
                worksheet.Cell(2, 1).Value = $"Date: {selectedDate:dd/MM/yyyy}";
                worksheet.Cell(2, 1).Style.Font.Italic = true;

                var startRow = 4;
                worksheet.Cell(startRow, 1).Value = "Category";
                worksheet.Cell(startRow, 2).Value = "SubCategory";
                worksheet.Cell(startRow, 3).Value = "Item Name";
                worksheet.Cell(startRow, 4).Value = "AvlQty";
                worksheet.Cell(startRow, 5).Value = "UOM";

                var col = 6;
                foreach (var b in activeBranches)
                {
                    worksheet.Cell(startRow, col).Value = b.BranchName;
                    col++;
                }

                var headerRange = worksheet.Range(startRow, 1, startRow, col - 1);
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#3598dc");
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Border.SetOutsideBorder(XLBorderStyleValues.Thin);

                var currentRow = startRow + 1;
                foreach (var r in reportRows)
                {
                    worksheet.Cell(currentRow, 1).Value = r.Category;
                    worksheet.Cell(currentRow, 2).Value = r.SubCategory;
                    worksheet.Cell(currentRow, 3).Value = r.ItemName;
                    
                    var avlCell = worksheet.Cell(currentRow, 4);
                    avlCell.Value = r.AvlQty;
                    avlCell.Style.NumberFormat.Format = "0.0000";

                    worksheet.Cell(currentRow, 5).Value = r.Uom;

                    col = 6;
                    foreach (var b in activeBranches)
                    {
                        r.BranchQuantities.TryGetValue(b.BranchCode.Trim(), out var qty);
                        var qtyCell = worksheet.Cell(currentRow, col);
                        qtyCell.Value = qty;
                        qtyCell.Style.NumberFormat.Format = qty > 0 ? "0.000" : "0";
                        col++;
                    }
                    currentRow++;
                }

                worksheet.Columns().AdjustToContents();

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"DispatchDetailed_Report_{selectedDate:yyyyMMdd}.xlsx");
                }
            }
        }
    }

    public class BranchColumn
    {
        public string BranchCode { get; set; } = "";
        public string BranchName { get; set; } = "";
    }

    public class RawDispatchItem
    {
        public string Category { get; set; } = "";
        public string SubCategory { get; set; } = "";
        public string ItemName { get; set; } = "";
        public int ItemId { get; set; }
        public string Uom { get; set; } = "";
        public string BranchCode { get; set; } = "";
        public decimal Qty { get; set; }
        public decimal AvlQty { get; set; }
    }

    public class DispatchDetailRow
    {
        public string Category { get; set; } = "";
        public string SubCategory { get; set; } = "";
        public string ItemName { get; set; } = "";
        public int ItemId { get; set; }
        public string Uom { get; set; } = "";
        public decimal AvlQty { get; set; }
        public Dictionary<string, decimal> BranchQuantities { get; set; } = new();
    }
}
