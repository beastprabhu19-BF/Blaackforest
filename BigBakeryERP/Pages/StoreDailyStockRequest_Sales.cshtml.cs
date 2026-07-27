using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace BigBakeryERP.Pages
{
    public class StoreStockRequestItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; } = string.Empty;
        public string Item { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public int DelayDays { get; set; }
        public decimal Qty { get; set; }

        public decimal AvailableQty { get; set; }
        public decimal BranchStock { get; set; }
        public decimal BufferQty { get; set; }
        public decimal SuggestedQty { get; set; }
    }

    public class StoreRequestRow
    {
        public string RequestNo { get; set; }
        
        [DisplayFormat(DataFormatString = "{0:dd-MM-yyyy}")]
        public DateTime RequestDate { get; set; }
        public decimal TotalQty { get; set; }
        public string Status { get; set; }
        public string RequestBy { get; set; }
        public string BranchName { get; set; }
    }

    public class StoreDailyStockRequestModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreDailyStockRequestModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> ProductionTypes { get; set; } = new List<SelectListItem>();
        public List<SelectListItem> Categories { get; set; } = new List<SelectListItem>();
        public List<StoreStockRequestItem> Items { get; set; } = new List<StoreStockRequestItem>();

        [BindProperty] public string ReqNo { get; set; } = string.Empty;
        [BindProperty] public DateTime ReqDate { get; set; }
        [BindProperty] public string OrderBy { get; set; } = string.Empty;
        [BindProperty] public string ProductionType { get; set; } = string.Empty;
        [BindProperty] public List<StoreStockRequestItem> RequestItems { get; set; } = new List<StoreStockRequestItem>();

        // History Filter Properties
        [BindProperty(SupportsGet = true)] public DateTime FilterFromDate { get; set; }
        [BindProperty(SupportsGet = true)] public DateTime FilterToDate { get; set; }
        [BindProperty(SupportsGet = true)] public string FilterStatus { get; set; }
        [BindProperty(SupportsGet = true)] public string FilterReqNo { get; set; }

        public List<StoreRequestRow> RecentRequests { get; set; } = new List<StoreRequestRow>();

        public bool CanAdd { get; set; }

        public StoreDailyStockRequestModel(IConfiguration configuration, ILogger<StoreDailyStockRequestModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/StoreDailyStockRequest_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreDailyStockRequest_Sales");

            // Initialize Filters
            if (FilterFromDate == DateTime.MinValue) FilterFromDate = DateTime.Today;
            if (FilterToDate == DateTime.MinValue) FilterToDate = DateTime.Today;

            ReqNo = await GetNextRequestNoAsync();
            ReqDate = DateTime.Today;

            await Task.WhenAll(
                LoadProductionTypesAsync(),
                LoadCategoriesAsync(),
                LoadRecentRequestsAsync()
            );

            return Page();
        }

        private async Task<string> GetNextRequestNoAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return "1";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT COALESCE(MAX(CAST(requestno AS INTEGER)), 0) + 1
                    FROM public.tblstockpurchaserequest
                    WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId;
                ";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString() ?? "1";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Next Request No");
                return "1";
            }
        }

        private async Task LoadProductionTypesAsync()
        {
            ProductionTypes = new List<SelectListItem>
            {
                new SelectListItem { Value = "1", Text = "Production" },
                new SelectListItem { Value = "2", Text = "Icing" }
            };
            await Task.CompletedTask;
        }

        private async Task LoadCategoriesAsync()
        {
            Categories = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT ""IngCatID"", ""IngreCategory""
                    FROM public.tblingridentscategory
                    WHERE ""CompanyId"" = @CompanyId
                    ORDER BY ""IngreCategory"";
                ";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("IngCatID")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("IngreCategory"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading categories."); }
        }

        // AJAX handler - returns items for a category (or all items if categoryId == 0)
        public async Task<JsonResult> OnGetItemsAsync(int categoryId)
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return new JsonResult(new List<StoreStockRequestItem>());

            var items = new List<StoreStockRequestItem>();
            try
            {
                _logger.LogWarning("StoreDailyStockRequest AJAX - CategoryId={CID}", categoryId);
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch StoreId for this Sales Branch
                Guid? storeId = null;
                const string storeSql = @"SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                await using (var sCmd = new NpgsqlCommand(storeSql, con))
                {
                    sCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    var sRes = await sCmd.ExecuteScalarAsync();
                    if (sRes != null && sRes != DBNull.Value) storeId = (Guid)sRes;
                }

                var sb = new StringBuilder();
                sb.AppendLine(@"SELECT 
                        COALESCE(c.""IngreCategory"", 'Uncategorized') AS category,
                        ing.""IngredientName"",
                        ing.""IngridID"",
                        COALESCE(ing.""IngCatID"", 0) AS categoryid,
                        COALESCE(u.""UomName"", ing.""Units"", 'Nos') AS Unit,
                        COALESCE(s.store_qty, 0)::numeric AS AvailableQty,
                        COALESCE(ing.""BufferQty"", 0)::numeric AS BufferQty,
                        0 AS BranchStock,
                        0 AS DelayDays
                    FROM public.tblingridents ing
                    LEFT JOIN public.tblingridentscategory c ON ing.""IngCatID"" = c.""IngCatID""
                    LEFT JOIN public.tbluom u ON (CASE WHEN ing.""Units"" ~ '^[0-9]+$' THEN CAST(ing.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = ing.""CompanyId""
                    LEFT JOIN public.tblstoreqty s ON ing.""IngridID"" = s.itemid 
                        AND (s.storeid = @StoreId OR (@StoreId IS NULL AND s.storeid IS NULL))
                    WHERE ing.""CompanyId"" = @CompanyId
                      AND ing.""IsAllow"" = 'Y'
                ");

                if (categoryId > 0)
                {
                    sb.AppendLine(" AND ing.\"IngCatID\" = @CategoryId");
                }

                sb.AppendLine(" ORDER BY c.\"IngreCategory\", ing.\"IngredientName\";");

                await using var cmd = new NpgsqlCommand(sb.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@StoreId", (object?)storeId ?? DBNull.Value);
                if (categoryId > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    decimal avail = reader.GetDecimal(reader.GetOrdinal("AvailableQty"));
                    decimal buffer = reader.GetDecimal(reader.GetOrdinal("BufferQty"));
                    
                    items.Add(new StoreStockRequestItem
                    {
                        CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                        ItemId = reader.GetInt32(reader.GetOrdinal("IngridID")),
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        Item = reader.GetString(reader.GetOrdinal("IngredientName")),
                        AvailableQty = avail,
                        BufferQty = buffer,
                        SuggestedQty = Math.Max(0, buffer - avail),
                        BranchStock = reader.GetDecimal(reader.GetOrdinal("BranchStock")),
                        Unit = reader.GetString(reader.GetOrdinal("Unit")),
                        DelayDays = reader.GetInt32(reader.GetOrdinal("DelayDays"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items AJAX."); }
            return new JsonResult(items);
        }

        // Initial load of items (similar to AJAX handler)
        private async Task LoadItemsAsync(int? categoryId)
        {
            Items.Clear();
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch StoreId for this Sales Branch
                Guid? storeId = null;
                const string storeSql = @"SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                await using (var sCmd = new NpgsqlCommand(storeSql, con))
                {
                    sCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    var sRes = await sCmd.ExecuteScalarAsync();
                    if (sRes != null && sRes != DBNull.Value) storeId = (Guid)sRes;
                }

                var sb = new StringBuilder();
                sb.AppendLine(@"SELECT 
                        COALESCE(c.""IngreCategory"", 'Uncategorized') AS category,
                        ing.""IngredientName"",
                        ing.""IngridID"",
                        COALESCE(ing.""IngCatID"", 0) AS categoryid,
                        COALESCE(u.""UomName"", ing.""Units"", 'Nos') AS Unit,
                        COALESCE(s.store_qty, 0)::numeric AS AvailableQty,
                        COALESCE(ing.""BufferQty"", 0)::numeric AS BufferQty,
                        0 AS BranchStock,
                        0 AS DelayDays
                    FROM public.tblingridents ing
                    LEFT JOIN public.tblingridentscategory c ON ing.""IngCatID"" = c.""IngCatID""
                    LEFT JOIN public.tbluom u ON (CASE WHEN ing.""Units"" ~ '^[0-9]+$' THEN CAST(ing.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = ing.""CompanyId""
                    LEFT JOIN public.tblstoreqty s ON ing.""IngridID"" = s.itemid 
                        AND (s.storeid = @StoreId OR (@StoreId IS NULL AND s.storeid IS NULL))
                    WHERE ing.""CompanyId"" = @CompanyId
                      AND ing.""IsAllow"" = 'Y'
                ");

                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    sb.AppendLine(" AND ing.\"IngCatID\" = @CategoryId");
                }

                sb.AppendLine(" ORDER BY c.\"IngreCategory\", ing.\"IngredientName\";");

                await using var cmd = new NpgsqlCommand(sb.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@StoreId", (object?)storeId ?? DBNull.Value);
                if (categoryId.HasValue && categoryId.Value > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    decimal avail = reader.GetDecimal(reader.GetOrdinal("AvailableQty"));
                    decimal buffer = reader.GetDecimal(reader.GetOrdinal("BufferQty"));

                    Items.Add(new StoreStockRequestItem
                    {
                        CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                        ItemId = reader.GetInt32(reader.GetOrdinal("IngridID")),
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        Item = reader.GetString(reader.GetOrdinal("IngredientName")),
                        AvailableQty = avail,
                        BufferQty = buffer,
                        SuggestedQty = Math.Max(0, buffer - avail),
                        BranchStock = reader.GetDecimal(reader.GetOrdinal("BranchStock")),
                        Unit = reader.GetString(reader.GetOrdinal("Unit")),
                        DelayDays = reader.GetInt32(reader.GetOrdinal("DelayDays"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items initial."); }
        }

        // Handler for "Send Request" button
        public async Task<JsonResult> OnPostSubmitRequestAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/StoreDailyStockRequest_Sales"))
            {
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to submit requests." });
            }

            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (RequestItems == null || !RequestItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items in the request." });
            }

            if (tenantId == null || tenantId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Could not identify tenant (branch)." });
            }

            if (string.IsNullOrWhiteSpace(OrderBy))
            {
                return new JsonResult(new { success = false, message = "Order By (Employee Name) is required." });
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();



            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                decimal totalQtySum = RequestItems.Sum(item => item.Qty);
                string requestEntryTime = DateTime.Now.ToString("hh:mm tt");

                string branchCode = "Unknown";
                Guid? storeId = null;

                const string branchSql = @"
                    SELECT ""BranchName"", storeid FROM public.tblbranchmaster
                    WHERE ""TenantId"" = @TenantId
                    LIMIT 1;
                ";

                await using (var branchCmd = new NpgsqlCommand(branchSql, con, transaction))
                {
                    branchCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);

                    await using (var reader = await branchCmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            branchCode = reader.GetString(reader.GetOrdinal("BranchName"));
                            
                            if (!reader.IsDBNull(reader.GetOrdinal("storeid")))
                            {
                                storeId = reader.GetGuid(reader.GetOrdinal("storeid"));
                            }
                        }
                    }
                }

                const string headerSql = @"
                    INSERT INTO public.tblstockpurchaserequest
                    (
                        requestno, requestdate, totalqty, status, iscancel, isaccepted,
                        ""CompanyId"", ""TenantId"",
                        requestby, prodbranch, entrytime,
                        requestentrytime, branch, storeid
                    )
                    VALUES
                    (
                        @RequestNo, @RequestDate, @TotalQty, @Status, 0, 0,
                        @CompanyId, @TenantId,
                        @RequestBy, @ProdBranch, NOW(),
                        @RequestEntryTime, @BranchCode, @StoreId
                    );
                ";

                await using (var headerCmd = new NpgsqlCommand(headerSql, con, transaction))
                {
                    headerCmd.Parameters.AddWithValue("@RequestNo", ReqNo);
                    headerCmd.Parameters.AddWithValue("@RequestDate", ReqDate);
                    headerCmd.Parameters.AddWithValue("@TotalQty", totalQtySum.ToString());
                    headerCmd.Parameters.AddWithValue("@Status", "request sent");
                    headerCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    headerCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    headerCmd.Parameters.AddWithValue("@RequestBy", OrderBy);
                    headerCmd.Parameters.AddWithValue("@ProdBranch", ProductionType);
                    headerCmd.Parameters.AddWithValue("@RequestEntryTime", requestEntryTime);
                    headerCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                    headerCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);

                    await headerCmd.ExecuteNonQueryAsync();
                }

                const string detailSql = @"
                    INSERT INTO public.tbltransstockpurchaserequest
                    (
                        requestid, categoryid, itemid, units,
                        received_qty, order_qty, ""TenantId"",
                        istransfer, orderdate, delaydate, ""CompanyId""
                    )
                    VALUES
                    (
                        @RequestId, @CategoryId, @ItemId, @Units,
                        0, @OrderQty, @TenantId,
                        0, @OrderDate, @DelayDate, @CompanyId
                    );
                ";

                foreach (var item in RequestItems)
                {
                    DateTime delayDate = ReqDate.AddDays(item.DelayDays);

                    await using (var detailCmd = new NpgsqlCommand(detailSql, con, transaction))
                    {
                        detailCmd.Parameters.AddWithValue("@RequestId", ReqNo);
                        detailCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                        detailCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        detailCmd.Parameters.AddWithValue("@Units", item.Unit ?? string.Empty);
                        detailCmd.Parameters.AddWithValue("@OrderQty", item.Qty);
                        detailCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        detailCmd.Parameters.AddWithValue("@OrderDate", ReqDate);
                        detailCmd.Parameters.AddWithValue("@DelayDate", delayDate);
                        detailCmd.Parameters.AddWithValue("@CompanyId", companyId);

                        await detailCmd.ExecuteNonQueryAsync();
                    }
                }

                await transaction.CommitAsync();

                _logger.LogInformation($"Successfully submitted request (No: {ReqNo}) with {RequestItems.Count} items. BranchName: {branchCode}");
                return new JsonResult(new { success = true, message = "Request sent successfully!" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error submitting stock request.");
                return new JsonResult(new { success = false, message = "An error occurred on the server." });
            }
        }

        private async Task LoadRecentRequestsAsync()
        {
            RecentRequests.Clear();
            var tenantId = GetTenantId();
            if (tenantId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = new StringBuilder(@"
                    SELECT requestno, requestdate, totalqty, status, requestby, branch
                    FROM public.tblstockpurchaserequest
                    WHERE ""TenantId"" = @TenantId
                      AND requestdate >= @FromDate AND requestdate <= @ToDate");

                if (!string.IsNullOrEmpty(FilterStatus)) sql.Append(" AND status = @Status");
                if (!string.IsNullOrEmpty(FilterReqNo)) sql.Append(" AND requestno ILIKE @ReqNo");

                sql.Append(" ORDER BY requestdate DESC, requestno DESC LIMIT 100");

                await using var cmd = new NpgsqlCommand(sql.ToString(), con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@FromDate", FilterFromDate);
                cmd.Parameters.AddWithValue("@ToDate", FilterToDate);

                if (!string.IsNullOrEmpty(FilterStatus)) cmd.Parameters.AddWithValue("@Status", FilterStatus);
                if (!string.IsNullOrEmpty(FilterReqNo)) cmd.Parameters.AddWithValue("@ReqNo", $"%{FilterReqNo}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    RecentRequests.Add(new StoreRequestRow
                    {
                        RequestNo = reader.GetString(0),
                        RequestDate = reader.GetDateTime(1),
                        TotalQty = decimal.TryParse(reader.GetString(2), out var q) ? q : 0,
                        Status = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        RequestBy = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        BranchName = reader.IsDBNull(5) ? "" : reader.GetString(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading recent requests.");
            }
        }

        public async Task<JsonResult> OnGetRequestDetailsAsync(string requestNo)
        {
            var details = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT t.requestid, i.""IngredientName"", c.""IngreCategory"", t.order_qty, t.units
                    FROM public.tbltransstockpurchaserequest t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    WHERE t.requestid = @RequestId AND t.""TenantId"" = @TenantId
                    ORDER BY c.""IngreCategory"", i.""IngredientName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@RequestId", requestNo);
                cmd.Parameters.AddWithValue("@TenantId", GetTenantId());

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new
                    {
                        reqNo = reader.GetString(0),
                        itemName = reader.GetString(1),
                        category = reader.GetString(2),
                        qty = reader.GetDecimal(3),
                        unit = reader.GetString(4)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading request details.");
            }
            return new JsonResult(details);
        }
    }
}