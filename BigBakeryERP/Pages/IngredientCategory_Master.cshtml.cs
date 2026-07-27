using Microsoft.AspNetCore.Http;
using System.IO;
using System.Data;
using ExcelDataReader;
using System.Threading.Tasks;
using System.Text;
using System.Linq;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class IngredientCategoryModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public IngredientCategoryModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        [BindProperty]
        public IngredientCategory IngredientCategory { get; set; }

        [BindProperty]
        public IFormFile ExcelUploadFile { get; set; }

        public List<IngredientCategory> CategoryList { get; set; } = new();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/IngredientCategory_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadCategories();
            return Page();
        }

        private void LoadCategories()
        {
            CategoryList.Clear();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_ingredientcategory(@p_mode, @p_ingcatid, @p_ingrecategory, @p_isactive, @p_companyid)", con);
            cmd.Parameters.AddWithValue("p_mode", NpgsqlDbType.Varchar, "SELECT");
            cmd.Parameters.AddWithValue("p_ingcatid", NpgsqlDbType.Integer, 0);
            cmd.Parameters.AddWithValue("p_ingrecategory", NpgsqlDbType.Varchar, DBNull.Value);
            cmd.Parameters.AddWithValue("p_isactive", NpgsqlDbType.Varchar, DBNull.Value);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                CategoryList.Add(new IngredientCategory
                {
                    IngCatID = reader.GetInt32(reader.GetOrdinal("IngCatID")),
                    IngreCategory = reader.GetString(reader.GetOrdinal("IngreCategory")),
                    IsActive = reader.GetString(reader.GetOrdinal("IsActive"))
                });
            }
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            // Check Permissions
            if (IngredientCategory.IngCatID > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/IngredientCategory_Master"))
                {
                    TempData["Error"] = "You do not have permission to edit ingredient categories.";
                    return RedirectToPage("/IngredientCategory_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/IngredientCategory_Master"))
                {
                    TempData["Error"] = "You do not have permission to add ingredient categories.";
                    return RedirectToPage("/IngredientCategory_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string mode = IngredientCategory.IngCatID > 0 ? "UPDATE" : "INSERT";

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_ingredientcategory(@p_mode, @p_ingcatid, @p_ingrecategory, @p_isactive, @p_companyid)", con);
            cmd.Parameters.AddWithValue("p_mode", NpgsqlDbType.Varchar, mode);
            cmd.Parameters.AddWithValue("p_ingcatid", NpgsqlDbType.Integer, IngredientCategory.IngCatID);
            cmd.Parameters.AddWithValue("p_ingrecategory", NpgsqlDbType.Varchar, IngredientCategory.IngreCategory);
            cmd.Parameters.AddWithValue("p_isactive", NpgsqlDbType.Varchar, IngredientCategory.IsActive);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            cmd.ExecuteNonQuery();

            TempData["Success"] = "Ingredient Category saved successfully!";
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/IngredientCategory_Master"))
            {
                TempData["Error"] = "You do not have permission to delete ingredient categories.";
                return RedirectToPage("/IngredientCategory_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_ingredientcategory(@p_mode, @p_ingcatid, NULL, NULL, @p_companyid)", con);
            cmd.Parameters.AddWithValue("p_mode", NpgsqlDbType.Varchar, "DELETE");
            cmd.Parameters.AddWithValue("p_ingcatid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            cmd.ExecuteNonQuery();

            TempData["Success"] = "Category deleted successfully!";
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/IngredientCategory_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            LoadCategories();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand(@"SELECT * FROM ""tblingridentscategory"" 
                                                WHERE ""IngCatID"" = @IngCatID 
                                                AND ""CompanyId"" = @CompanyId", con);

            cmd.Parameters.AddWithValue("IngCatID", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                IngredientCategory = new IngredientCategory
                {
                    IngCatID = reader.GetInt32(reader.GetOrdinal("IngCatId")),
                    IngreCategory = reader.GetString(reader.GetOrdinal("IngreCategory")),
                    IsActive = reader.GetString(reader.GetOrdinal("IsActive"))
                };
            }

            return Page();
        }

        public async Task<IActionResult> OnPostUploadExcelAsync()
        {
            if (ExcelUploadFile == null || ExcelUploadFile.Length == 0)
            {
                TempData["Error"] = "Please select a file to upload.";
                return RedirectToPage();
            }

            var categoriesToInsert = new List<IngredientCategory>();
            var rowErrors = new List<string>();
            int rowIndex = 2; // Data starts at row 2 (after header)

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
                        if (dataTable == null || dataTable.Rows.Count == 0)
                        {
                            TempData["Error"] = "The Excel file is empty or invalid.";
                            return RedirectToPage();
                        }

                        // Get existing categories to avoid duplicates in the same batch or with DB
                        var existingCategoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        using (var con = new NpgsqlConnection(_conn))
                        {
                            await con.OpenAsync();
                            using (var cmd = new NpgsqlCommand(@"SELECT ""IngreCategory"" FROM ""tblingridentscategory"" WHERE ""CompanyId"" = @CompanyId", con))
                            {
                                cmd.Parameters.AddWithValue("CompanyId", GetCompanyId());
                                using (var dbReader = await cmd.ExecuteReaderAsync())
                                {
                                    while (await dbReader.ReadAsync())
                                    {
                                        existingCategoryNames.Add(dbReader.GetString(0).Trim());
                                    }
                                }
                            }
                        }

                        foreach (DataRow row in dataTable.Rows)
                        {
                            try
                            {
                                // Handle column name mapping based on user template (case-insensitive)
                                string categoryName = (row["IngreCategory"] ?? row["Category"] ?? "").ToString()?.Trim();
                                string isActiveStr = (row["IsActive"] ?? row["Active"] ?? "Yes").ToString()?.Trim() ?? "Yes";

                                if (string.IsNullOrWhiteSpace(categoryName))
                                {
                                    rowErrors.Add($"Row {rowIndex}: Category Name is empty.");
                                    rowIndex++;
                                    continue;
                                }

                                if (existingCategoryNames.Contains(categoryName))
                                {
                                    rowErrors.Add($"Row {rowIndex}: Category '{categoryName}' already exists.");
                                    rowIndex++;
                                    continue;
                                }

                                // Normalize IsActive to Yes/No
                                if (isActiveStr.Equals("1", StringComparison.OrdinalIgnoreCase) || isActiveStr.Equals("True", StringComparison.OrdinalIgnoreCase) || isActiveStr.Equals("Yes", StringComparison.OrdinalIgnoreCase))
                                    isActiveStr = "Yes";
                                else
                                    isActiveStr = "No";

                                categoriesToInsert.Add(new IngredientCategory
                                {
                                    IngreCategory = categoryName,
                                    IsActive = isActiveStr
                                });
                                
                                // Add to temporary set to prevent duplicates within the same Excel file
                                existingCategoryNames.Add(categoryName);
                                rowIndex++;
                            }
                            catch (Exception ex)
                            {
                                rowErrors.Add($"Row {rowIndex}: {ex.Message}");
                                rowIndex++;
                            }
                        }
                    }
                }

                if (rowErrors.Any())
                {
                    TempData["Error"] = "File processed with errors. Only valid and non-duplicate items were considered. <br/>" + string.Join("<br/>", rowErrors);
                    if (!categoriesToInsert.Any()) return RedirectToPage();
                }

                if (!categoriesToInsert.Any())
                {
                    if (string.IsNullOrEmpty((string)TempData["Error"]))
                        TempData["Error"] = "No new categories to import.";
                    return RedirectToPage();
                }

                int successCount = 0;
                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    using (var trans = con.BeginTransaction())
                    {
                        try
                        {
                            foreach (var category in categoriesToInsert)
                            {
                                using (var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_ingredientcategory(@p_mode, @p_ingcatid, @p_ingrecategory, @p_isactive, @p_companyid)", con, trans))
                                {
                                    cmd.Parameters.AddWithValue("p_mode", NpgsqlDbType.Varchar, "INSERT");
                                    cmd.Parameters.AddWithValue("p_ingcatid", NpgsqlDbType.Integer, 0);
                                    cmd.Parameters.AddWithValue("p_ingrecategory", NpgsqlDbType.Varchar, category.IngreCategory);
                                    cmd.Parameters.AddWithValue("p_isactive", NpgsqlDbType.Varchar, category.IsActive);
                                    cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

                                    await cmd.ExecuteNonQueryAsync();
                                    successCount++;
                                }
                            }

                            await trans.CommitAsync();
                        }
                        catch (Exception dbEx)
                        {
                            await trans.RollbackAsync();
                            TempData["Error"] = $"Database error: {dbEx.Message}. No categories were imported.";
                            return RedirectToPage();
                        }
                    }
                }

                TempData["Success"] = $"{successCount} new categories imported successfully!";
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"An error occurred: {ex.Message}";
            }

            return RedirectToPage();
        }

        public IActionResult OnGetDownloadTemplate()
        {
            using var workbook = new ClosedXML.Excel.XLWorkbook();
            var worksheet = workbook.Worksheets.Add("IngredientCategories");

            // Headers
            worksheet.Cell(1, 1).Value = "IngreCategory";
            worksheet.Cell(1, 2).Value = "IsActive";

            var headerRange = worksheet.Range("A1:B1");
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGray;

            // Sample Data
            worksheet.Cell(2, 1).Value = "Sample Output";
            worksheet.Cell(2, 2).Value = "Yes";

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "IngredientCategory_Sample.xlsx");
        }
    }
}