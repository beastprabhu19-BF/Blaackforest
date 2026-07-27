using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class StoreIngredientItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal StoreStock { get; set; }
        public string Unit { get; set; }
        public decimal TransferQty { get; set; }
    }

    public class TransferRow
    {
        public int TransferId { get; set; }
        public string DCNo { get; set; }
        public DateTime DCDate { get; set; }
        public string ProductionName { get; set; }
        public string SentBy { get; set; }
        public string Status { get; set; }
    }

    public class StoreProductionGoodsTransferModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreProductionGoodsTransferModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> ProductionList { get; set; }

        [BindProperty]
        public int CategoryId { get; set; }

        [BindProperty]
        public string DCNo { get; set; }

        [BindProperty]
        public DateTime DCDate { get; set; }

        [BindProperty]
        public Guid ProductionId { get; set; }

        [BindProperty]
        [Required(ErrorMessage = "Sent By field is required.")]
        public string SentBy { get; set; }

        [BindProperty]
        public List<StoreIngredientItem> TransferItems { get; set; }

        // Filter Properties
        [BindProperty(SupportsGet = true)]
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime? FilterFromDate { get; set; }
        [BindProperty(SupportsGet = true)]
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime? FilterToDate { get; set; }
        [BindProperty(SupportsGet = true)]
        public Guid? FilterProductionId { get; set; }
        [BindProperty(SupportsGet = true)]
        public string FilterDCNo { get; set; }

        public List<StoreIngredientItem> Items { get; set; }
        public List<TransferRow> RecentTransfers { get; set; } = new();

        public StoreProductionGoodsTransferModel(IConfiguration configuration, ILogger<StoreProductionGoodsTransferModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            Categories = new List<SelectListItem>();
            ProductionList = new List<SelectListItem>();
            Items = new List<StoreIngredientItem>();
            TransferItems = new List<StoreIngredientItem>();
        }

        private Guid GetCompanyId()
        {
            var tenant = _tenantAccessor.Current;
            if (tenant != null)
            {
                return tenant.CompanyId;
            }
            _logger.LogWarning("Could not get tenant from ITenantAccessor.");
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreProductionGoodsTransfer_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreProductionGoodsTransfer_Store");

            DCDate = DateTime.Now;
            // Set default filter dates if not provided
            if (FilterFromDate == null) FilterFromDate = DateTime.Now;
            if (FilterToDate == null) FilterToDate = DateTime.Now;

            await Task.WhenAll(
                LoadCategoriesAsync(),
                LoadProductionListAsync(),
                LoadNextDCNoAsync(),
                LoadRecentTransfersAsync()
            );

            return Page();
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
                const string sql = @"SELECT ""IngCatID"", ""IngreCategory"" FROM public.tblingridentscategory 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY ""IngreCategory"";";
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories for store to production transfer.");
            }
        }

        private async Task LoadProductionListAsync()
        {
            ProductionList = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- Select Production --" } };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT productionid, productionname FROM tblproduction 
                                       WHERE companyid = @CompanyId ORDER BY productionname;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ProductionList.Add(new SelectListItem
                    {
                        Value = reader.GetGuid(reader.GetOrdinal("productionid")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("productionname"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading production list.");
            }
        }

        private async Task LoadNextDCNoAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                _logger.LogWarning("LoadNextDCNoAsync: Could not get CompanyId.");
                DCNo = "DC-1";
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT COALESCE(MAX(CAST(SUBSTRING(dc_no FROM '[0-9]+$') AS INTEGER)), 0) + 1 
                    FROM public.tblstoreproductiontransfer
                    WHERE ""CompanyId"" = @CompanyId;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                var result = await cmd.ExecuteScalarAsync();
                int nextNo = Convert.IsDBNull(result) ? 1 : Convert.ToInt32(result);
                DCNo = $"DC-{nextNo}";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading next DC No.");
                DCNo = "DC-1";
            }
        }

        public async Task<JsonResult> OnGetItemsAsync(int categoryId)
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreProductionGoodsTransfer_Store"))
            {
                return new JsonResult(new List<StoreIngredientItem>());
            }

            var items = await LoadStoreIngredientsAsync(categoryId > 0 ? categoryId : (int?)null);
            return new JsonResult(items);
        }

        private async Task LoadRecentTransfersAsync()
        {
            RecentTransfers.Clear();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch StoreId for current tenant
                Guid? storeId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var storeCmd = new NpgsqlCommand(storeSql, con))
                    {
                        storeCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await storeCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value) storeId = (Guid)result;
                    }
                }

                var sqlBuilder = new StringBuilder(@"
                    SELECT transfer_id, dc_no, dc_date, production_name, prepared_by, status
                    FROM public.tblstoreproductiontransfer
                    WHERE ""CompanyId"" = @CompanyId
                      AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))");

                if (FilterFromDate.HasValue) sqlBuilder.Append(" AND dc_date >= @FromDate");
                if (FilterToDate.HasValue) sqlBuilder.Append(" AND dc_date <= @ToDate");
                if (FilterProductionId.HasValue && FilterProductionId.Value != Guid.Empty) sqlBuilder.Append(" AND productionid = @FilterProductionId");
                if (!string.IsNullOrEmpty(FilterDCNo)) sqlBuilder.Append(" AND dc_no ILIKE @FilterDCNo");

                sqlBuilder.Append(" ORDER BY dc_date DESC, transfer_id DESC LIMIT 100;");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                
                if (FilterFromDate.HasValue) cmd.Parameters.AddWithValue("@FromDate", FilterFromDate.Value.Date);
                if (FilterToDate.HasValue) cmd.Parameters.AddWithValue("@ToDate", FilterToDate.Value.Date.AddDays(1).AddSeconds(-1));
                if (FilterProductionId.HasValue && FilterProductionId.Value != Guid.Empty) cmd.Parameters.AddWithValue("@FilterProductionId", FilterProductionId.Value);
                if (!string.IsNullOrEmpty(FilterDCNo)) cmd.Parameters.AddWithValue("@FilterDCNo", $"%{FilterDCNo}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    RecentTransfers.Add(new TransferRow
                    {
                        TransferId = reader.GetInt32(0),
                        DCNo = reader.GetString(1),
                        DCDate = reader.GetDateTime(2),
                        ProductionName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        SentBy = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        Status = reader.IsDBNull(5) ? "" : reader.GetString(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading recent transfers.");
            }
        }

        public async Task<JsonResult> OnGetTransferDetailsAsync(int transferId)
        {
            var details = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT t.dc_no, i.""IngredientName"", c.""IngreCategory"", t.transfer_qty, t.unit
                    FROM public.tbltransstoreproductiontransfer t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    WHERE t.transfer_id = @TransferId
                    ORDER BY c.""IngreCategory"", i.""IngredientName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TransferId", transferId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new
                    {
                        DCNo = reader.GetString(0),
                        ItemName = reader.GetString(1),
                        Category = reader.GetString(2),
                        Qty = reader.GetDecimal(3),
                        Unit = reader.GetString(4)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading transfer details.");
            }
            return new JsonResult(details);
        }

        private async Task<List<StoreIngredientItem>> LoadStoreIngredientsAsync(int? categoryId)
        {
            var items = new List<StoreIngredientItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return items;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch StoreId for current tenant
                Guid? storeId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var storeCmd = new NpgsqlCommand(storeSql, con))
                    {
                        storeCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await storeCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            storeId = (Guid)result;
                        }
                    }
                }

                var sqlBuilder = new StringBuilder(@"
            SELECT 
                c.""IngreCategory"" AS category, 
                i.""IngredientName"" AS itemname, 
                i.""IngridID"" AS itemid, 
                i.""IngCatID"" AS categoryid, 
                COALESCE(p.store_qty, 0) AS stock,
                COALESCE(u.""UomName"", i.""Units"", 'Nos') AS unit
            FROM public.tblingridents i
            LEFT JOIN public.tblingridentscategory c 
                ON i.""IngCatID"" = c.""IngCatID""
            LEFT JOIN public.tblstoreqty p 
                ON i.""IngridID"" = p.itemid
            LEFT JOIN public.tbluom u 
                ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""");

                if (storeId.HasValue)
                {
                    sqlBuilder.Append(@" AND p.storeid = @StoreId");
                }

                sqlBuilder.Append(@"
            WHERE i.""CompanyId"" = @CompanyId");

                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    sqlBuilder.Append(@" AND i.""IngCatID"" = @CategoryId");
                }

                sqlBuilder.Append(@" ORDER BY c.""IngreCategory"", i.""IngredientName"";");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (storeId.HasValue)
                    cmd.Parameters.AddWithValue("@StoreId", storeId.Value);

                if (categoryId.HasValue && categoryId.Value > 0)
                    cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new StoreIngredientItem
                    {
                        CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                        ItemId = reader.GetInt32(reader.GetOrdinal("itemid")),
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        Item = reader.GetString(reader.GetOrdinal("itemname")),
                        StoreStock = reader.GetDecimal(reader.GetOrdinal("stock")),
                        Unit = reader.GetString(reader.GetOrdinal("unit"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading store ingredients.");
            }

            return items;
        }

        public async Task<JsonResult> OnPostSubmitTransferAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/StoreProductionGoodsTransfer_Store"))
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to create transfers." });

            if (TransferItems == null || !TransferItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items to transfer." });
            }

            if (ProductionId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Please select a production unit." });
            }

            if (string.IsNullOrWhiteSpace(SentBy))
            {
                return new JsonResult(new { success = false, message = "Sent By field is required." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Could not identify company." });
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                // Fetch StoreId and TenantId for current tenant
                Guid? storeId = null;
                Guid? tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var storeCmd = new NpgsqlCommand(storeSql, con, transaction))
                    {
                        storeCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await storeCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            storeId = (Guid)result;
                        }
                    }
                }

                // --- SERVER-SIDE STOCK VALIDATION ---
                foreach (var item in TransferItems)
                {
                    if (item.TransferQty > 0)
                    {
                        decimal availableStock = 0;
                        const string checkStockSql = @"
                            SELECT COALESCE(store_qty, 0) 
                            FROM public.tblstoreqty 
                            WHERE itemid = @ItemId 
                              AND ""CompanyId"" = @CompanyId 
                              AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";

                        using (var stockCheckCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                        {
                            stockCheckCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            stockCheckCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            stockCheckCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            
                            var res = await stockCheckCmd.ExecuteScalarAsync();
                            availableStock = res != null ? Convert.ToDecimal(res) : 0;
                        }

                        if (item.TransferQty > availableStock)
                        {
                            await transaction.RollbackAsync();
                            return new JsonResult(new { success = false, message = $"Transfer quantity for '{item.Item}' ({item.TransferQty}) exceeds available Store Stock ({availableStock})." });
                        }
                    }
                }

                // Get production name
                string productionName = "";
                const string prodNameSql = "SELECT productionname FROM tblproduction WHERE productionid = @ProductionId";
                await using (var prodCmd = new NpgsqlCommand(prodNameSql, con, transaction))
                {
                    prodCmd.Parameters.AddWithValue("@ProductionId", ProductionId);
                    var result = await prodCmd.ExecuteScalarAsync();
                    if (result != null)
                    {
                        productionName = result.ToString();
                    }
                }

                // --- DISPATCH LOGIC ---
                string initialStatus = "Transferred";
                const string dispatchCheckSql = @"
                    SELECT ""IsDispatchEnabled"" 
                    FROM public.tbldispatchsetting 
                    WHERE ""CompanyId"" = @CompanyId 
                      AND ""UrlPath"" = '/StoreProductionGoodsTransfer_Store' 
                    LIMIT 1;";
                
                await using (var dCmd = new NpgsqlCommand(dispatchCheckSql, con, transaction))
                {
                    dCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var dResult = await dCmd.ExecuteScalarAsync();
                    if (dResult != null && dResult != DBNull.Value)
                    {
                        bool isDispatchEnabled = Convert.ToBoolean(dResult);
                        if (!isDispatchEnabled)
                        {
                            initialStatus = "Dispatched";
                        }
                    }
                }
                // --- END DISPATCH LOGIC ---

                // 1. Insert into tblstoreproductiontransfer (header) and get transfer_id
                const string masterSql = @"INSERT INTO public.tblstoreproductiontransfer(
                                dc_no, dc_date, productionid, production_name, storeid, ""CompanyId"", ""TenantId"", status, prepared_by
                            )
                            VALUES (
                                @DCNo, @DCDate, @ProductionId, @ProductionName, @StoreId, @CompanyId, @TenantId, @Status, @SentBy
                            )
                            RETURNING transfer_id;";

                int transferId = 0;
                await using (var masterCmd = new NpgsqlCommand(masterSql, con, transaction))
                {
                    masterCmd.Parameters.AddWithValue("@DCNo", DCNo);
                    masterCmd.Parameters.AddWithValue("@DCDate", DCDate);
                    masterCmd.Parameters.AddWithValue("@ProductionId", ProductionId);
                    masterCmd.Parameters.AddWithValue("@ProductionName", productionName ?? "");
                    masterCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                    masterCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    masterCmd.Parameters.AddWithValue("@TenantId", tenantId.HasValue ? (object)tenantId.Value : DBNull.Value);
                    masterCmd.Parameters.AddWithValue("@Status", initialStatus);
                    masterCmd.Parameters.AddWithValue("@SentBy", (object?)SentBy ?? DBNull.Value);

                    var result = await masterCmd.ExecuteScalarAsync();
                    transferId = Convert.ToInt32(result);
                }

                // 2. Insert details and update stock
                const string detailSql = @"INSERT INTO public.tbltransstoreproductiontransfer(
                                transfer_id, dc_no, itemid, categoryid, transfer_qty, unit, ""CompanyId""
                            )
                            VALUES (
                                @TransferId, @DCNo, @ItemId, @CategoryId, @Qty, @Unit, @CompanyId
                            );";

                foreach (var item in TransferItems)
                {
                    if (item.TransferQty > 0)
                    {
                        // Insert detail
                        await using var detailCmd = new NpgsqlCommand(detailSql, con, transaction);
                        detailCmd.Parameters.AddWithValue("@TransferId", transferId);
                        detailCmd.Parameters.AddWithValue("@DCNo", DCNo);
                        detailCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        detailCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                        detailCmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                        detailCmd.Parameters.AddWithValue("@Unit", item.Unit ?? "");
                        detailCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await detailCmd.ExecuteNonQueryAsync();

                        // Deduct from Store stock
                        const string updateStoreSql = @"UPDATE public.tblstoreqty 
                                                       SET store_qty = store_qty - @Qty 
                                                       WHERE itemid = @ItemId 
                                                       AND ""CompanyId"" = @CompanyId 
                                                       AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";
                        await using var updateStoreCmd = new NpgsqlCommand(updateStoreSql, con, transaction);
                        updateStoreCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        updateStoreCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        updateStoreCmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                        updateStoreCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        await updateStoreCmd.ExecuteNonQueryAsync();

                    }
                }


                await transaction.CommitAsync();

                _logger.LogInformation($"Successfully created goods transfer: {DCNo} (Transfer ID: {transferId})");
                return new JsonResult(new { success = true, message = "Transfer saved successfully!" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, $"Error saving goods transfer: {DCNo}");
                return new JsonResult(new { success = false, message = "An error occurred. See logs for details." });
            }
        }
    }
}
