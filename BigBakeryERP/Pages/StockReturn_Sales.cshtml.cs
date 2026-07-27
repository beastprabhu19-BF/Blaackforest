using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    public class StockReturnItemModel
    {
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public int ItemId { get; set; }
        public string ItemName { get; set; }
        public decimal AvailableQty { get; set; }
        public decimal ReturnQty { get; set; }
        public string Unit { get; set; }
        public decimal Rate { get; set; }
        public decimal Amount { get; set; }
    }

    public class StockReturnListModel
    {
        public int ReturnNo { get; set; }
        public DateTime ReturnDate { get; set; }
        public decimal Total { get; set; }
        public string PersonName { get; set; }
        public string Reason { get; set; }
        public string Notes { get; set; }
        public string ReturnSource { get; set; }
    }

    public class StockReturnModel : PageModel
    {
        private readonly string _conn;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }
        public List<StockReturnListModel> StockReturns { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        public DateTime? FromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime? ToDate { get; set; }

        public StockReturnModel(IConfiguration configuration, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        [BindProperty]
        public string ReturnNo { get; set; }

        [BindProperty]
        public DateTime ReturnDate { get; set; } = DateTime.Now;

        [BindProperty]
        public string Reason { get; set; }

        [BindProperty]
        public string PersonName { get; set; }

        [BindProperty]
        public string Notes { get; set; }

        [BindProperty]
        public string StockSource { get; set; } // "Production" or "Store"

        [BindProperty]
        public List<StockReturnItemModel> ReturnItems { get; set; } = new();

        public List<SelectListItem> Categories { get; set; } = new();
        public List<SelectListItem> Reasons { get; set; } = new();

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockReturn_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StockReturn_Sales");
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            // Default dates if not provided
            if (!FromDate.HasValue) FromDate = DateTime.Today;
            if (!ToDate.HasValue) ToDate = DateTime.Today;

            // Generate Return No
            ReturnNo = await GenerateReturnNo(companyId);
            ReturnDate = DateTime.Now;

            // Load Categories from database
            await LoadCategoriesFromDatabase(companyId);

            // Load Reasons from database
            await LoadReasonsFromDatabase(companyId);

            if (tenantId.HasValue)
            {
                await LoadStockReturnsAsync(companyId, tenantId.Value);
            }

            return Page();
        }

        private async Task LoadStockReturnsAsync(Guid companyId, Guid tenantId)
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT r.retno, r.retdate, r.total, r.name, r.notes, r.return_source, rr.reason 
                    FROM tblstockreturn r
                    LEFT JOIN tblreturnreason rr ON r.reasonid = rr.reasonid
                    WHERE r.""CompanyId"" = @CompanyId AND r.""TenantId"" = @TenantId
                      AND r.retdate::date >= @FromDate AND r.retdate::date <= @ToDate
                    ORDER BY r.retno DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Value.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Value.Date);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    StockReturns.Add(new StockReturnListModel
                    {
                        ReturnNo = reader.GetInt32(0),
                        ReturnDate = reader.GetDateTime(1),
                        Total = reader.GetDecimal(2),
                        PersonName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        Notes = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        ReturnSource = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        Reason = reader.IsDBNull(6) ? "" : reader.GetString(6)
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading stock returns: {ex.Message}");
            }
        }

        private async Task<string> GenerateReturnNo(Guid companyId)
        {
            if (companyId == Guid.Empty)
            {
                return "1";
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT COALESCE(MAX(retno), 0) + 1 FROM tblstockreturn WHERE ""CompanyId"" = @CompanyId";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString() ?? "1";
            }
            catch (Exception)
            {
                return "1";
            }
        }

        private async Task LoadCategoriesFromDatabase(Guid companyId)
        {
            Categories = new List<SelectListItem>
            {
                new SelectListItem { Value = "", Text = "select" }
            };

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT categoryid, category FROM tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY category";
                
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(), // categoryid
                        Text = reader.GetString(1) // category
                    });
                }
            }
            catch (Exception)
            {
                // If table doesn't exist or error occurs, keep the default "select" option
            }
        }

        private async Task LoadReasonsFromDatabase(Guid companyId)
        {
            Reasons = new List<SelectListItem>
            {
                new SelectListItem { Value = "", Text = "Select Reason" }
            };

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT reasonid, reason FROM tblreturnreason ORDER BY reason";
                
                await using var cmd = new NpgsqlCommand(sql, con);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Reasons.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(), // reasonid
                        Text = reader.GetString(1) // reason
                    });
                }
            }
            catch (Exception)
            {
                // If table doesn't exist or error occurs, keep the default "Select Reason" option
            }
        }

        public async Task<JsonResult> OnGetCategoriesAsync([Microsoft.AspNetCore.Mvc.FromQuery] string sourceType)
        {
            var categories = new List<object>();
            var companyId = GetCompanyId();
            
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Determine IDs (kept for reference, though sourceType dictates table)
                // Guid? productionId = null; // Unused
                // Guid? storeId = null; // Unused
                // ... (omitted fetching if not used, but let's keep it clean)

                string sql;
                if (!string.IsNullOrEmpty(sourceType) && sourceType.Equals("Store", StringComparison.OrdinalIgnoreCase))
                {
                    // Store: Ingredient Categories (tblingridentscategory)
                    sql = @"SELECT ""IngCatID"" as categoryid, ""IngreCategory"" as category FROM tblingridentscategory ORDER BY ""IngreCategory""";
                }
                else
                {
                    // Production or Default: Product Categories (tblcategory)
                    sql = @"SELECT categoryid, category FROM tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY category";
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                // if filtering by stock: cmd.Parameters.AddWithValue("@Pid", productionId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    categories.Add(new
                    {
                        value = reader.GetInt32(0).ToString(),
                        text = reader.GetString(1)
                    });
                }
            }
            catch (Exception) { }

            return new JsonResult(categories);
        }

        public async Task<JsonResult> OnGetItemsByCategoryAsync(int categoryId, [Microsoft.AspNetCore.Mvc.FromQuery] string sourceType)
        {
            var items = new List<object>();
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (tenantId == null) return new JsonResult(new { error = "Session expired" });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch Branch IDs
                Guid? productionId = null;
                Guid? storeId = null;
                const string branchInfoSql = @"SELECT productionid, storeid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                using (var infoCmd = new NpgsqlCommand(branchInfoSql, con))
                {
                    infoCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    using (var r = await infoCmd.ExecuteReaderAsync())
                    {
                        if (await r.ReadAsync())
                        {
                            if (!r.IsDBNull(0)) productionId = r.GetGuid(0);
                            if (!r.IsDBNull(1)) storeId = r.GetGuid(1);
                        }
                    }
                }

                string sql;
                if (!string.IsNullOrEmpty(sourceType) && sourceType.Equals("Store", StringComparison.OrdinalIgnoreCase))
                {
                    // Store: Ingredients — filter by branch's storeid
                    sql = @"
                        SELECT 
                            i.""IngridID"" as itemid,
                            i.""IngredientName"" as itemname,
                            COALESCE(sq.store_qty, 0) as available_qty,
                            COALESCE(i.""LastPurRate"", 0) as rate,
                            COALESCE(u.""UomName"", i.""Units"", 'Nos') as unit
                        FROM tblingridents i
                        LEFT JOIN tblstoreqty sq ON i.""IngridID"" = sq.itemid AND (sq.storeid = @StoreId OR (sq.storeid IS NULL AND @StoreId IS NULL))
                        LEFT JOIN tbluom u ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                        WHERE i.""IngCatID"" = @CategoryId 
                          AND i.""CompanyId"" = @CompanyId
                        ORDER BY i.""IngredientName""";
                }
                else
                {
                    // Production (Default): Products — filter by branch's stock (for Sales parity) or prod_qty
                    // If we have a StoreId, prioritize tblstock (same as Billing)
                    if (storeId.HasValue)
                    {
                        sql = @"
                            SELECT 
                                i.itemid,
                                i.itemname,
                                COALESCE(CAST(s.quantity AS NUMERIC), 0) as available_qty,
                                COALESCE(i.mrpprice, 0) as rate,
                                COALESCE(i.uom, 'Nos') as unit
                            FROM tblitems i
                            LEFT JOIN tblstock s ON i.itemid = s.itemid AND s.""TenantId"" = @TenantId
                            WHERE i.categoryid = @CategoryId 
                              AND i.""CompanyId"" = @CompanyId
                            ORDER BY i.itemname";
                    }
                    else
                    {
                        sql = @"
                            SELECT 
                                i.itemid,
                                i.itemname,
                                COALESCE(pq.prod_qty, 0) as available_qty,
                                COALESCE(i.mrpprice, 0) as rate,
                                COALESCE(i.uom, 'Nos') as unit
                            FROM tblitems i
                            LEFT JOIN tblproductionqty pq ON i.itemid = pq.itemid AND (pq.productionid = @ProductionId OR (pq.productionid IS NULL AND @ProductionId IS NULL))
                            WHERE i.categoryid = @CategoryId 
                              AND i.""CompanyId"" = @CompanyId
                            ORDER BY i.itemname";
                    }
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                cmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        itemId = reader.GetInt32(0),
                        itemName = reader.GetString(1),
                        availableQty = reader.GetDecimal(2),
                        rate = reader.GetDecimal(3),
                        unit = reader.GetString(4)
                    });
                }
            }
            catch (Exception ex)
            {
                return new JsonResult(new { error = ex.Message });
            }

            return new JsonResult(items);
        }


        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/StockReturn_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null)
            {
                TempData["Error"] = "Invalid session. Please login again.";
                return RedirectToPage("/StockReturn_Sales");
            }

            // Log for debugging
            System.Diagnostics.Debug.WriteLine($"ReturnItems count: {ReturnItems?.Count ?? 0}");
            System.Diagnostics.Debug.WriteLine($"Reason: {Reason}");
            System.Diagnostics.Debug.WriteLine($"PersonName: {PersonName}");

            // Validation
            if (string.IsNullOrEmpty(Reason))
            {
                TempData["Error"] = "Please select a reason for return.";
                return RedirectToPage("/StockReturn_Sales");
            }

            if (string.IsNullOrEmpty(PersonName))
            {
                TempData["Error"] = "Please enter the person name.";
                return RedirectToPage("/StockReturn_Sales");
            }

            if (ReturnItems == null || ReturnItems.Count == 0)
            {
                TempData["Error"] = $"Please add at least one item to return. Items received: {ReturnItems?.Count ?? 0}";
                return RedirectToPage("/StockReturn_Sales");
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                    // 1. Determine Branch Type and ID (Production vs Store)
                    Guid? productionId = null;
                    Guid? storeId = null;
                    const string branchTypeSql = @"SELECT productionid, storeid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                    using (var typeCmd = new NpgsqlCommand(branchTypeSql, con, transaction))
                    {
                        typeCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        using (var tReader = await typeCmd.ExecuteReaderAsync())
                        {
                            if (await tReader.ReadAsync())
                            {
                                if (!tReader.IsDBNull(0)) productionId = tReader.GetGuid(0);
                                if (!tReader.IsDBNull(1)) storeId = tReader.GetGuid(1);
                            }
                        }
                    }

                    // Generate next return number inside transaction
                    string nextReturnNo = "1";
                    const string getNextNoSql = @"SELECT COALESCE(MAX(retno), 0) + 1 FROM tblstockreturn WHERE ""CompanyId"" = @CompanyId";
                    await using (var nextNoCmd = new NpgsqlCommand(getNextNoSql, con, transaction))
                    {
                        nextNoCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var result = await nextNoCmd.ExecuteScalarAsync();
                        nextReturnNo = result?.ToString() ?? "1";
                    }

                    System.Diagnostics.Debug.WriteLine($"Generated Return No: {nextReturnNo}");

                    // Calculate total
                    decimal total = 0;
                    foreach (var item in ReturnItems)
                    {
                        total += item.Amount;
                    }

                    // Insert into tblstockreturn
                    const string insertHeaderSql = @"
                        INSERT INTO tblstockreturn (
                            retno, retdate, total, name, reasonid, notes, ""TenantId"", ""CompanyId"", productionid, storeid, return_source
                        ) VALUES (
                            @RetNo, @RetDate, @Total, @Name, @ReasonId, @Notes, @TenantId, @CompanyId, @ProductionId, @StoreId, @ReturnSource
                        )";

                    await using (var headerCmd = new NpgsqlCommand(insertHeaderSql, con, transaction))
                    {
                        headerCmd.Parameters.AddWithValue("@RetNo", int.Parse(nextReturnNo)); // Convert to int
                        headerCmd.Parameters.AddWithValue("@RetDate", ReturnDate);
                        headerCmd.Parameters.AddWithValue("@Total", total);
                        headerCmd.Parameters.AddWithValue("@Name", PersonName);
                        headerCmd.Parameters.AddWithValue("@ReasonId", int.Parse(Reason));
                        headerCmd.Parameters.AddWithValue("@Notes", (object)Notes ?? DBNull.Value);
                        headerCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        headerCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        headerCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                        headerCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        headerCmd.Parameters.AddWithValue("@ReturnSource", (object)StockSource ?? DBNull.Value);

                        await headerCmd.ExecuteNonQueryAsync();
                    }


                    // Update Stock - Determine which table to update based on SELECTED SOURCE
                    string updateStockSql = "";
                    if (StockSource == "Production")
                    {
                        if (storeId.HasValue)
                        {
                            // If returning items from a store, update tblstock (Saleable stock)
                            updateStockSql = @"
                                UPDATE tblstock 
                                SET quantity = CAST((CAST(COALESCE(NULLIF(quantity, ''), '0') AS NUMERIC) - @ReturnQty) AS VARCHAR)
                                WHERE itemid = @ItemId AND ""TenantId"" = @TenantId";
                        }
                        else if (productionId.HasValue)
                        {
                            updateStockSql = @"
                                UPDATE tblproductionqty 
                                SET prod_qty = prod_qty - @ReturnQty
                                WHERE itemid = @ItemId AND productionid = @ProductionId AND ""CompanyId"" = @CompanyId";
                        }
                    }
                    else if (StockSource == "Store" && storeId.HasValue)
                    {
                         updateStockSql = @"
                            UPDATE tblstoreqty 
                            SET store_qty = store_qty - @ReturnQty
                            WHERE itemid = @ItemId AND storeid = @StoreId AND ""CompanyId"" = @CompanyId";
                    }

                    if (string.IsNullOrEmpty(updateStockSql))
                    {
                        throw new Exception("Invalid Stock Source or Missing ID for selected source.");
                    }

                    // Insert into tbltransstockreturn
                    const string insertTransSql = @"
                        INSERT INTO tbltransstockreturn (
                            retno, categoryid, subcategoryid, stockid, quantity, unitprice, disc, amount, istransfer, createddate
                        ) VALUES (
                            @RetNo, @CategoryId, @SubCategoryId, @StockId, @Quantity, @UnitPrice, @Disc, @Amount, @IsTransfer, @CreatedDate
                        )";

                    foreach (var item in ReturnItems)
                    {
                        // Update Stock
                        await using (var stockCmd = new NpgsqlCommand(updateStockSql, con, transaction))
                        {
                            stockCmd.Parameters.AddWithValue("@ReturnQty", item.ReturnQty);
                            stockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            stockCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            stockCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                            if (productionId.HasValue) 
                                stockCmd.Parameters.AddWithValue("@ProductionId", productionId.Value);
                            else 
                                stockCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                                
                            await stockCmd.ExecuteNonQueryAsync();
                        }

                        // Insert Transaction Details
                        await using (var transCmd = new NpgsqlCommand(insertTransSql, con, transaction))
                        {
                            transCmd.Parameters.AddWithValue("@RetNo", int.Parse(nextReturnNo));
                            transCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                            transCmd.Parameters.AddWithValue("@SubCategoryId", DBNull.Value);
                            transCmd.Parameters.AddWithValue("@StockId", item.ItemId);
                            transCmd.Parameters.AddWithValue("@Quantity", item.ReturnQty);
                            transCmd.Parameters.AddWithValue("@UnitPrice", item.Rate);
                            transCmd.Parameters.AddWithValue("@Disc", 0m);
                            transCmd.Parameters.AddWithValue("@Amount", item.Amount);
                            transCmd.Parameters.AddWithValue("@IsTransfer", false);
                            transCmd.Parameters.AddWithValue("@CreatedDate", DateTime.Now);
                            
                            await transCmd.ExecuteNonQueryAsync();
                        }
                    }

                    await transaction.CommitAsync();

                    TempData["Message"] = $"Stock return {nextReturnNo} saved successfully!";
                    return RedirectToPage("/StockReturn_Sales");
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    TempData["Error"] = $"Error saving stock return: {ex.Message}";
                    return RedirectToPage("/StockReturn_Sales");
                }
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"Database connection error: {ex.Message}";
                return RedirectToPage("/StockReturn_Sales");
            }
        }
    }
}
