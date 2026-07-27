using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services; // Required for ITenantAccessor
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering; // Required for SelectListItem
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using Npgsql;
using System.IO;
using Microsoft.AspNetCore.Http;
using ClosedXML.Excel;


namespace BigBakeryERP.Pages
{
    // A model to hold the data for the "Finished Goods Details" table
    public class StoreStockItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Code { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal Mrp { get; set; }
        public decimal Stock { get; set; }
        public string Unit { get; set; }
        public decimal Qty { get; set; }
    }

    public class StoreStockModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreStockModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanView { get; set; }
        public bool CanAdd { get; set; }

        // --- Properties for Dropdowns ---
        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> ReceiveNumbers { get; set; }

        // --- Properties to bind to the filter/header fields ---
        [BindProperty]
        public string EntryType { get; set; }

        [BindProperty]
        public string ReceiveNo { get; set; }

        [BindProperty]
        public int CategoryId { get; set; }

        [BindProperty]
        public int FinishNo { get; set; }

        [BindProperty]
        public DateTime FinishDate { get; set; }

        [BindProperty]
        public string PreparedBy { get; set; }

        // This binds the list of items from the right-hand table ("queue")
        [BindProperty]
        public List<StoreStockItem> RequestItems { get; set; }

        // This property is NOT used to render the page, but is needed
        // by the LoadFinishedGoodsAsync method which is called by OnGetItemsAsync.
        public List<StoreStockItem> Items { get; set; }


        // --- Constructor ---
        public StoreStockModel(IConfiguration configuration, ILogger<StoreStockModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            // Initialize lists
            Categories = new List<SelectListItem>();
            ReceiveNumbers = new List<SelectListItem>();
            Items = new List<StoreStockItem>();
            RequestItems = new List<StoreStockItem>();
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

        // --- Runs when the page is first loaded ---
        public async Task<IActionResult> OnGetAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/StoreStock_Store");
            if (!CanView)
                return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreStock_Store");

            // Load all dropdowns in parallel
            await Task.WhenAll(
                LoadReceiveNumbersAsync(),
                LoadCategoriesAsync(),
                LoadNextFinishNoAsync()
            );

            // Note: The main item list is loaded via AJAX (OnGetItemsAsync)
            // based on the category filter, so we don't load it here.

            return Page();
        }

        // --- Methods to Load Dropdown Data ---

        private async Task LoadCategoriesAsync()
        {
            // This logic is identical to the DailyStockRequest page
            Categories = new List<SelectListItem>
            { new SelectListItem { Value = "0", Text = "All" } };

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
                _logger.LogError(ex, "Error loading categories for store stock.");
            }
        }

        private async Task LoadReceiveNumbersAsync()
        {
            // TODO: Replace with your actual query to load request/receive numbers
            // This is a placeholder.
            ReceiveNumbers = new List<SelectListItem>
            {
                new SelectListItem { Value = "", Text = "-- Select --" },
                new SelectListItem { Value = "REQ-001", Text = "REQ-001" },
                new SelectListItem { Value = "REQ-002", Text = "REQ-002" }
            };
            await Task.CompletedTask; // Simulates an async call
        }

        // --- AJAX HANDLER for Category Dropdown ---
        // This is called by JavaScript when the user selects a category.
        public async Task<JsonResult> OnGetItemsAsync(int categoryId)
        {
            var items = await LoadFinishedGoodsAsync(categoryId > 0 ? categoryId : (int?)null);
            return new JsonResult(items);
        }

        // --- AJAX HANDLER for "From Request" Dropdown ---
        // This would be called by JavaScript when the user selects a "Receive No"
        // while in "From Request" mode.
        public async Task<JsonResult> OnGetItemsFromRequestAsync(string receiveNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || string.IsNullOrEmpty(receiveNo))
                return new JsonResult(new List<StoreStockItem>());

            var items = new List<StoreStockItem>();
            _logger.LogInformation($"Loading items for request: {receiveNo}");

            // TODO: This is a placeholder query.
            // You would query 'tbltranspurchaserequest' and join with 'tblitems'
            // to get the items associated with that 'receiveNo' (which is 'requestid').

            // Example of what it *might* look like:
            // items.Add(new StoreStockItem { ItemId = 1, Item = "Item from Request", ... });

            await Task.CompletedTask; // Simulating DB call

            return new JsonResult(items);
        }

        // --- NEW METHOD ---
        // This method gets the next available Finish No.
        private async Task LoadNextFinishNoAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                _logger.LogWarning("LoadNextFinishNoAsync: Could not get CompanyId.");
                FinishNo = 1; // Default to 1 if company is not found
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // This query finds the single highest 'finishno' for the company,
                // handles the case where the table is empty (COALESCE), and adds 1.
                const string sql = @"
                    SELECT COALESCE(MAX(""finishno""), 0) + 1 
                    FROM public.tblstorefinishitemmaterials
                    WHERE ""CompanyId"" = @CompanyId;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                // ExecuteScalarAsync is used because we only expect one value back (the next number)
                var result = await cmd.ExecuteScalarAsync();

                // Convert the result to an int. Handle DBNull just in case.
                FinishNo = Convert.IsDBNull(result) ? 1 : Convert.ToInt32(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading next Finish No.");
                FinishNo = 1; // Default to 1 on error
            }
        }

        // --- Load finished goods with category filter ---
        private async Task<List<StoreStockItem>> LoadFinishedGoodsAsync(int? categoryId)
        {
            var items = new List<StoreStockItem>();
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

                // SQL Query - Build the base query
                var sqlBuilder = new StringBuilder(@"
            SELECT 
                c.""IngreCategory"" AS category, 
                i.""IngredientName"" AS itemname, 
                i.""IngridID"" AS itemid, 
                i.""IngCatID"" AS categoryid, 
                COALESCE(i.""IngredientCode"", '') AS Code, 
                COALESCE(i.""LastPurRate"", 0) AS Mrp, 
                COALESCE(p.store_qty, 0) AS Stock,
                COALESCE(u.""UomName"", i.""Units"", 'Nos') AS Unit
            FROM public.tblingridents i
            LEFT JOIN public.tblingridentscategory c 
                ON i.""IngCatID"" = c.""IngCatID""
            LEFT JOIN public.tblstoreqty p 
                ON i.""IngridID"" = p.itemid");

                // Add storeid filter to the JOIN condition
                if (storeId.HasValue)
                {
                    sqlBuilder.Append(@" AND p.storeid = @StoreId");
                }

                sqlBuilder.Append(@"
            LEFT JOIN public.tbluom u 
                ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
            WHERE i.""CompanyId"" = @CompanyId");

                // Optional filter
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
                    items.Add(new StoreStockItem
                    {
                        CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                        ItemId = reader.GetInt32(reader.GetOrdinal("itemid")),
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        Item = reader.GetString(reader.GetOrdinal("itemname")),
                        Code = reader.GetString(reader.GetOrdinal("Code")),
                        Mrp = reader.GetDecimal(reader.GetOrdinal("Mrp")),
                        Stock = reader.GetDecimal(reader.GetOrdinal("Stock")),
                        Unit = reader.GetString(reader.GetOrdinal("Unit"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading store stock items.");
            }

            return items;
        }


        // --- AJAX HANDLER for Form Submit (Updated to include tblstoreqty) ---
        public async Task<JsonResult> OnPostSubmitStoreStockAsync()
        {
            // Check Add permission
            if (!await _permissionService.CanAddAsync(User, "/StoreStock_Store"))
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to add store stock." });

            if (RequestItems == null || !RequestItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items in the queue to save." });
            }

            if (FinishNo <= 0)
            {
                return new JsonResult(new { success = false, message = "Finish No. must be a valid number." });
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
                // === 1. Insert into Master Table (tblstorefinishitemmaterials) ===
                const string masterSql = @"INSERT INTO public.tblstorefinishitemmaterials(
                                ""finishno"", ""finishdate"", ""prepared"", ""CompanyId"",
                                ""closingtype"", ""entrytype""
                            )
                            VALUES (
                                @FinishNo, @FinishDate, @PreparedBy, @CompanyId,
                                @ClosingType, @EntryType
                            );";

                await using var masterCmd = new NpgsqlCommand(masterSql, con, transaction);

                masterCmd.Parameters.AddWithValue("@FinishNo", FinishNo);
                masterCmd.Parameters.AddWithValue("@FinishDate", FinishDate);
                masterCmd.Parameters.AddWithValue("@PreparedBy", (object)PreparedBy ?? DBNull.Value);
                masterCmd.Parameters.AddWithValue("@CompanyId", companyId);
                masterCmd.Parameters.AddWithValue("@ClosingType", "N");
                masterCmd.Parameters.AddWithValue("@EntryType", 123); // You might want a different entry type for store stock

                await masterCmd.ExecuteNonQueryAsync();

                // === 2. Define SQL for Detail Tables ===
                const string detailSql = @"INSERT INTO public.tbltransstorefinishitemmaterials(
                                ""finishno"", ""itemid"", ""qty"", ""readyqty""
                            )
                            VALUES (
                                @FinishNo, @ItemId, @Qty, @ReadyQty
                            );";




                // === 3. Loop through items and insert into both detail tables ===
                foreach (var item in RequestItems)
                {
                    if (item.Qty > 0)
                    {
                        // --- Insert into tbltransstorefinishitemmaterials ---
                        await using var detailCmd = new NpgsqlCommand(detailSql, con, transaction);
                        detailCmd.Parameters.AddWithValue("@FinishNo", FinishNo);
                        detailCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        detailCmd.Parameters.AddWithValue("@Qty", item.Qty);
                        detailCmd.Parameters.AddWithValue("@ReadyQty", item.Qty);
                        await detailCmd.ExecuteNonQueryAsync();

                        // Fetch StoreId for current tenant
                        Guid? storeId = null;
                        var tenantId = _tenantAccessor.Current?.Id;
                        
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

                        // --- NEW: Upsert into tblstoreqty (Manual Check) ---
                        // Check if item exists for this store
                        const string checkStockSql = @"SELECT COUNT(1) FROM public.tblstoreqty WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";
                        await using var checkCmd = new NpgsqlCommand(checkStockSql, con, transaction);
                        checkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        checkCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        var exists = (long)await checkCmd.ExecuteScalarAsync() > 0;

                        if (exists)
                        {
                            // Update
                            const string updateStockSql = @"UPDATE public.tblstoreqty SET store_qty = store_qty + @Qty WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";
                            await using var updateCmd = new NpgsqlCommand(updateStockSql, con, transaction);
                            updateCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            updateCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            updateCmd.Parameters.AddWithValue("@Qty", item.Qty);
                            updateCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            await updateCmd.ExecuteNonQueryAsync();
                        }
                        else
                        {
                            // Insert
                            const string insertStockSql = @"INSERT INTO public.tblstoreqty(itemid, store_qty, categoryid, storeid, ""CompanyId"") VALUES (@ItemId, @Qty, @CategoryId, @StoreId, @CompanyId)";
                            await using var insertCmd = new NpgsqlCommand(insertStockSql, con, transaction);
                            insertCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            insertCmd.Parameters.AddWithValue("@Qty", item.Qty);
                            insertCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                            insertCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            await insertCmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                // If all inserts are successful, commit the transaction
                await transaction.CommitAsync();

                _logger.LogInformation($"Successfully created Finish No: {FinishNo} (Store Stock)");
                return new JsonResult(new { success = true, message = "Store stock saved successfully!" });
            }
            catch (Exception ex)
            {
                // If anything goes wrong, roll back the transaction
                await transaction.RollbackAsync();
                _logger.LogError(ex, $"Error saving store stock for Finish No: {FinishNo}");
                return new JsonResult(new { success = false, message = "An error occurred. See logs for details." });
            }
        }

        public async Task<IActionResult> OnGetDownloadTemplateAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return BadRequest("Company ID not found.");
            }

            try
            {
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("StoreStockTemplate");

                // Set headers
                worksheet.Cell(1, 1).Value = "Category";
                worksheet.Cell(1, 2).Value = "Item";
                worksheet.Cell(1, 3).Value = "Quantity";

                // Format headers
                var headerRange = worksheet.Range("A1:C1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;

                // Load active ingredients to pre-populate the template
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT c.""IngreCategory"", i.""IngredientName""
                    FROM public.tblingridents i
                    LEFT JOIN public.tblingridentscategory c ON i.""IngCatID"" = c.""IngCatID""
                    WHERE i.""CompanyId"" = @CompanyId
                    ORDER BY c.""IngreCategory"", i.""IngredientName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                int row = 2;
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    worksheet.Cell(row, 1).Value = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    worksheet.Cell(row, 2).Value = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    worksheet.Cell(row, 3).Value = 0; // Default quantity to 0
                    row++;
                }

                worksheet.Columns().AdjustToContents();

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                var content = stream.ToArray();

                return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "StoreStockTemplate.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating store stock Excel template.");
                return StatusCode(500, "Error generating template.");
            }
        }

        public async Task<IActionResult> OnPostUploadExcelAsync(IFormFile excelFile)
        {
            if (!await _permissionService.CanAddAsync(User, "/StoreStock_Store"))
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to add store stock." });

            if (excelFile == null || excelFile.Length == 0)
                return new JsonResult(new { success = false, message = "Please select a valid Excel file." });

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new { success = false, message = "Could not identify company." });

            try
            {
                var matchedItems = new List<StoreStockItem>();
                var errors = new List<string>();

                using var stream = excelFile.OpenReadStream();
                using var workbook = new XLWorkbook(stream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    return new JsonResult(new { success = false, message = "The Excel file is empty." });
                }

                // Check headers
                var firstRow = worksheet.Row(1);
                string col1 = firstRow.Cell(1).Value.ToString().Trim();
                string col2 = firstRow.Cell(2).Value.ToString().Trim();
                string col3 = firstRow.Cell(3).Value.ToString().Trim();

                if (!string.Equals(col1, "Category", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(col2, "Item", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(col3, "Quantity", StringComparison.OrdinalIgnoreCase))
                {
                    return new JsonResult(new { success = false, message = "Invalid template format. The columns must be exactly: Category, Item, Quantity." });
                }

                // Load all existing items for mapping
                var allItems = await LoadFinishedGoodsAsync(null);
                var itemMapWithCategory = new Dictionary<(string, string), StoreStockItem>();
                var itemMapByName = new Dictionary<string, StoreStockItem>(StringComparer.OrdinalIgnoreCase);

                foreach (var item in allItems)
                {
                    var catKey = (item.Category?.Trim().ToLower() ?? "", item.Item?.Trim().ToLower() ?? "");
                    if (!itemMapWithCategory.ContainsKey(catKey))
                    {
                        itemMapWithCategory[catKey] = item;
                    }
                    if (!string.IsNullOrEmpty(item.Item) && !itemMapByName.ContainsKey(item.Item.Trim()))
                    {
                        itemMapByName[item.Item.Trim()] = item;
                    }
                }

                int lastRow = worksheet.LastRowUsed().RowNumber();
                for (int r = 2; r <= lastRow; r++)
                {
                    var row = worksheet.Row(r);
                    string categoryVal = row.Cell(1).Value.ToString().Trim();
                    string itemVal = row.Cell(2).Value.ToString().Trim();
                    string qtyStr = row.Cell(3).Value.ToString().Trim();

                    if (string.IsNullOrEmpty(itemVal))
                    {
                        // Skip empty rows
                        continue;
                    }

                    // Parse quantity
                    if (!decimal.TryParse(qtyStr, out decimal qty))
                    {
                        errors.Add($"Row {r}: Invalid quantity '{qtyStr}' for item '{itemVal}'.");
                        continue;
                    }

                    if (qty <= 0)
                    {
                        // Skip zero or negative quantities silently or just ignore
                        continue;
                    }

                    StoreStockItem matchedItem = null;
                    var searchKey = (categoryVal.ToLower(), itemVal.ToLower());

                    if (itemMapWithCategory.TryGetValue(searchKey, out var itemByCat))
                    {
                        matchedItem = itemByCat;
                    }
                    else if (itemMapByName.TryGetValue(itemVal, out var itemByName))
                    {
                        matchedItem = itemByName;
                    }

                    if (matchedItem != null)
                    {
                        // Clone the item to avoid setting qty on shared references, and set the parsed qty
                        var clone = new StoreStockItem
                        {
                            ItemId = matchedItem.ItemId,
                            CategoryId = matchedItem.CategoryId,
                            Code = matchedItem.Code,
                            Item = matchedItem.Item,
                            Category = matchedItem.Category,
                            Mrp = matchedItem.Mrp,
                            Stock = matchedItem.Stock,
                            Unit = matchedItem.Unit,
                            Qty = qty
                        };
                        matchedItems.Add(clone);
                    }
                    else
                    {
                        errors.Add($"Row {r}: Item '{itemVal}' in category '{categoryVal}' could not be matched with ingredients database.");
                    }
                }

                return new JsonResult(new { success = true, items = matchedItems, errors = errors });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading and parsing store stock Excel file.");
                return new JsonResult(new { success = false, message = "An error occurred while parsing the Excel file: " + ex.Message });
            }
        }
    }
}
