using Microsoft.AspNetCore.Http;
using System.IO;
using System.Data;
using ExcelDataReader;
using System.Threading.Tasks;
using System.Text;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System.Collections.Generic;
using BigBakeryERP.Models;
using System;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace
using Microsoft.AspNetCore.Mvc.Rendering;


namespace BigBakeryERP.Pages
{
    // A simple class to hold category data from the Excel
    public class CategoryUpload
    {
        public int CategoryId { get; set; }
        public string CategoryName { get; set; }
    }

    public class ExcelItemUploadRow
    {
        public string CategoryName { get; set; }
        public string ItemName { get; set; }
        public decimal Rate { get; set; }
        public decimal TaxRate { get; set; }
        public decimal MRPPrice { get; set; }
        public string Uom { get; set; }
        public string FoodType { get; set; }
        public bool IsAddon { get; set; }
    }

    [Authorize] // Ensure user is logged in
    public class ItemListModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ItemListModel> _logger;
        private readonly RedisCacheService _redisCache;
        private readonly IPermissionService _permissionService; // Injected service

        public ItemListModel(IConfiguration configuration, ILogger<ItemListModel> logger, RedisCacheService redisCache, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _redisCache = redisCache;
            _permissionService = permissionService;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        // --- PROPERTY FOR THE LIST (from OnGet) ---
        public List<ItemData> ItemList { get; set; } = new List<ItemData>();
        public List<SelectListItem> Categories { get; set; } = new List<SelectListItem>();

        // --- PROPERTY FOR THE UPLOAD (from OnPost) ---
        [BindProperty]
        public IFormFile ExcelUploadFile { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        // --- THIS IS YOUR OnGet TO SHOW THE LIST ---
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/ItemList_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                TempData["ErrorMessage"] = "CompanyId not found for user.";
                return Page();
            }

            try
            {
                // Load Categories list
                string catCacheKey = $"Categories_List_{companyId}";
                var cachedCategories = await _redisCache.GetAsync<List<SelectListItem>>(catCacheKey);
                if (cachedCategories != null)
                {
                    Categories = cachedCategories;
                }
                else
                {
                    using (var con = new NpgsqlConnection(_conn))
                    {
                        con.Open();
                        string catQuery = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY ""category""";
                        using (var cmd = new NpgsqlCommand(catQuery, con))
                        {
                            cmd.Parameters.AddWithValue("@CompanyId", companyId);
                            using (var reader = cmd.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    Categories.Add(new SelectListItem
                                    {
                                        Value = reader["categoryid"].ToString(),
                                        Text = reader["category"].ToString()
                                    });
                                }
                            }
                        }
                    }
                    await _redisCache.SetAsync(catCacheKey, Categories, TimeSpan.FromHours(1));
                }

                string cacheKey = $"Items_Full_{companyId}";
                var cachedItems = await _redisCache.GetAsync<List<ItemData>>(cacheKey);

                if (cachedItems != null)
                {
                    ItemList = cachedItems;
                }
                else
                {
                    using (var con = new NpgsqlConnection(_conn))
                    {
                        con.Open();
                        try {
                            using (var ddlCmd = new NpgsqlCommand(@"ALTER TABLE tblitems ADD COLUMN IF NOT EXISTS isactive BOOLEAN DEFAULT true;", con))
                            {
                                ddlCmd.ExecuteNonQuery();
                            }
                        } catch { }

                        string query = @"SELECT ""itemid"", ""itemname"", ""printitemname"", ""mrpprice"", ""barcode"", ""hsncode"", ""categoryid"", ""mrpprice2"", COALESCE(""isactive"", true) AS ""isactive"" 
                                         FROM public.tblitems 
                                         WHERE ""CompanyId"" = @CompanyId 
                                         ORDER BY ""itemname""";

                        using (var cmd = new NpgsqlCommand(query, con))
                        {
                            cmd.Parameters.AddWithValue("@CompanyId", companyId);
                            using (var reader = cmd.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    var item = new ItemData
                                    {
                                        ItemId = Convert.ToInt32(reader["itemid"]),
                                        ItemName = reader["itemname"].ToString(),
                                        PrintItemName = reader["printitemname"] == DBNull.Value ? "" : reader["printitemname"].ToString(),
                                        MRPPrice = Convert.ToDecimal(reader["mrpprice"]),
                                        MRPPrice2 = reader.GetColumnSchema().Any(c => c.ColumnName == "mrpprice2") && reader["mrpprice2"] != DBNull.Value ? Convert.ToDecimal(reader["mrpprice2"]) : 0,
                                        BarCode = reader["barcode"] == DBNull.Value ? "" : reader["barcode"].ToString(),
                                        HSNCode = reader["hsncode"] == DBNull.Value ? "" : reader["hsncode"].ToString(),
                                        CategoryId = reader["categoryid"] == DBNull.Value ? 0 : Convert.ToInt32(reader["categoryid"]),
                                        IsActive = reader.GetColumnSchema().Any(c => c.ColumnName == "isactive") && reader["isactive"] != DBNull.Value ? Convert.ToBoolean(reader["isactive"]) : true
                                    };
                                    ItemList.Add(item);
                                }
                            }
                        }
                    }
                    await _redisCache.SetAsync(cacheKey, ItemList, TimeSpan.FromHours(1));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching item list");
                TempData["ErrorMessage"] = "Error fetching data: " + ex.Message;
            }

            return Page();
        }

        // --- THIS IS THE HANDLER FOR THE EXCEL UPLOAD FORM ---
        // 'asp-page-handler="UploadExcel"' calls this 'OnPostUploadExcelAsync' method
        public async Task<IActionResult> OnPostUploadExcelAsync()
        {
            // Check Add Permission (since uploading is adding items)
            if (!await _permissionService.CanAddAsync(User, "/ItemList_Master"))
            {
                TempData["ExcelUploadError"] = "You do not have permission to upload items.";
                return RedirectToPage();
            }

            if (ExcelUploadFile == null || ExcelUploadFile.Length == 0)
            {
                TempData["ExcelUploadError"] = "Please select a file to upload.";
                return RedirectToPage(); // Use RedirectToPage to refresh
            }

            var itemsToInsert = new List<ExcelItemUploadRow>();
            var rowErrors = new List<string>();
            int rowIndex = 2;

            try
            {
                using (var stream = ExcelUploadFile.OpenReadStream())
                {
                    using (var reader = ExcelReaderFactory.CreateReader(stream))
                    {
                        var result = reader.AsDataSet(new ExcelDataSetConfiguration()
                        {
                            ConfigureDataTable = (_) => new ExcelDataTableConfiguration() { UseHeaderRow = true }
                        });

                        var dataTable = result.Tables[0];
                        if (dataTable == null)
                        {
                            TempData["ExcelUploadError"] = "The Excel file is empty or invalid.";
                            return RedirectToPage();
                        }

                        // Robust Column Detection (Trim + Case Insensitive)
                        string GetCol(string name) => dataTable.Columns.Cast<DataColumn>()
                                                        .FirstOrDefault(c => c.ColumnName.Trim().Equals(name, StringComparison.OrdinalIgnoreCase))?.ColumnName;

                        string colCategory = GetCol("Category") ?? GetCol("CategoryName") ?? GetCol("Group");
                        string colItemName = GetCol("ItemName") ?? GetCol("Item Name") ?? GetCol("Item");
                        string colRate = GetCol("Rate") ?? GetCol("Price");
                        string colTax = GetCol("Tax%") ?? GetCol("Tax %") ?? GetCol("TaxRate") ?? GetCol("Tax Rate") ?? GetCol("Tax");
                        string colMRP = GetCol("MRP") ?? GetCol("MRPPrice") ?? GetCol("MRP Price");
                        string colUom = GetCol("Uom") ?? GetCol("UOM") ?? GetCol("Unit");
                        string colFoodType = GetCol("FoodType") ?? GetCol("Food Type");
                        string colIsAddon = GetCol("IsAddon") ?? GetCol("Is Addon");

                        // Validate that required columns exist in the sheet
                        if (colCategory == null || colItemName == null || colRate == null || colTax == null || colMRP == null)
                        {
                            var foundCols = string.Join(", ", dataTable.Columns.Cast<DataColumn>().Select(c => c.ColumnName));
                            TempData["ExcelUploadError"] = $"Invalid template. Missing required columns. Found: {foundCols}";
                            return RedirectToPage();
                        }

                        foreach (DataRow row in dataTable.Rows)
                        {
                            try
                            {
                                string catName = row[colCategory]?.ToString()?.Trim();
                                string itemName = row[colItemName]?.ToString()?.Trim();
                                if (string.IsNullOrWhiteSpace(itemName) || string.IsNullOrWhiteSpace(catName))
                                {
                                    continue;
                                }

                                decimal rate = 0;
                                if (colRate != null && row[colRate] != DBNull.Value)
                                {
                                    decimal.TryParse(row[colRate].ToString(), out rate);
                                }

                                decimal taxRate = 0;
                                if (colTax != null && row[colTax] != DBNull.Value)
                                {
                                    decimal.TryParse(row[colTax].ToString(), out taxRate);
                                }

                                decimal mrp = 0;
                                if (colMRP != null && row[colMRP] != DBNull.Value)
                                {
                                    decimal.TryParse(row[colMRP].ToString(), out mrp);
                                }

                                string uom = colUom != null ? row[colUom]?.ToString()?.Trim() ?? "NOS" : "NOS";
                                if (string.IsNullOrWhiteSpace(uom)) uom = "NOS";

                                string foodType = colFoodType != null ? row[colFoodType]?.ToString()?.Trim() ?? "VEG" : "VEG";
                                if (string.IsNullOrWhiteSpace(foodType)) foodType = "VEG";

                                bool isAddon = false;
                                if (colIsAddon != null && row[colIsAddon] != DBNull.Value)
                                {
                                    var val = row[colIsAddon].ToString().Trim().ToUpper();
                                    if (val == "Y" || val == "TRUE" || val == "YES") isAddon = true;
                                }

                                var newItem = new ExcelItemUploadRow
                                {
                                    CategoryName = catName,
                                    ItemName = itemName,
                                    Rate = rate,
                                    TaxRate = taxRate,
                                    MRPPrice = mrp,
                                    Uom = uom,
                                    FoodType = foodType,
                                    IsAddon = isAddon
                                };
                                itemsToInsert.Add(newItem);
                                rowIndex++;
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Failed to parse row {RowIndex}", rowIndex);
                                rowErrors.Add($"Error at Excel row {rowIndex}: {ex.Message}");
                                rowIndex++;
                            }
                        }
                    }
                }

                if (rowErrors.Any())
                {
                    TempData["ExcelUploadError"] = "File has errors. No items were imported. <br/>" + string.Join("<br/>", rowErrors);
                    return RedirectToPage();
                }

                if (itemsToInsert.Count == 0)
                {
                    TempData["ExcelUploadError"] = "The Excel file was empty or no valid rows were found.";
                    return RedirectToPage();
                }

                int itemSuccessCount = 0;
                int categorySuccessCount = 0;
                var uniqueCategoriesCreated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    using (var trans = con.BeginTransaction())
                    {
                        try
                        {
                            Guid companyId = GetCompanyId();

                            // Set up query templates
                            string itemSql = @"INSERT INTO public.tblitems (
                                                 ""CompanyId"", itemname, categoryid, rate, taxrate, mrpprice, itemcreatedate, uom, foodtype, isaddon, printitemname, itemtype, serialno, isdisplayonline, isopenraterequired, qtytype, maintenancestock, isnegativestockallowed, iskotrequired, iscookinginstructionrequired, isbarcoderequired, mrpprice2, rate2
                                                ) 
                                                VALUES (
                                                  @CompanyId, @ItemName, @CategoryId, @Rate, @TaxRate, @MRPPrice, @ItemCreateDate, @Uom, @FoodType, @IsAddon, @PrintItemName, @ItemType, @SerialNo, true, false, 'Integer', true, false, true, false, false, 0, 0
                                                )";

                            string sqlUpdate = @"UPDATE public.tblitems SET 
                                                 categoryid = @CategoryId,
                                                 mrpprice = @MRPPrice,
                                                 rate = @Rate,
                                                 taxrate = @TaxRate,
                                                 uom = @Uom,
                                                 foodtype = @FoodType,
                                                 isaddon = @IsAddon
                                                 WHERE itemid = @ItemId";

                            foreach (var item in itemsToInsert)
                            {
                                int catId = await GetOrCreateCategory(item.CategoryName, companyId, con, trans);
                                if (!uniqueCategoriesCreated.Contains(item.CategoryName))
                                {
                                    uniqueCategoriesCreated.Add(item.CategoryName);
                                    categorySuccessCount++;
                                }

                                int uomId = await GetOrCreateGlobalUOMAndGetId(item.Uom, companyId, con, trans);
                                string uomValToInsert = uomId > 0 ? uomId.ToString() : item.Uom;

                                int existingItemId = 0;
                                using (var cmdCheck = new NpgsqlCommand(@"SELECT itemid FROM public.tblitems WHERE LOWER(itemname) = LOWER(@ItemName) AND ""CompanyId"" = @CompanyId", con, trans))
                                {
                                    cmdCheck.Parameters.AddWithValue("@ItemName", item.ItemName);
                                    cmdCheck.Parameters.AddWithValue("@CompanyId", companyId);
                                    var existingVal = await cmdCheck.ExecuteScalarAsync();
                                    if (existingVal != null) existingItemId = Convert.ToInt32(existingVal);
                                }

                                if (existingItemId > 0)
                                {
                                    using (var cmdUp = new NpgsqlCommand(sqlUpdate, con, trans))
                                    {
                                        cmdUp.Parameters.AddWithValue("@ItemId", existingItemId);
                                        cmdUp.Parameters.AddWithValue("@CategoryId", catId);
                                        cmdUp.Parameters.AddWithValue("@MRPPrice", item.MRPPrice);
                                        cmdUp.Parameters.AddWithValue("@Rate", item.Rate);
                                        cmdUp.Parameters.AddWithValue("@TaxRate", item.TaxRate);
                                        cmdUp.Parameters.AddWithValue("@Uom", uomValToInsert);
                                        cmdUp.Parameters.AddWithValue("@FoodType", item.FoodType);
                                        cmdUp.Parameters.AddWithValue("@IsAddon", item.IsAddon);
                                        await cmdUp.ExecuteNonQueryAsync();
                                    }
                                }
                                else
                                {
                                    using (var cmd = new NpgsqlCommand(itemSql, con, trans))
                                    {
                                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                                        cmd.Parameters.AddWithValue("@ItemName", item.ItemName);
                                        cmd.Parameters.AddWithValue("@CategoryId", catId);
                                        cmd.Parameters.AddWithValue("@Rate", item.Rate);
                                        cmd.Parameters.AddWithValue("@TaxRate", item.TaxRate);
                                        cmd.Parameters.AddWithValue("@MRPPrice", item.MRPPrice);
                                        cmd.Parameters.AddWithValue("@ItemCreateDate", DateTime.Now);
                                        cmd.Parameters.AddWithValue("@Uom", uomValToInsert);
                                        cmd.Parameters.AddWithValue("@FoodType", item.FoodType);
                                        cmd.Parameters.AddWithValue("@IsAddon", item.IsAddon);
                                        cmd.Parameters.AddWithValue("@PrintItemName", item.ItemName);
                                        cmd.Parameters.AddWithValue("@ItemType", "Product");
                                        cmd.Parameters.AddWithValue("@SerialNo", "0");
                                        await cmd.ExecuteNonQueryAsync();
                                    }
                                }
                                itemSuccessCount++;
                            }

                            await trans.CommitAsync();

                            await _redisCache.RemoveAsync($"Items_Full_{companyId}");
                            await _redisCache.RemoveAsync($"Categories_Full_{companyId}");
                            await _redisCache.RemoveAsync($"Categories_List_{companyId}");
                        }
                        catch (Exception dbEx)
                        {
                            await trans.RollbackAsync();
                            _logger.LogError(dbEx, "Database error during bulk insert. Transaction rolled back.");
                            TempData["ExcelUploadError"] = $"Database error: {dbEx.Message}. No items or categories were imported.";
                            return RedirectToPage();
                        }
                    }
                }
                TempData["ExcelUploadMessage"] = $"{itemSuccessCount} items were successfully inserted/updated. {categorySuccessCount} unique categories processed.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostAsync");
                TempData["ExcelUploadError"] = $"An error occurred: {ex.Message}";
            }

            // --- IMPORTANT: Use RedirectToPage ---
            // This forces the OnGet() method to run again,
            // which refreshes your item list table with the new data.
            return RedirectToPage();
        }

        public IActionResult OnGetDownloadTemplate()
        {
            using (var workbook = new ClosedXML.Excel.XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Item Master Template");
                var headers = new[] { "Category", "ItemName", "Rate", "Tax%", "MRP", "Uom", "FoodType", "IsAddon" };

                for (int i = 0; i < headers.Length; i++)
                {
                    worksheet.Cell(1, i + 1).Value = headers[i];
                    worksheet.Cell(1, i + 1).Style.Font.Bold = true;
                    worksheet.Cell(1, i + 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGray;
                }

                // Add a sample row so the user knows what to fill
                worksheet.Cell(2, 1).Value = "Bakery";
                worksheet.Cell(2, 2).Value = "Choco Truffle Cake";
                worksheet.Cell(2, 3).Value = 400.00;
                worksheet.Cell(2, 4).Value = 5;
                worksheet.Cell(2, 5).Value = 420.00;
                worksheet.Cell(2, 6).Value = "NOS";
                worksheet.Cell(2, 7).Value = "VEG";
                worksheet.Cell(2, 8).Value = "N";

                worksheet.Columns().AdjustToContents();

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "ItemMasterTemplate.xlsx");
                }
            }
        }

        private async Task<int> GetOrCreateCategory(string categoryName, Guid companyId, NpgsqlConnection con, NpgsqlTransaction trans)
        {
            using (var cmdCheck = new NpgsqlCommand(@"SELECT ""categoryid"" FROM tblcategory WHERE LOWER(""category"") = LOWER(@name) AND ""CompanyId"" = @companyid", con, trans))
            {
                cmdCheck.Parameters.AddWithValue("name", categoryName.Trim());
                cmdCheck.Parameters.AddWithValue("companyid", companyId);
                var result = await cmdCheck.ExecuteScalarAsync();
                if (result != null) return Convert.ToInt32(result);
            }

            using (var cmdInsert = new NpgsqlCommand(@"INSERT INTO tblcategory (""CompanyId"", ""category"", ""PrintCategory"", ""CatType"", ""IsActive"") 
                                                       VALUES (@companyid, @name, @name, 'N', true) RETURNING ""categoryid""", con, trans))
            {
                cmdInsert.Parameters.AddWithValue("companyid", companyId);
                cmdInsert.Parameters.AddWithValue("name", categoryName.Trim());
                return Convert.ToInt32(await cmdInsert.ExecuteScalarAsync());
            }
        }

        private async Task<int> GetOrCreateGlobalUOMAndGetId(string uomName, Guid companyId, NpgsqlConnection con, NpgsqlTransaction trans)
        {
            if (string.IsNullOrWhiteSpace(uomName)) return 0;

            using (var cmdCheck = new NpgsqlCommand(@"SELECT ""UnitId"" FROM tbluom WHERE LOWER(""UomName"") = LOWER(@name)", con, trans))
            {
                cmdCheck.Parameters.AddWithValue("name", uomName.Trim());
                var result = await cmdCheck.ExecuteScalarAsync();
                if (result != null) return Convert.ToInt32(result);
            }

            using (var cmdInsert = new NpgsqlCommand(@"INSERT INTO tbluom (""CompanyId"", ""UomName"", ""IsActive"") 
                                                       VALUES (@companyid, @name, true) RETURNING ""UnitId""", con, trans))
            {
                cmdInsert.Parameters.AddWithValue("companyid", companyId);
                cmdInsert.Parameters.AddWithValue("name", uomName.Trim());
                var newId = await cmdInsert.ExecuteScalarAsync();
                return newId != null ? Convert.ToInt32(newId) : 0;
            }
        }

        public async Task<IActionResult> OnGetDownloadAvailableItemsAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            using (var workbook = new ClosedXML.Excel.XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Available Items");
                var headers = new[] { "CategoryId", "Category", "ItemName", "Rate", "Tax", "MRP", "MRP2" };

                for (int i = 0; i < headers.Length; i++)
                {
                    worksheet.Cell(1, i + 1).Value = headers[i];
                    worksheet.Cell(1, i + 1).Style.Font.Bold = true;
                    worksheet.Cell(1, i + 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGray;
                }

                int row = 2;
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    string query = @"SELECT COALESCE(i.categoryid, 0) as categoryid,
                                            COALESCE(c.category, '') as category, 
                                            i.itemname, 
                                            COALESCE(i.rate, 0) as rate, 
                                            COALESCE(i.taxrate, 0) as taxrate, 
                                            COALESCE(i.mrpprice, 0) as mrpprice, 
                                            COALESCE(i.mrpprice2, 0) as mrpprice2
                                     FROM public.tblitems i
                                     LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid AND i.""CompanyId"" = c.""CompanyId""
                                     WHERE i.""CompanyId"" = @CompanyId
                                     ORDER BY i.itemname";
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                worksheet.Cell(row, 1).Value = reader.GetInt32(0);
                                worksheet.Cell(row, 2).Value = reader.GetString(1);
                                worksheet.Cell(row, 3).Value = reader.GetString(2);
                                worksheet.Cell(row, 4).Value = reader.GetDecimal(3);
                                worksheet.Cell(row, 5).Value = reader.GetDecimal(4);
                                worksheet.Cell(row, 6).Value = reader.GetDecimal(5);
                                worksheet.Cell(row, 7).Value = reader.GetDecimal(6);
                                row++;
                            }
                        }
                    }
                }

                worksheet.Columns().AdjustToContents();

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "AvailableItems_MRP2_Template.xlsx");
                }
            }
        }
    }
}