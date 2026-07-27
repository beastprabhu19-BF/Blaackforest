using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using System.IO;
using ClosedXML.Excel;
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class SupplierItemsMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;

        public SupplierItemsMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<Supplier> SupplierList { get; set; } = new List<Supplier>();
        
        [BindProperty]
        public int SelectedSupplierId { get; set; }

        [BindProperty]
        public IFormFile? ExcelUploadFile { get; set; }

        public class IngredientItem
        {
            public int IngredientId { get; set; }
            public string IngredientName { get; set; }
            public bool IsAssigned { get; set; }
            public decimal LastPurRate { get; set; }
        }

        public List<IngredientItem> IngredientList { get; set; } = new List<IngredientItem>();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            return companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid id) ? id : Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/SupplierItems_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            LoadSuppliers();
            return Page();
        }

        private void LoadSuppliers()
        {
            SupplierList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            // Load suppliers (ContactTypeId = 2)
            string query = @"SELECT contactid, companyname 
                             FROM tblcontactmaster 
                             WHERE ""CompanyId"" = @CompanyId AND contacttypeid = 2 
                             ORDER BY companyname";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                SupplierList.Add(new Supplier
                {
                    ContactId = reader.GetInt32(0),
                    CompanyName = reader.GetString(1)
                });
            }
        }

        // AJAX: Load all ingredients, marking those already mapped to this supplier
        public async Task<IActionResult> OnGetIngredientsAsync(int supplierId)
        {
            var ingredients = new List<IngredientItem>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Left-join tblingridentsupplier to check if this ingredient is already mapped to this supplier
                string query = @"
                    SELECT i.""IngridID"", i.""IngredientName"",
                           COALESCE(m.""LastPurRate"", 0) AS LastPurRate,
                           CASE WHEN m.""IngredientId"" IS NOT NULL THEN true ELSE false END AS IsAssigned
                    FROM public.tblingridents i
                    LEFT JOIN public.tblingridentsupplier m
                        ON i.""IngridID"" = m.""IngredientId""
                        AND m.""SupplierId"" = @SupplierId
                        AND m.""CompanyId"" = @CompanyId
                    WHERE i.""CompanyId"" = @CompanyId
                      AND i.""IsAllow"" = 'Y'
                    ORDER BY CASE WHEN m.""IngredientId"" IS NOT NULL THEN 0 ELSE 1 END, i.""IngredientName""";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
                cmd.Parameters.AddWithValue("@SupplierId", supplierId);

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ingredients.Add(new IngredientItem
                    {
                        IngredientId   = reader.GetInt32(0),
                        IngredientName = reader.GetString(1),
                        LastPurRate    = reader.GetDecimal(2),
                        IsAssigned     = reader.GetBoolean(3)
                    });
                }
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }

            return new JsonResult(ingredients);
        }

        // POST: Save mapping — delete old rows for this supplier then insert checked ones
        public async Task<IActionResult> OnPostUpdateSupplierIngredientsAsync([FromBody] SupplierIngredientsUpdateModel data)
        {
            if (data == null || data.SupplierId <= 0)
                return new JsonResult(new { success = false, message = "Invalid data." });

            if (!await _permissionService.CanEditAsync(User, "/SupplierItems_Master"))
                return new JsonResult(new { success = false, message = "Permission denied." });

            try
            {
                var companyId = GetCompanyId();

                // Fetch supplier name once
                string supplierName = "";
                using (var conName = new NpgsqlConnection(_conn))
                {
                    await conName.OpenAsync();
                    const string nameSql = @"SELECT companyname FROM tblcontactmaster WHERE contactid = @SupplierId AND ""CompanyId"" = @CompanyId";
                    using var nameCmd = new NpgsqlCommand(nameSql, conName);
                    nameCmd.Parameters.AddWithValue("@SupplierId", data.SupplierId);
                    nameCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var nameResult = await nameCmd.ExecuteScalarAsync();
                    supplierName = nameResult?.ToString() ?? "";
                }

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                using var transaction = await con.BeginTransactionAsync();

                try
                {
                    // 1. Delete existing mappings for this supplier only
                    const string deleteSql = @"
                        DELETE FROM public.tblingridentsupplier
                        WHERE ""SupplierId"" = @SupplierId AND ""CompanyId"" = @CompanyId";

                    using (var delCmd = new NpgsqlCommand(deleteSql, con, transaction))
                    {
                        delCmd.Parameters.AddWithValue("@SupplierId", data.SupplierId);
                        delCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await delCmd.ExecuteNonQueryAsync();
                    }

                    // 2. Insert checked items into tblingridentsupplier
                    if (data.Items != null && data.Items.Count > 0)
                    {
                        // Fetch ingredient names in bulk
                        var ingIds = data.Items.ConvertAll(x => x.IngredientId);
                        var ingNames = new Dictionary<int, string>();

                        const string ingNameSql = @"SELECT ""IngridID"", ""IngredientName"" FROM public.tblingridents WHERE ""IngridID"" = ANY(@Ids)";
                        using (var ingCmd = new NpgsqlCommand(ingNameSql, con, transaction))
                        {
                            ingCmd.Parameters.AddWithValue("@Ids", ingIds.ToArray());
                            using var ingReader = await ingCmd.ExecuteReaderAsync();
                            while (await ingReader.ReadAsync())
                                ingNames[ingReader.GetInt32(0)] = ingReader.GetString(1);
                        }

                        const string insertSql = @"
                            INSERT INTO public.tblingridentsupplier
                                (""IngredientId"", ""SupplierId"", ""IngredientName"", ""SupplierName"", ""CompanyId"", ""LastPurRate"")
                            VALUES
                                (@IngredientId, @SupplierId, @IngredientName, @SupplierName, @CompanyId, @LastPurRate)";

                        foreach (var item in data.Items)
                        {
                            using var insCmd = new NpgsqlCommand(insertSql, con, transaction);
                            insCmd.Parameters.AddWithValue("@IngredientId",   item.IngredientId);
                            insCmd.Parameters.AddWithValue("@SupplierId",     data.SupplierId);
                            insCmd.Parameters.AddWithValue("@IngredientName", ingNames.GetValueOrDefault(item.IngredientId, ""));
                            insCmd.Parameters.AddWithValue("@SupplierName",   supplierName);
                            insCmd.Parameters.AddWithValue("@CompanyId",      companyId);
                            insCmd.Parameters.AddWithValue("@LastPurRate",    item.LastPurRate);
                            await insCmd.ExecuteNonQueryAsync();
                        }
                    }

                    await transaction.CommitAsync();
                    return new JsonResult(new { success = true, message = "Mapping saved successfully." });
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> OnGetDownloadTemplateAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/SupplierItems_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            try
            {
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("Mappings");

                // Headers
                worksheet.Cell(1, 1).Value = "Supplier Name";
                worksheet.Cell(1, 2).Value = "Ingredient Name";
                worksheet.Cell(1, 3).Value = "Last Purchase Rate";

                // Styling
                var headerRange = worksheet.Range("A1:C1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;

                // Add a sample row
                worksheet.Cell(2, 1).Value = "Abc Corporation";
                worksheet.Cell(2, 2).Value = "Maida";
                worksheet.Cell(2, 3).Value = 45.50;

                worksheet.Columns().AdjustToContents();

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                var content = stream.ToArray();

                return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "SupplierItemMappingTemplate.xlsx");
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Error generating template: " + ex.Message;
                return RedirectToPage();
            }
        }

        public async Task<IActionResult> OnPostUploadExcelAsync()
        {
            if (!await _permissionService.CanEditAsync(User, "/SupplierItems_Master"))
            {
                TempData["Error"] = "Access Denied: You do not have permission to map supplier items.";
                return RedirectToPage();
            }

            if (ExcelUploadFile == null || ExcelUploadFile.Length == 0)
            {
                TempData["Error"] = "Please select a valid Excel file to upload.";
                return RedirectToPage();
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                TempData["Error"] = "Could not identify Company ID.";
                return RedirectToPage();
            }

            try
            {
                using var stream = ExcelUploadFile.OpenReadStream();
                using var workbook = new XLWorkbook(stream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    TempData["Error"] = "The uploaded Excel file is empty.";
                    return RedirectToPage();
                }

                // Check header columns
                string[] expectedHeaders = new[] { "Supplier Name", "Ingredient Name", "Last Purchase Rate" };

                for (int col = 1; col <= expectedHeaders.Length; col++)
                {
                    string headerVal = worksheet.Cell(1, col).Value.ToString().Trim();
                    if (!string.Equals(headerVal, expectedHeaders[col - 1], StringComparison.OrdinalIgnoreCase))
                    {
                        TempData["Error"] = $"Invalid template format. Column {col} must be '{expectedHeaders[col - 1]}'. Got '{headerVal}'.";
                        return RedirectToPage();
                    }
                }

                // Caching active suppliers
                var supplierCache = new Dictionary<string, (int id, string name)>(StringComparer.OrdinalIgnoreCase);
                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    const string sqlSuppliers = @"
                        SELECT contactid, companyname 
                        FROM tblcontactmaster 
                        WHERE ""CompanyId"" = @CompanyId AND contacttypeid = 2 AND companyname IS NOT NULL AND companyname <> ''";
                    using var cmd = new NpgsqlCommand(sqlSuppliers, con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var id = reader.GetInt32(0);
                        var name = reader.GetString(1).Trim();
                        supplierCache[name] = (id, name);
                    }
                }

                // Caching active ingredients
                var ingredientCache = new Dictionary<string, (int id, string name)>(StringComparer.OrdinalIgnoreCase);
                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    const string sqlIngredients = @"
                        SELECT ""IngridID"", ""IngredientName"" 
                        FROM public.tblingridents 
                        WHERE ""CompanyId"" = @CompanyId AND ""IsAllow"" = 'Y' AND ""IngredientName"" IS NOT NULL AND ""IngredientName"" <> ''";
                    using var cmd = new NpgsqlCommand(sqlIngredients, con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var id = reader.GetInt32(0);
                        var name = reader.GetString(1).Trim();
                        ingredientCache[name] = (id, name);
                    }
                }

                int successCount = 0;
                var errors = new List<string>();
                int lastRow = worksheet.LastRowUsed().RowNumber();

                // Track duplicate rows in the sheet to prevent processing the same mapping multiple times in one upload
                var processedMappings = new HashSet<(int supplierId, int ingredientId)>();

                for (int r = 2; r <= lastRow; r++)
                {
                    var row = worksheet.Row(r);
                    string supName = row.Cell(1).Value.ToString().Trim();
                    string ingName = row.Cell(2).Value.ToString().Trim();
                    string rateStr = row.Cell(3).Value.ToString().Trim();

                    // Skip empty rows
                    if (string.IsNullOrEmpty(supName) && string.IsNullOrEmpty(ingName))
                    {
                        continue;
                    }

                    // Validation
                    if (string.IsNullOrEmpty(supName))
                    {
                        errors.Add($"Row {r}: Supplier Name is required.");
                        continue;
                    }

                    if (string.IsNullOrEmpty(ingName))
                    {
                        errors.Add($"Row {r}: Ingredient Name is required.");
                        continue;
                    }

                    if (!supplierCache.TryGetValue(supName, out var supplier))
                    {
                        errors.Add($"Row {r}: Supplier '{supName}' not found or inactive.");
                        continue;
                    }

                    if (!ingredientCache.TryGetValue(ingName, out var ingredient))
                    {
                        errors.Add($"Row {r}: Ingredient '{ingName}' not found or not active.");
                        continue;
                    }

                    decimal lastPurRate = 0;
                    if (!string.IsNullOrEmpty(rateStr) && !decimal.TryParse(rateStr, out lastPurRate))
                    {
                        errors.Add($"Row {r}: Invalid Last Purchase Rate '{rateStr}'.");
                        continue;
                    }

                    var mappingKey = (supplier.id, ingredient.id);
                    if (processedMappings.Contains(mappingKey))
                    {
                        errors.Add($"Row {r}: Duplicate mapping for Supplier '{supName}' and Ingredient '{ingName}' in Excel sheet.");
                        continue;
                    }
                    processedMappings.Add(mappingKey);

                    // Database Upsert
                    try
                    {
                        using var con = new NpgsqlConnection(_conn);
                        await con.OpenAsync();

                        // Check if mapping exists
                        bool exists = false;
                        const string checkSql = @"
                            SELECT COUNT(*) 
                            FROM public.tblingridentsupplier 
                            WHERE ""SupplierId"" = @SupplierId AND ""IngredientId"" = @IngredientId AND ""CompanyId"" = @CompanyId";
                        using (var checkCmd = new NpgsqlCommand(checkSql, con))
                        {
                            checkCmd.Parameters.AddWithValue("@SupplierId", supplier.id);
                            checkCmd.Parameters.AddWithValue("@IngredientId", ingredient.id);
                            checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            var count = Convert.ToInt32(await checkCmd.ExecuteScalarAsync());
                            exists = count > 0;
                        }

                        if (exists)
                        {
                            const string updateSql = @"
                                UPDATE public.tblingridentsupplier
                                SET ""LastPurRate"" = @LastPurRate,
                                    ""IngredientName"" = @IngredientName,
                                    ""SupplierName"" = @SupplierName
                                WHERE ""SupplierId"" = @SupplierId AND ""IngredientId"" = @IngredientId AND ""CompanyId"" = @CompanyId";
                            using var updCmd = new NpgsqlCommand(updateSql, con);
                            updCmd.Parameters.AddWithValue("@LastPurRate", lastPurRate);
                            updCmd.Parameters.AddWithValue("@IngredientName", ingredient.name);
                            updCmd.Parameters.AddWithValue("@SupplierName", supplier.name);
                            updCmd.Parameters.AddWithValue("@SupplierId", supplier.id);
                            updCmd.Parameters.AddWithValue("@IngredientId", ingredient.id);
                            updCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            await updCmd.ExecuteNonQueryAsync();
                        }
                        else
                        {
                            const string insertSql = @"
                                INSERT INTO public.tblingridentsupplier
                                    (""IngredientId"", ""SupplierId"", ""IngredientName"", ""SupplierName"", ""CompanyId"", ""LastPurRate"")
                                VALUES
                                    (@IngredientId, @SupplierId, @IngredientName, @SupplierName, @CompanyId, @LastPurRate)";
                            using var insCmd = new NpgsqlCommand(insertSql, con);
                            insCmd.Parameters.AddWithValue("@IngredientId", ingredient.id);
                            insCmd.Parameters.AddWithValue("@SupplierId", supplier.id);
                            insCmd.Parameters.AddWithValue("@IngredientName", ingredient.name);
                            insCmd.Parameters.AddWithValue("@SupplierName", supplier.name);
                            insCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            insCmd.Parameters.AddWithValue("@LastPurRate", lastPurRate);
                            await insCmd.ExecuteNonQueryAsync();
                        }

                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"Row {r}: Database error: {ex.Message}");
                    }
                }

                if (errors.Count > 0)
                {
                    TempData["Success"] = $"Successfully mapped/updated {successCount} supplier items.";
                    var displayErrors = errors.Take(10).ToList();
                    if (errors.Count > 10)
                    {
                        displayErrors.Add($"... and {errors.Count - 10} more errors. Please check the Excel sheet data.");
                    }
                    TempData["Error"] = "Some rows failed to import:<br/>" + string.Join("<br/>", displayErrors);
                }
                else
                {
                    TempData["Success"] = $"Successfully mapped/updated all {successCount} supplier items from Excel sheet.";
                }
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Error parsing Excel file: " + ex.Message;
            }

            return RedirectToPage();
        }
    }

    public class IngredientUpdateItem
    {
        [JsonPropertyName("IngredientId")]
        public int IngredientId { get; set; }
        
        [JsonPropertyName("LastPurRate")]
        public decimal LastPurRate { get; set; }
    }

    public class SupplierIngredientsUpdateModel
    {
        [JsonPropertyName("SupplierId")]
        public int SupplierId { get; set; }

        [JsonPropertyName("Items")]
        public List<IngredientUpdateItem> Items { get; set; }
    }
}
