using System;
using System.Text;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services; // Required for ITenantAccessor
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering; // Required for SelectListItem
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    // A model to hold the data for the "Finished Goods Details" table
    public class FinishedGoodItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Code { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal Mrp { get; set; }
        public decimal Stock { get; set; }
        public decimal ParStock { get; set; }
        public string Unit { get; set; }
        public decimal Qty { get; set; }
    }

    public class ProductionStockEntry
    {
        public int FinishNo { get; set; }
        public DateTime FinishDate { get; set; }
        public string Prepared { get; set; }
    }

    public class ProductionStockModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionStockModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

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
        [Required(ErrorMessage = "Prepared By field is required.")]
        public string PreparedBy { get; set; } = string.Empty;

        // This binds the list of items from the right-hand table ("queue")
        [BindProperty]
        public List<FinishedGoodItem> RequestItems { get; set; }

        // Filter Properties
        [BindProperty(SupportsGet = true)]
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime? FilterFromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime? FilterToDate { get; set; }

        // This property is NOT used to render the page, but is needed
        // by the LoadFinishedGoodsAsync method which is called by OnGetItemsAsync.
        public List<FinishedGoodItem> Items { get; set; }

        public List<ProductionStockEntry> GridItems { get; set; } = new();


        // --- Constructor ---
        public ProductionStockModel(IConfiguration configuration, ILogger<ProductionStockModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            // Initialize lists
            Categories = new List<SelectListItem>();
            ReceiveNumbers = new List<SelectListItem>();
            Items = new List<FinishedGoodItem>();
            RequestItems = new List<FinishedGoodItem>();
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
            if (!await _permissionService.CanViewAsync(User, "/ProductionStock_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/ProductionStock_Production");

            if (FilterFromDate == null) FilterFromDate = DateTime.Now;
            if (FilterToDate == null) FilterToDate = DateTime.Now;

            // Load all dropdowns in parallel
            await Task.WhenAll(
                LoadReceiveNumbersAsync(),
                LoadCategoriesAsync(),
                LoadNextFinishNoAsync(),
                LoadGridItemsAsync()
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
                const string sql = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY ""category"";";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("categoryid")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("category"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories for production stock.");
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

        public async Task<JsonResult> OnGetNextFinishNoAsync()
        {
            await LoadNextFinishNoAsync();
            return new JsonResult(new { finishNo = FinishNo });
        }

        public async Task<JsonResult> OnGetEntryDetailsAsync(int finishNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Session expired." });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Load Master Info
                const string masterSql = @"SELECT ""finishdate"", ""prepared"" 
                                         FROM public.tblfinishitemmaterials 
                                         WHERE ""finishno"" = @FinishNo AND ""CompanyId"" = @CompanyId";
                await using var mCmd = new NpgsqlCommand(masterSql, con);
                mCmd.Parameters.AddWithValue("@FinishNo", finishNo);
                mCmd.Parameters.AddWithValue("@CompanyId", companyId);

                DateTime? finishDate = null;
                string prepared = "";

                await using (var reader = await mCmd.ExecuteReaderAsync())
                {
                    if (await reader.ReadAsync())
                    {
                        finishDate = reader.GetDateTime(0);
                        prepared = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    }
                }

                if (!finishDate.HasValue)
                {
                    return new JsonResult(new { success = false, message = "Entry not found for this company." });
                }

                // 2. Load Items (Ensuring we only get items for this finishno)
                const string detailSql = @"
                    SELECT 
                        t.itemid, 
                        i.itemname, 
                        c.category, 
                        '0' as code, 
                        COALESCE(i.mrpprice, 0) as mrp, 
                        t.qty, 
                        COALESCE(u.""UomName"", i.uom, 'Nos') as unit,
                        c.categoryid, 
                        0 as stock
                    FROM public.tbltransfinishitemmaterials t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId""
                         AND u.""CompanyId"" = i.""CompanyId""
                    WHERE t.finishno = @FinishNo";

                var items = new List<FinishedGoodItem>();
                await using (var dCmd = new NpgsqlCommand(detailSql, con))
                {
                    dCmd.Parameters.AddWithValue("@FinishNo", finishNo);
                    await using var reader = await dCmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        items.Add(new FinishedGoodItem
                        {
                            ItemId = reader.GetInt32(0),
                            Item = reader.IsDBNull(1) ? "" : reader.GetString(1),
                            Category = reader.IsDBNull(2) ? "" : reader.GetString(2),
                            Code = reader.IsDBNull(3) ? "0" : reader.GetString(3),
                            Mrp = Convert.ToDecimal(reader.GetValue(4)),
                            Qty = Convert.ToDecimal(reader.GetValue(5)),
                            Unit = reader.IsDBNull(6) ? "Nos" : reader.GetString(6),
                            CategoryId = reader.GetInt32(7),
                            Stock = Convert.ToDecimal(reader.GetValue(8))
                        });
                    }
                }

                return new JsonResult(new { 
                    success = true, 
                    finishNo, 
                    finishDate = finishDate.Value.ToString("yyyy-MM-dd"), 
                    prepared, 
                    items 
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading entry details for finish no {FinishNo}", finishNo);
                return new JsonResult(new { success = false, message = "An error occurred while loading details." });
            }
        }

        // --- AJAX HANDLER for "From Request" Dropdown ---
        // This would be called by JavaScript when the user selects a "Receive No"
        // while in "From Request" mode.
        public async Task<JsonResult> OnGetItemsFromRequestAsync(string receiveNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || string.IsNullOrEmpty(receiveNo))
                return new JsonResult(new List<FinishedGoodItem>());

            var items = new List<FinishedGoodItem>();
            _logger.LogInformation($"Loading items for request: {receiveNo}");

            // TODO: This is a placeholder query.
            // You would query 'tbltranspurchaserequest' and join with 'tblitems'
            // to get the items associated with that 'receiveNo' (which is 'requestid').

            // Example of what it *might* look like:
            // items.Add(new FinishedGoodItem { ItemId = 1, Item = "Item from Request", ... });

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
                    FROM public.tblfinishitemmaterials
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

        private async Task LoadGridItemsAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch ProductionId for current tenant
                Guid? productionId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var prodCmd = new NpgsqlCommand(prodSql, con))
                    {
                        prodCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await prodCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            productionId = (Guid)result;
                        }
                    }
                }

                var sqlBuilder = new System.Text.StringBuilder(@"
                    SELECT finishno, finishdate, prepared 
                    FROM public.tblfinishitemmaterials 
                    WHERE ""CompanyId"" = @CompanyId AND (productionid = @ProductionId OR @ProductionId IS NULL)");

                if (FilterFromDate.HasValue)
                {
                    sqlBuilder.Append(" AND finishdate >= @FromDate");
                }
                if (FilterToDate.HasValue)
                {
                    sqlBuilder.Append(" AND finishdate <= @ToDate");
                }

                sqlBuilder.Append(" ORDER BY finishdate DESC, finishno DESC;");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);

                if (FilterFromDate.HasValue)
                {
                    cmd.Parameters.AddWithValue("@FromDate", FilterFromDate.Value.Date);
                }
                if (FilterToDate.HasValue)
                {
                    cmd.Parameters.AddWithValue("@ToDate", FilterToDate.Value.Date.Date.AddDays(1).AddSeconds(-1));
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    GridItems.Add(new ProductionStockEntry
                    {
                        FinishNo = reader.GetInt32(0),
                        FinishDate = reader.GetDateTime(1),
                        Prepared = reader.IsDBNull(2) ? "" : reader.GetString(2)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading grid items for production stock.");
            }
        }

        // --- Load finished goods with category filter ---
        private async Task<List<FinishedGoodItem>> LoadFinishedGoodsAsync(int? categoryId)
        {
            var items = new List<FinishedGoodItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return items;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch ProductionId for current tenant
                Guid? productionId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var prodCmd = new NpgsqlCommand(prodSql, con))
                    {
                        prodCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await prodCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            productionId = (Guid)result;
                        }
                    }
                }

                // SQL Query
                var sqlBuilder = new StringBuilder(@"
            SELECT 
                c.""category"", 
                i.""itemname"", 
                i.""itemid"", 
                i.""categoryid"", 
                '0' AS Code, 
                COALESCE(i.mrpprice, 0) AS Mrp, 
                COALESCE(p.prod_qty, 0) AS Stock,
                COALESCE(par_stock.par_qty, 0) AS ParStock,
                COALESCE(u.""UomName"", i.uom, 'Nos') AS Unit
            FROM public.tblitems i
            JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
            LEFT JOIN public.tblproductionqty p ON i.""itemid"" = p.itemid 
                AND (p.productionid = @ProductionId OR @ProductionId IS NULL)
            LEFT JOIN (
                SELECT m.""FGItemId"", SUM(pq.prod_qty) as par_qty
                FROM public.tblfrozenfgmapping m
                JOIN public.tblparproductionqty pq ON m.""FrozenItemId"" = pq.itemid
                WHERE m.""CompanyId"" = @CompanyId 
                  AND (pq.productionid = @ProductionId OR @ProductionId IS NULL)
                  AND m.""IsActive"" = TRUE
                GROUP BY m.""FGItemId""
            ) par_stock ON i.itemid = par_stock.""FGItemId""
            LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" 
                AND u.""CompanyId"" = i.""CompanyId""
            WHERE i.""CompanyId"" = @CompanyId");

                // Optional filter
                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    sqlBuilder.Append(@" AND i.""categoryid"" = @CategoryId");
                }

                sqlBuilder.Append(@" ORDER BY c.""category"", i.""itemname"";");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);

                if (categoryId.HasValue && categoryId.Value > 0)
                    cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new FinishedGoodItem
                    {
                        CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                        ItemId = reader.GetInt32(reader.GetOrdinal("itemid")),
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        Item = reader.GetString(reader.GetOrdinal("itemname")),
                        Code = reader.GetString(reader.GetOrdinal("Code")),
                        Mrp = Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("Mrp"))),
                        Stock = Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("Stock"))),
                        ParStock = Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("ParStock"))),
                        Unit = reader.GetString(reader.GetOrdinal("Unit"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading finished goods items.");
            }

            return items;
        }


        // --- AJAX HANDLER for Form Submit (Updated to include tblproductionqty) ---
        public async Task<JsonResult> OnPostSubmitProductionAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/ProductionStock_Production"))
            {
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to add production stock." });
            }

            if (RequestItems == null || !RequestItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items in the queue to save." });
            }

            if (FinishNo <= 0)
            {
                return new JsonResult(new { success = false, message = "Finish No. must be a valid number." });
            }

            if (string.IsNullOrWhiteSpace(PreparedBy))
            {
                return new JsonResult(new { success = false, message = "Prepared By field is required." });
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
                // Fetch ProductionId for current tenant
                Guid? productionId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var prodCmd = new NpgsqlCommand(prodSql, con, transaction))
                    {
                        prodCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var result = await prodCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            productionId = (Guid)result;
                        }
                    }
                }

                // === 1. Insert into Master Table (tblfinishitemmaterials) ===
                const string masterSql = @"INSERT INTO public.tblfinishitemmaterials(
                                ""finishno"", ""finishdate"", ""prepared"", ""CompanyId"",
                                ""closingtype"", ""entrytype"", productionid
                            )
                            VALUES (
                                @FinishNo, @FinishDate, @PreparedBy, @CompanyId,
                                @ClosingType, @EntryType, @ProductionId
                            );";

                await using (var masterCmd = new NpgsqlCommand(masterSql, con, transaction))
                {
                    masterCmd.Parameters.AddWithValue("@FinishNo", FinishNo);
                    masterCmd.Parameters.AddWithValue("@FinishDate", FinishDate);
                    masterCmd.Parameters.AddWithValue("@PreparedBy", (object)PreparedBy ?? DBNull.Value);
                    masterCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    masterCmd.Parameters.AddWithValue("@ClosingType", "N");
                    masterCmd.Parameters.AddWithValue("@EntryType", 123);
                    masterCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                    await masterCmd.ExecuteNonQueryAsync();
                }

                // === 2. Define SQL for Detail Tables ===
                const string detailSql = @"INSERT INTO public.tbltransfinishitemmaterials(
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
                        // --- Insert into tbltransfinishitemmaterials ---
                        await using var detailCmd = new NpgsqlCommand(detailSql, con, transaction);
                        detailCmd.Parameters.AddWithValue("@FinishNo", FinishNo);
                        detailCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        detailCmd.Parameters.AddWithValue("@Qty", item.Qty);
                        detailCmd.Parameters.AddWithValue("@ReadyQty", item.Qty);
                        await detailCmd.ExecuteNonQueryAsync();

                        // --- NEW: Manual Upsert into tblproductionqty ---
                        // Check if item exists for this production
                        const string checkStockSql = @"SELECT COUNT(1) FROM public.tblproductionqty WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId AND (productionid = @ProductionId OR (productionid IS NULL AND @ProductionId IS NULL))";
                        await using var checkCmd = new NpgsqlCommand(checkStockSql, con, transaction);
                        checkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        checkCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                        var exists = (long)await checkCmd.ExecuteScalarAsync() > 0;

                        if (exists)
                        {
                            // Update
                            const string updateStockSql = @"UPDATE public.tblproductionqty SET prod_qty = prod_qty + @Qty WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId AND (productionid = @ProductionId OR (productionid IS NULL AND @ProductionId IS NULL))";
                            await using var updateCmd = new NpgsqlCommand(updateStockSql, con, transaction);
                            updateCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            updateCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            updateCmd.Parameters.AddWithValue("@Qty", item.Qty);
                            updateCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                            await updateCmd.ExecuteNonQueryAsync();
                        }
                        else
                        {
                            // Insert
                            const string insertStockSql = @"INSERT INTO public.tblproductionqty(itemid, prod_qty, productionid, ""CompanyId"") VALUES (@ItemId, @Qty, @ProductionId, @CompanyId)";
                            await using var insertCmd = new NpgsqlCommand(insertStockSql, con, transaction);
                            insertCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            insertCmd.Parameters.AddWithValue("@Qty", item.Qty);
                            insertCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                            insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            await insertCmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                // If all inserts are successful, commit the transaction
                await transaction.CommitAsync();

                _logger.LogInformation($"Successfully created Finish No: {FinishNo}");
                return new JsonResult(new { success = true, message = "Production stock saved successfully!" });
            }
            catch (Exception ex)
            {
                // If anything goes wrong, roll back the transaction
                await transaction.RollbackAsync();
                _logger.LogError(ex, $"Error saving production stock for Finish No: {FinishNo}");
                return new JsonResult(new { success = false, message = "An error occurred. See logs for details." });
            }
        }

        // --- NEW HANDLER for Execute Raw (Deduct Ingredients) ---
        public async Task<JsonResult> OnPostExecuteRawAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/ProductionStock_Production"))
            {
                return new JsonResult(new { success = false, message = "Access Denied." });
            }

            if (RequestItems == null || !RequestItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items in the queue." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Session expired." });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                Guid? productionId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId.HasValue)
                {
                    const string pSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @tid LIMIT 1";
                    await using var pCmd = new NpgsqlCommand(pSql, con, transaction);
                    pCmd.Parameters.AddWithValue("@tid", tenantId.Value);
                    var pRes = await pCmd.ExecuteScalarAsync();
                    if (pRes != null && pRes != DBNull.Value) productionId = (Guid)pRes;
                }
                if (!productionId.HasValue) return new JsonResult(new { success = false, message = "Production Unit not linked." });

                const string recipeSql = @"
                    SELECT rs.totalqty, trs.semiitemid, trs.recqty, ing.""IngredientName""
                    FROM public.tblrecipesetting rs
                    JOIN public.tbltransrecipesetting trs ON rs.recipesettingid = trs.recipesettingid
                    JOIN public.tblingridents ing ON trs.semiitemid = ing.""IngridID""
                    WHERE rs.itemid = @ItemId AND rs.""CompanyId"" = @CompanyId";

                const string parMappingSql = @"
                    SELECT ""FrozenItemId"", ""Quantity"", i.""itemname""
                    FROM public.tblfrozenfgmapping m
                    JOIN public.tblitems i ON m.""FrozenItemId"" = i.itemid
                    WHERE m.""FGItemId"" = @FGId AND m.""CompanyId"" = @CompanyId AND m.""IsActive"" = TRUE";

                const string checkStoreStockSql = @"SELECT quantity FROM public.tblproductionstoreqty WHERE itemid = @ItemId AND productionid = @ProductionId AND ""CompanyId"" = @CompanyId";
                const string updateStoreStockSql = @"UPDATE public.tblproductionstoreqty SET quantity = quantity - @Qty, updated_at = NOW() WHERE itemid = @ItemId AND productionid = @ProductionId AND ""CompanyId"" = @CompanyId";

                var totalRawRequirements = new Dictionary<int, (decimal Quantity, string Name)>();

                foreach (var item in RequestItems)
                {
                    if (item.Qty <= 0) continue;

                    // Direct Recipe
                    await AddRequirementsFromRecipeInternalAsync(item.ItemId, item.Qty, totalRawRequirements, con, transaction, recipeSql, companyId);

                    // Linked Frozen Items (Directly aggregate their raw materials)
                    var parList = new List<(int ParId, decimal Factor, string Name)>();
                    await using (var cmd = new NpgsqlCommand(parMappingSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@FGId", item.ItemId);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await using (var rdr = await cmd.ExecuteReaderAsync())
                        {
                            while (await rdr.ReadAsync()) parList.Add((rdr.GetInt32(0), rdr.GetDecimal(1), rdr.GetString(2)));
                        }
                    }

                    foreach (var par in parList)
                    {
                        decimal requiredParQty = item.Qty * par.Factor;
                        await AddRequirementsFromRecipeInternalAsync(par.ParId, requiredParQty, totalRawRequirements, con, transaction, recipeSql, companyId);
                    }
                }

                if (totalRawRequirements.Count == 0) return new JsonResult(new { success = false, message = "No recipes or mappings found." });

                // Validate Raw materials
                var shortages = new List<string>();
                foreach (var req in totalRawRequirements)
                {
                    decimal avail = 0;
                    await using (var sCmd = new NpgsqlCommand(checkStoreStockSql, con, transaction))
                    {
                        sCmd.Parameters.AddWithValue("@ItemId", req.Key);
                        sCmd.Parameters.AddWithValue("@ProductionId", productionId.Value);
                        sCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var res = await sCmd.ExecuteScalarAsync();
                        if (res != null && res != DBNull.Value) avail = Convert.ToDecimal(res);
                    }
                    if (avail < req.Value.Quantity) shortages.Add($"{req.Value.Name} (Req: {req.Value.Quantity:0.###}, Avail: {avail:0.###})");
                }
                if (shortages.Any()) return new JsonResult(new { success = false, message = "Insufficient Store Stock: " + string.Join(", ", shortages) });

                // Deduct Raw Stock
                foreach (var rd in totalRawRequirements)
                {
                    await using var cmd = new NpgsqlCommand(updateStoreStockSql, con, transaction);
                    cmd.Parameters.AddWithValue("@Qty", rd.Value.Quantity); cmd.Parameters.AddWithValue("@ItemId", rd.Key);
                    cmd.Parameters.AddWithValue("@ProductionId", productionId.Value); cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await cmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, message = "Raw materials deducted successfully! (Including linked frozen items)" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error in ExecuteRaw fallback");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }

        public async Task<JsonResult> OnPostExecuteParAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/ProductionStock_Production"))
            {
                return new JsonResult(new { success = false, message = "Access Denied." });
            }

            if (RequestItems == null || !RequestItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items in the queue." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Session expired." });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                Guid? productionId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId.HasValue)
                {
                    const string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @tid LIMIT 1";
                    await using var prodCmd = new NpgsqlCommand(prodSql, con, transaction);
                    prodCmd.Parameters.AddWithValue("@tid", tenantId.Value);
                    var result = await prodCmd.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value) productionId = (Guid)result;
                }
                if (!productionId.HasValue) return new JsonResult(new { success = false, message = "Production Unit not linked." });

                const string mappingSql = @"
                    SELECT ""FrozenItemId"", ""Quantity"", i.""itemname""
                    FROM public.tblfrozenfgmapping m
                    JOIN public.tblitems i ON m.""FrozenItemId"" = i.itemid
                    WHERE m.""FGItemId"" = @FGId AND m.""CompanyId"" = @CompanyId AND m.""IsActive"" = TRUE";

                var parRequirements = new Dictionary<int, (decimal Quantity, string Name)>();

                foreach (var item in RequestItems)
                {
                    if (item.Qty <= 0) continue;
                    await using (var cmd = new NpgsqlCommand(mappingSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@FGId", item.ItemId);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await using var reader = await cmd.ExecuteReaderAsync();
                        while (await reader.ReadAsync())
                        {
                            var parId = reader.GetInt32(0);
                            var factor = reader.GetDecimal(1);
                            var parName = reader.GetString(2);
                            var needed = item.Qty * factor;
                            if (parRequirements.ContainsKey(parId)) parRequirements[parId] = (parRequirements[parId].Quantity + needed, parName);
                            else parRequirements.Add(parId, (needed, parName));
                        }
                    }
                }

                if (parRequirements.Count == 0) return new JsonResult(new { success = false, message = "No par mappings found." });

                const string checkStockSql = @"SELECT prod_qty FROM public.tblparproductionqty WHERE itemid = @ItemId AND productionid = @ProdId AND ""CompanyId"" = @CompanyId";
                var shortages = new List<string>();
                foreach (var req in parRequirements)
                {
                    decimal available = 0;
                    await using (var stockCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                    {
                        stockCmd.Parameters.AddWithValue("@ItemId", req.Key);
                        stockCmd.Parameters.AddWithValue("@ProdId", productionId.Value);
                        stockCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var res = await stockCmd.ExecuteScalarAsync();
                        if (res != null && res != DBNull.Value) available = Convert.ToDecimal(res);
                    }
                    if (available < req.Value.Quantity) shortages.Add($"{req.Value.Name} (Req: {req.Value.Quantity:0.###}, Avail: {available:0.###})");
                }
                if (shortages.Any()) return new JsonResult(new { success = false, message = "Insufficient Par Stock for: " + string.Join(", ", shortages) });

                const string updateStockSql = @"UPDATE public.tblparproductionqty SET prod_qty = prod_qty - @Qty, updated_at = NOW() WHERE itemid = @ItemId AND productionid = @ProdId AND ""CompanyId"" = @CompanyId";
                foreach (var req in parRequirements)
                {
                    await using var updateCmd = new NpgsqlCommand(updateStockSql, con, transaction);
                    updateCmd.Parameters.AddWithValue("@Qty", req.Value.Quantity);
                    updateCmd.Parameters.AddWithValue("@ItemId", req.Key);
                    updateCmd.Parameters.AddWithValue("@ProdId", productionId.Value);
                    updateCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await updateCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, message = "Par Finished Goods deducted successfully!" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error executing par");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }

        private async Task AddRequirementsFromRecipeInternalAsync(int itemId, decimal qty, Dictionary<int, (decimal Quantity, string Name)> requirements, NpgsqlConnection con, NpgsqlTransaction trans, string sql, Guid companyId)
        {
            await using (var cmd = new NpgsqlCommand(sql, con, trans))
            {
                cmd.Parameters.AddWithValue("@ItemId", itemId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    var yield = rdr.GetDecimal(0);
                    var ingId = rdr.GetInt32(1);
                    var ingQty = rdr.GetDecimal(2);
                    var ingName = rdr.GetString(3);
                    if (yield > 0)
                    {
                        var needed = qty * (ingQty / yield);
                        if (requirements.ContainsKey(ingId)) requirements[ingId] = (requirements[ingId].Quantity + needed, ingName);
                        else requirements.Add(ingId, (needed, ingName));
                    }
                }
            }
        }
    }
}