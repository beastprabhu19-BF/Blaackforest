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
using System.Security.Claims;
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class DailyShopStockFlow_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DailyShopStockFlow_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> Branches { get; set; } = new();

        public DailyShopStockFlow_ReportModel(IConfiguration configuration, ILogger<DailyShopStockFlow_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty)
            {
                var claim = User.FindFirst("CompanyId");
                if (claim != null && Guid.TryParse(claim.Value, out var id))
                {
                    companyId = id;
                }
            }
            return companyId;
        }

        public bool IsAdmin { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchesAsync();
            return Page();
        }

        private async Task LoadBranchesAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (IsAdmin)
                {
                    var sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";
                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        Branches.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1) });
                    }
                }
                else
                {
                    var tenantIdStr = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(tenantIdStr, out var tenantId))
                    {
                        var sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId AND ""TenantId"" = @TenantId";
                        await using var cmd = new NpgsqlCommand(sql, con);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        cmd.Parameters.AddWithValue("@TenantId", tenantId);
                        await using var reader = await cmd.ExecuteReaderAsync();
                        if (await reader.ReadAsync())
                        {
                            Branches.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1), Selected = true });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches.");
            }
        }

        public async Task<JsonResult> OnGetCategoriesAsync()
        {
            var companyId = GetCompanyId();
            var list = new List<object>();
            if (companyId == Guid.Empty) return new JsonResult(list);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                var sql = @"SELECT ""categoryid"", ""category"" as categoryname FROM tblcategory WHERE ""CompanyId"" = @cid ORDER BY ""category""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);
                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    list.Add(new { categoryId = rdr.GetInt32(0), categoryName = rdr.GetString(1) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading categories"); }
            return new JsonResult(list);
        }

        public async Task<JsonResult> OnGetItemsByCategoryAsync(string categoryIds)
        {
            var companyId = GetCompanyId();
            var list = new List<object>();
            if (companyId == Guid.Empty || string.IsNullOrEmpty(categoryIds)) return new JsonResult(list);

            try
            {
                var catIdsList = categoryIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                var sql = @"SELECT ""itemid"", ""itemname"" FROM tblitems WHERE ""CompanyId"" = @cid AND ""categoryid"" = ANY(@catIds) ORDER BY ""itemname""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);
                cmd.Parameters.AddWithValue("@catIds", catIdsList.ToArray());
                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    list.Add(new { itemId = rdr.GetInt32(0), itemName = rdr.GetString(1) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items"); }
            return new JsonResult(list);
        }

        public async Task<JsonResult> OnGetGenerateReportAsync(Guid branchId, string fromDate, string toDate, string categoryIds, string itemIds)
        {
            var companyId = GetCompanyId();
            var rows = new List<StockFlowRow>();

            if (companyId == Guid.Empty || branchId == Guid.Empty || !DateTime.TryParse(fromDate, out DateTime start) || !DateTime.TryParse(toDate, out DateTime end))
                return new JsonResult(new { success = false, message = "Invalid parameters." });

            if (end < start)
            {
                return new JsonResult(new { success = false, message = "To Date must be after From Date." });
            }

            // Parse Filters
            var catIdsList = string.IsNullOrEmpty(categoryIds) ? new List<int>() : categoryIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
            var itemIdsList = string.IsNullOrEmpty(itemIds) ? new List<int>() : itemIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string categoryFilter = catIdsList.Count > 0 ? " AND td.categoryid = ANY(@CatIds) " : "";
                string itemFilterStock = itemIdsList.Count > 0 ? " AND td.itemid = ANY(@ItemIds) " : "";
                string itemFilterReturn = itemIdsList.Count > 0 ? " AND td.stockid = ANY(@ItemIds) " : "";

                decimal previousClosingStock = 0;
                decimal previousClosingStockVal = 0;

                for (DateTime currentDate = start.Date; currentDate <= end.Date; currentDate = currentDate.AddDays(1))
                {
                    var row = new StockFlowRow
                    {
                        FlowDate = currentDate.ToString("dd-MMM-yyyy"),
                        OpeningStock = 0,
                        OpeningStockVal = 0,
                        GRN = 0,
                        GRNVal = 0,
                        StockInHand = 0,
                        StockInHandVal = 0,
                        SalesQty = 0,
                        Sales = 0,
                        Return = 0,
                        ReturnVal = 0,
                        SystemClosingStock = 0,
                        SystemClosingStockVal = 0,
                        PhysicalClosingStock = 0,
                        PhysicalClosingStockVal = 0,
                        HasPhysicalAdjustment = false
                    };

                    // 1. Get GRN & Val (from tblgoodreceived / tbltransgoodreceived)
                    var grnSql = $@"
                        SELECT 
                            COALESCE(SUM(NULLIF(td.received_qty::text, '')::numeric), 0),
                            COALESCE(SUM(NULLIF(td.received_qty::text, '')::numeric * COALESCE(i.mrpprice, i.rate, 0)), 0)
                        FROM public.tbltransgoodreceived td
                        JOIN public.tblgoodreceived th ON td.dc_no = th.dc_no
                        JOIN public.tblitems i ON td.itemid = i.itemid
                        WHERE th.""TenantId"" = @Tid AND th.recdate::date = @Date {categoryFilter} {itemFilterStock}";
                    
                    await using (var cmd = new NpgsqlCommand(grnSql, con))
                    {
                        cmd.Parameters.AddWithValue("@Tid", branchId);
                        cmd.Parameters.AddWithValue("@Date", currentDate.Date);
                        if (catIdsList.Count > 0) cmd.Parameters.AddWithValue("@CatIds", catIdsList.ToArray());
                        if (itemIdsList.Count > 0) cmd.Parameters.AddWithValue("@ItemIds", itemIdsList.ToArray());
                        await using var rdr = await cmd.ExecuteReaderAsync();
                        if (await rdr.ReadAsync())
                        {
                            row.GRN = rdr.GetDecimal(0);
                            row.GRNVal = rdr.GetDecimal(1);
                        }
                    }

                    // 2. Get Returns & Val (from tblstockreturn / tbltransstockreturn)
                    var returnSql = $@"
                        SELECT 
                            COALESCE(SUM(NULLIF(td.quantity::text, '')::numeric), 0),
                            COALESCE(SUM(COALESCE(td.amount::numeric, NULLIF(td.quantity::text, '')::numeric * COALESCE(i.mrpprice, i.rate, 0))), 0)
                        FROM public.tbltransstockreturn td
                        JOIN public.tblstockreturn th ON td.retno = th.retno
                        JOIN public.tblitems i ON td.stockid::int = i.itemid
                        WHERE th.""TenantId"" = @Tid AND th.retdate::date = @Date {categoryFilter} {itemFilterReturn}";
                    
                    await using (var cmd = new NpgsqlCommand(returnSql, con))
                    {
                        cmd.Parameters.AddWithValue("@Tid", branchId);
                        cmd.Parameters.AddWithValue("@Date", currentDate.Date);
                        if (catIdsList.Count > 0) cmd.Parameters.AddWithValue("@CatIds", catIdsList.ToArray());
                        if (itemIdsList.Count > 0) cmd.Parameters.AddWithValue("@ItemIds", itemIdsList.ToArray());
                        await using var rdr = await cmd.ExecuteReaderAsync();
                        if (await rdr.ReadAsync())
                        {
                            row.Return = rdr.GetDecimal(0);
                            row.ReturnVal = rdr.GetDecimal(1);
                        }
                    }

                    // 3. Get Sales & Val (from tblsales / tbltranssales)
                    var salesSql = $@"
                        SELECT COALESCE(SUM(td.amount::numeric), 0), COALESCE(SUM(td.quantity::numeric), 0)
                        FROM public.tbltranssales td
                        JOIN public.tblsales th ON td.salesid = th.salesid
                        WHERE th.""TenantId"" = @Tid AND th.billdate::date = @Date AND th.cancelstatus = false {categoryFilter} {itemFilterStock}";
                    
                    await using (var cmd = new NpgsqlCommand(salesSql, con))
                    {
                        cmd.Parameters.AddWithValue("@Tid", branchId);
                        cmd.Parameters.AddWithValue("@Date", currentDate.Date);
                        if (catIdsList.Count > 0) cmd.Parameters.AddWithValue("@CatIds", catIdsList.ToArray());
                        if (itemIdsList.Count > 0) cmd.Parameters.AddWithValue("@ItemIds", itemIdsList.ToArray());
                        await using var reader = await cmd.ExecuteReaderAsync();
                        if (await reader.ReadAsync())
                        {
                            row.Sales = reader.GetDecimal(0);
                            row.SalesQty = reader.GetDecimal(1);
                        }
                    }

                    // Calculate Previous Day's Closing for Day 1 Opening Stock
                    if (currentDate == start.Date)
                    {
                        var prevClosingSql = $@"
                            SELECT 
                                COALESCE(SUM(NULLIF(td.physical_qty::text, '')::numeric), 0),
                                COALESCE(SUM(NULLIF(td.physical_qty::text, '')::numeric * COALESCE(i.mrpprice, i.rate, 0)), 0)
                            FROM public.tbltransstockadjustment td
                            JOIN public.tblstockadjustment th ON td.adjustmentid = th.adjustmentid
                            JOIN public.tblitems i ON td.itemid = i.itemid
                            WHERE th.""TenantId"" = @Tid AND th.adjustment_date::date = @Date {categoryFilter} {itemFilterStock}";
                        await using (var cmd = new NpgsqlCommand(prevClosingSql, con))
                        {
                            cmd.Parameters.AddWithValue("@Tid", branchId);
                            cmd.Parameters.AddWithValue("@Date", currentDate.AddDays(-1).Date);
                            if (catIdsList.Count > 0) cmd.Parameters.AddWithValue("@CatIds", catIdsList.ToArray());
                            if (itemIdsList.Count > 0) cmd.Parameters.AddWithValue("@ItemIds", itemIdsList.ToArray());
                            await using var rdr = await cmd.ExecuteReaderAsync();
                            if (await rdr.ReadAsync())
                            {
                                previousClosingStock = rdr.GetDecimal(0);
                                previousClosingStockVal = rdr.GetDecimal(1);
                            }
                        }
                    }

                    row.OpeningStock = previousClosingStock;
                    row.OpeningStockVal = previousClosingStockVal;

                    row.StockInHand = row.OpeningStock + row.GRN;
                    row.StockInHandVal = row.OpeningStockVal + row.GRNVal;

                    // System Closing Stock = StockInHand - Sales - Returns
                    row.SystemClosingStock = row.StockInHand - row.SalesQty - row.Return;
                    row.SystemClosingStockVal = row.StockInHandVal - row.Sales - row.ReturnVal;
                    
                    // 4. Physical Closing Stock & Val (entered on Stock Adjustment)
                    var physicalClosingSql = $@"
                        SELECT 
                            COUNT(td.transid),
                            COALESCE(SUM(NULLIF(td.physical_qty::text, '')::numeric), 0),
                            COALESCE(SUM(NULLIF(td.physical_qty::text, '')::numeric * COALESCE(i.mrpprice, i.rate, 0)), 0)
                        FROM public.tbltransstockadjustment td
                        JOIN public.tblstockadjustment th ON td.adjustmentid = th.adjustmentid
                        JOIN public.tblitems i ON td.itemid = i.itemid
                        WHERE th.""TenantId"" = @Tid AND th.adjustment_date::date = @Date {categoryFilter} {itemFilterStock}";
                    
                    await using (var cmd = new NpgsqlCommand(physicalClosingSql, con))
                    {
                        cmd.Parameters.AddWithValue("@Tid", branchId);
                        cmd.Parameters.AddWithValue("@Date", currentDate.Date);
                        if (catIdsList.Count > 0) cmd.Parameters.AddWithValue("@CatIds", catIdsList.ToArray());
                        if (itemIdsList.Count > 0) cmd.Parameters.AddWithValue("@ItemIds", itemIdsList.ToArray());
                        await using var rdr = await cmd.ExecuteReaderAsync();
                        if (await rdr.ReadAsync() && rdr.GetInt64(0) > 0)
                        {
                            row.PhysicalClosingStock = rdr.GetDecimal(1);
                            row.PhysicalClosingStockVal = rdr.GetDecimal(2);
                            row.HasPhysicalAdjustment = true;
                        }
                        else
                        {
                            row.PhysicalClosingStock = row.SystemClosingStock;
                            row.PhysicalClosingStockVal = row.SystemClosingStockVal;
                            row.HasPhysicalAdjustment = false;
                        }
                    }

                    // Carry forward Physical Stock (or System Stock if no adjustment) to tomorrow's opening stock
                    previousClosingStock = row.PhysicalClosingStock;
                    previousClosingStockVal = row.PhysicalClosingStockVal;

                    rows.Add(row);
                }

                return new JsonResult(new { success = true, rows = rows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Daily Shop Stock Flow Report.");
                return new JsonResult(new { success = false, message = "Error generating report." });
            }
        }

        public class StockFlowRow
        {
            public string FlowDate { get; set; }
            public decimal OpeningStock { get; set; }
            public decimal OpeningStockVal { get; set; }
            public decimal GRN { get; set; }
            public decimal GRNVal { get; set; }
            public decimal StockInHand { get; set; }
            public decimal StockInHandVal { get; set; }
            public decimal SalesQty { get; set; }
            public decimal Sales { get; set; }
            public decimal Return { get; set; }
            public decimal ReturnVal { get; set; }
            public decimal SystemClosingStock { get; set; }
            public decimal SystemClosingStockVal { get; set; }
            public decimal PhysicalClosingStock { get; set; }
            public decimal PhysicalClosingStockVal { get; set; }
            public bool HasPhysicalAdjustment { get; set; }
        }
    }
}
