using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using ExcelDataReader;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class BranchStockItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Code { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal Stock { get; set; }
        public string Unit { get; set; }
        public decimal Qty { get; set; }
    }

    public class BranchStockBranchModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BranchStockBranchModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        public List<SelectListItem> Categories { get; set; }



        [BindProperty]
        public DateTime EntryDate { get; set; }

        [BindProperty]
        public string PreparedBy { get; set; }

        [BindProperty]
        public List<BranchStockItem> StockItems { get; set; }

        [BindProperty]
        public IFormFile Upload { get; set; }

        public List<string> MappingLog { get; set; } = new();


        public BranchStockBranchModel(IConfiguration configuration, ILogger<BranchStockBranchModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            Categories = new List<SelectListItem>();
            StockItems = new List<BranchStockItem>();
        }

        private Guid GetCompanyId()
        {
            var tenant = _tenantAccessor.Current;
            return tenant?.CompanyId ?? Guid.Empty;
        }

        private Guid GetTenantId()
        {
             var tenant = _tenantAccessor.Current;
             return tenant?.Id ?? Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            CanAdd = true;
            await LoadCategoriesAsync();
            return Page();
        }

        private async Task LoadCategoriesAsync()
        {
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
                _logger.LogError(ex, "Error loading categories.");
            }
        }

        // LoadNextEntryNoAsync removed

        public async Task<JsonResult> OnGetItemsAsync(int categoryId, string term)
        {
            var items = new List<BranchStockItem>();
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId == Guid.Empty)
                return new JsonResult(items);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder(@"
            SELECT 
                c.""category"", 
                i.""itemname"", 
                i.""itemid"", 
                i.""categoryid"", 
                '0' AS Code, 
                COALESCE(CAST(NULLIF(s.quantity, '') AS NUMERIC), 0) AS Stock,
                COALESCE(i.uom, 'Nos') AS Unit
            FROM public.tblitems i
            JOIN public.tblcategory c 
                ON i.""categoryid"" = c.""categoryid""
            LEFT JOIN public.tblstock s 
                ON i.""itemid"" = s.itemid AND s.""TenantId"" = @TenantId
            WHERE i.""CompanyId"" = @CompanyId
        ");

                if (categoryId > 0)
                {
                    sqlBuilder.Append(@" AND i.""categoryid"" = @CategoryId");
                }
                if (!string.IsNullOrEmpty(term))
                {
                     sqlBuilder.Append(@" AND (LOWER(i.""itemname"") LIKE @Term OR LOWER(c.""category"") LIKE @Term)");
                }

                sqlBuilder.Append(@" ORDER BY c.""category"", i.""itemname"";");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);

                if (categoryId > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId);
                if (!string.IsNullOrEmpty(term)) cmd.Parameters.AddWithValue("@Term", $"%{term.ToLower()}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new BranchStockItem
                    {
                        CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                        ItemId = reader.GetInt32(reader.GetOrdinal("itemid")),
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        Item = reader.GetString(reader.GetOrdinal("itemname")),
                        Code = reader.GetString(reader.GetOrdinal("Code")),
                        Stock = reader.GetDecimal(reader.GetOrdinal("Stock")),
                        Unit = reader.GetString(reader.GetOrdinal("Unit"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading items.");
            }

            return new JsonResult(items);
        }

        public async Task<JsonResult> OnPostSubmitBranchStockAsync()
        {
            if (StockItems == null || !StockItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items to save." });
            }

            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId == Guid.Empty || tenantId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Invalid Session/Tenant." });
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                // SQL Helpers for Manual Upsert
                const string checkStockSql = @"SELECT stockid FROM public.tblstock WHERE itemid = @ItemId AND ""TenantId"" = @TenantId"; 
                // Note: removed CompanyId from check to be safe or keep it? GoodsReceived uses both.
                // Let's use checkStockSql from GoodsReceivedEntry reference:
                // SELECT stockid FROM public.tblstock WHERE itemid = @ItemId AND "TenantId" = @TenantId AND "CompanyId" = @CompanyId
                
                const string updateStockSql = @"UPDATE public.tblstock 
                                                SET quantity = CAST( (CAST(COALESCE(NULLIF(quantity, ''), '0') AS NUMERIC) + @Qty) AS VARCHAR) 
                                                WHERE itemid = @ItemId AND ""TenantId"" = @TenantId";
                                                
                const string insertStockSql = @"INSERT INTO public.tblstock (itemid, categoryid, quantity, ""TenantId"", ""CompanyId"") 
                                                VALUES (@ItemId, (SELECT categoryid FROM public.tblitems WHERE itemid = @ItemId LIMIT 1), CAST(@Qty AS VARCHAR), @TenantId, @CompanyId);";

                foreach (var item in StockItems)
                {
                    if (item.Qty > 0)
                    {
                        bool exists = false;
                        await using (var checkCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                        {
                            checkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            checkCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            //checkCmd.Parameters.AddWithValue("@CompanyId", companyId); // If table has CompanyId
                             await using (var reader = await checkCmd.ExecuteReaderAsync())
                            {
                                if (await reader.ReadAsync()) exists = true;
                            }
                        }

                        if (exists)
                        {
                            await using (var updateCmd = new NpgsqlCommand(updateStockSql, con, transaction))
                            {
                                updateCmd.Parameters.AddWithValue("@Qty", item.Qty);
                                updateCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                updateCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                await updateCmd.ExecuteNonQueryAsync();
                            }
                        }
                        else
                        {
                            await using (var insertCmd = new NpgsqlCommand(insertStockSql, con, transaction))
                            {
                                insertCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                insertCmd.Parameters.AddWithValue("@Qty", item.Qty);
                                insertCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                await insertCmd.ExecuteNonQueryAsync();
                            }
                        }
                    }
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, message = "Stock Updated Successfully!" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error updating branch stock.");
                return new JsonResult(new { success = false, message = "An error occurred." });
            }
        }

        public async Task<IActionResult> OnPostBulkUploadAsync()
        {
            if (Upload == null || Upload.Length == 0)
            {
                TempData["Message"] = "Error: Please select an Excel file.";
                return RedirectToPage();
            }

            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            Guid companyId = GetCompanyId();
            Guid tenantId = GetTenantId();

            if (companyId == Guid.Empty || tenantId == Guid.Empty)
            {
                TempData["Message"] = "Error: Invalid session or tenant.";
                return RedirectToPage();
            }

            try
            {
                using var stream = Upload.OpenReadStream();
                using var reader = ExcelReaderFactory.CreateReader(stream);
                var result = reader.AsDataSet(new ExcelDataSetConfiguration()
                {
                    ConfigureDataTable = (_) => new ExcelDataTableConfiguration() { UseHeaderRow = true }
                });

                if (result.Tables.Count == 0)
                {
                    TempData["Message"] = "Error: No data found in Excel.";
                    return RedirectToPage();
                }

                var dataTable = result.Tables[0];
                int successCount = 0;
                int errorCount = 0;

                MappingLog ??= new List<string>();
                var cols = dataTable.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToList();
                MappingLog.Add($"DEBUG: Excel Columns Detected: {string.Join(", ", cols)}");

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Load items & categories for fast in-memory lookup
                var items = new Dictionary<string, (int ItemId, int CategoryId)>(StringComparer.OrdinalIgnoreCase);
                await using (var cmd = new NpgsqlCommand(@"
                    SELECT i.itemid, i.categoryid, c.category, i.itemname 
                    FROM tblitems i 
                    JOIN tblcategory c ON i.categoryid = c.categoryid 
                    WHERE i.""CompanyId"" = @cid", con))
                {
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    await using var dr = await cmd.ExecuteReaderAsync();
                    while (await dr.ReadAsync())
                    {
                        var itemId = dr.GetInt32(0);
                        var categoryId = dr.GetInt32(1);
                        var catName = dr.GetString(2).Trim();
                        var itemName = dr.GetString(3).Trim();
                        var key = $"{catName}|{itemName}";
                        items[key] = (itemId, categoryId);
                    }
                }

                const string checkStockSql = @"SELECT stockid FROM public.tblstock WHERE itemid = @ItemId AND ""TenantId"" = @TenantId";
                const string updateStockSql = @"UPDATE public.tblstock 
                                                SET quantity = CAST( (CAST(COALESCE(NULLIF(quantity, ''), '0') AS NUMERIC) + @Qty) AS VARCHAR) 
                                                WHERE itemid = @ItemId AND ""TenantId"" = @TenantId";
                const string insertStockSql = @"INSERT INTO public.tblstock (itemid, categoryid, quantity, ""TenantId"", ""CompanyId"") 
                                                VALUES (@ItemId, (SELECT categoryid FROM public.tblitems WHERE itemid = @ItemId LIMIT 1), CAST(@Qty AS VARCHAR), @TenantId, @CompanyId);";

                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                    foreach (DataRow row in dataTable.Rows)
                    {
                        try
                        {
                            if (row.ItemArray.All(x => x == null || x == DBNull.Value || string.IsNullOrWhiteSpace(x.ToString())))
                                continue;

                            string catName = GetExcelValue(row, "Category")?.Trim();
                            string itemName = GetExcelValue(row, "Item Name")?.Trim();
                            string qtyStr = GetExcelValue(row, "Qty") ?? GetExcelValue(row, "Quantity");

                            if (string.IsNullOrWhiteSpace(catName)) { MappingLog.Add("[ERROR] Row skipped: Category name is empty."); errorCount++; continue; }
                            if (string.IsNullOrWhiteSpace(itemName)) { MappingLog.Add("[ERROR] Row skipped: Item Name is empty."); errorCount++; continue; }

                            var lookupKey = $"{catName}|{itemName}";
                            if (!items.TryGetValue(lookupKey, out var itemInfo))
                            {
                                MappingLog.Add($"[SKIP] Item '{itemName}' under category '{catName}' not found in Item Master.");
                                errorCount++;
                                continue;
                            }

                            decimal qty = ParseDecimal(qtyStr);
                            if (qty <= 0)
                            {
                                MappingLog.Add($"[SKIP] Invalid quantity '{qtyStr}' for item '{itemName}'. Quantity must be greater than zero.");
                                errorCount++;
                                continue;
                            }

                            // Perform Upsert
                            bool exists = false;
                            await using (var checkCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                            {
                                checkCmd.Parameters.AddWithValue("@ItemId", itemInfo.ItemId);
                                checkCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                await using (var readerCheck = await checkCmd.ExecuteReaderAsync())
                                {
                                    if (await readerCheck.ReadAsync()) exists = true;
                                }
                            }

                            if (exists)
                            {
                                await using (var updateCmd = new NpgsqlCommand(updateStockSql, con, transaction))
                                {
                                    updateCmd.Parameters.AddWithValue("@Qty", qty);
                                    updateCmd.Parameters.AddWithValue("@ItemId", itemInfo.ItemId);
                                    updateCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                    await updateCmd.ExecuteNonQueryAsync();
                                }
                                MappingLog.Add($"[UPDATE] {catName} - {itemName}: Added {qty} to stock.");
                            }
                            else
                            {
                                await using (var insertCmd = new NpgsqlCommand(insertStockSql, con, transaction))
                                {
                                    insertCmd.Parameters.AddWithValue("@ItemId", itemInfo.ItemId);
                                    insertCmd.Parameters.AddWithValue("@Qty", qty);
                                    insertCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                    insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                    await insertCmd.ExecuteNonQueryAsync();
                                }
                                MappingLog.Add($"[INSERT] {catName} - {itemName}: Created stock with quantity {qty}.");
                            }

                            successCount++;
                        }
                        catch (Exception ex)
                        {
                            MappingLog.Add($"[ERROR] Row processing failed: {ex.Message}");
                            errorCount++;
                        }
                    }

                    await transaction.CommitAsync();
                    TempData["Message"] = $"Bulk Stock Upload Completed. Success: {successCount}, Errors: {errorCount}";
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Bulk Stock Upload Error");
                TempData["Message"] = "Error processing upload: " + ex.Message;
            }

            await LoadCategoriesAsync();
            return Page();
        }

        private string GetExcelValue(DataRow row, string colName)
        {
            var col = row.Table.Columns.Cast<DataColumn>().FirstOrDefault(c => c.ColumnName.Equals(colName, StringComparison.OrdinalIgnoreCase));
            return col != null ? row[col]?.ToString() : null;
        }

        private decimal ParseDecimal(string val)
        {
            if (string.IsNullOrEmpty(val) || val.Equals("nil", StringComparison.OrdinalIgnoreCase) || val.Contains("#VALUE!")) return 0;
            if (decimal.TryParse(val, out decimal d)) return d;
            return 0;
        }
    }
}
