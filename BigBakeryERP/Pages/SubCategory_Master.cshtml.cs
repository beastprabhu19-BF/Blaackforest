using BigBakeryERP.Models;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ClosedXML.Excel;
using System.IO;
using Microsoft.AspNetCore.Http;

namespace BigBakeryERP.Pages
{
    [Authorize] // Ensure user is logged in
    public class SubCategoryMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly RedisCacheService _redisCache; // Injected service
        private readonly IPermissionService _permissionService; // Injected service

        public SubCategoryMasterModel(IConfiguration configuration, IPermissionService permissionService, RedisCacheService redisCache)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _permissionService = permissionService;
            _redisCache = redisCache;
        }

        [BindProperty]
        public SubCategory Form { get; set; } = new SubCategory();

        [BindProperty]
        public IFormFile? ExcelFile { get; set; }

        [BindProperty]
        public int SelectedCategoryId { get; set; }

        public List<SubCategory> SubCategories { get; set; } = new List<SubCategory>();
        public List<SelectListItem> Categories { get; set; } = new List<SelectListItem>();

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
            if (!await _permissionService.CanViewAsync(User, "/SubCategory_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Check if user is tenant (User role) and deny access to master pages
            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }
            
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Page();

            await PopulateInitialData(companyId);
            return Page();
        }

        public async Task<IActionResult> OnPostEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/SubCategory_Master"))
            {
                TempData["Message"] = "You do not have permission to edit sub-categories.";
                return RedirectToPage("/SubCategory_Master");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await using var cmd = new NpgsqlCommand(
                @"SELECT * FROM public.tblsubcategory 
                  WHERE ""SubCategoryId"" = @p_subcategoryid AND ""CompanyId"" = @p_companyid", con);

            cmd.Parameters.AddWithValue("p_subcategoryid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);

            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                Form = new SubCategory
                {
                    SubCategoryId = reader.GetInt32(reader.GetOrdinal("SubCategoryId")),
                    CompanyId = reader.GetGuid(reader.GetOrdinal("CompanyId")),
                    CategoryId = reader.GetInt32(reader.GetOrdinal("CategoryId")),
                    SubCategoryName = reader.GetString(reader.GetOrdinal("SubCategoryName")),
                    IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
                };
                SelectedCategoryId = Form.CategoryId;
            }
            else
            {
                // No data returned, but we don't need a debug message here anymore
            }

            await PopulateInitialData(companyId);

            TempData["Debug"] = $"Edit ID: {id}, Found: {(Form.SubCategoryId > 0)}, Name: {Form.SubCategoryName}, CatID: {SelectedCategoryId}";
            ModelState.Clear(); // Clear ModelState to ensure the form is populated with the new values
            return Page();
        }

        private async Task PopulateInitialData(Guid companyId)
        {
            Categories.Clear();
            SubCategories.Clear();

            // Categories
            await using (var con = new NpgsqlConnection(_conn))
            {
                await con.OpenAsync();

                await using var cmd = new NpgsqlCommand(
                    @"SELECT ""categoryid"", ""category"" 
          FROM tblcategory 
          WHERE ""CompanyId"" = @companyid 
          ORDER BY ""category"";", con);

                cmd.Parameters.AddWithValue("@companyid", NpgsqlTypes.NpgsqlDbType.Uuid, companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("Categoryid")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("Category"))
                    });
                }
            }


            // SubCategories
            await using (var con = new NpgsqlConnection(_conn))
            {
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(
                    @"SELECT * FROM public.tblsubcategory 
                      WHERE ""CompanyId"" = @p_companyid 
                      ORDER BY ""SubCategoryName""", con);

                cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    SubCategories.Add(new SubCategory
                    {
                        SubCategoryId = reader.GetInt32(reader.GetOrdinal("SubCategoryId")),
                        CompanyId = reader.GetGuid(reader.GetOrdinal("CompanyId")),
                        CategoryId = reader.GetInt32(reader.GetOrdinal("CategoryId")),
                        SubCategoryName = reader.GetString(reader.GetOrdinal("SubCategoryName")),
                        IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
                    });
                }
            }
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return Unauthorized();

            // Validate Category selection
            if (SelectedCategoryId <= 0)
            {
                TempData["Message"] = "Please select a valid Category.";
                await PopulateInitialData(companyId);
                return Page();
            }

            // Check Permissions
            if (Form.SubCategoryId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/SubCategory_Master"))
                {
                    TempData["Message"] = "You do not have permission to edit sub-categories.";
                    return RedirectToPage("/SubCategory_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/SubCategory_Master"))
                {
                    TempData["Message"] = "You do not have permission to add sub-categories.";
                    return RedirectToPage("/SubCategory_Master");
                }
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string sql;
            if (Form.SubCategoryId > 0)
            {
                // Update
                sql = @"UPDATE public.tblsubcategory 
                        SET ""CategoryId"" = @p_categoryid, 
                            ""SubCategoryName"" = @p_subcategoryname, 
                            ""IsActive"" = @p_isactive 
                        WHERE ""SubCategoryId"" = @p_subcategoryid AND ""CompanyId"" = @p_companyid";
            }
            else
            {
                // Insert
                sql = @"INSERT INTO public.tblsubcategory (""CompanyId"", ""CategoryId"", ""SubCategoryName"", ""IsActive"") 
                        VALUES (@p_companyid, @p_categoryid, @p_subcategoryname, @p_isactive)";
            }

            await using var cmd = new NpgsqlCommand(sql, con);

            cmd.Parameters.AddWithValue("p_companyid", NpgsqlTypes.NpgsqlDbType.Uuid, companyId);
            cmd.Parameters.AddWithValue("p_categoryid", NpgsqlTypes.NpgsqlDbType.Integer, SelectedCategoryId);
            cmd.Parameters.AddWithValue("p_subcategoryname", NpgsqlTypes.NpgsqlDbType.Varchar, Form.SubCategoryName ?? string.Empty);
            cmd.Parameters.AddWithValue("p_isactive", NpgsqlTypes.NpgsqlDbType.Boolean, Form.IsActive);
            
            if (Form.SubCategoryId > 0)
            {
                cmd.Parameters.AddWithValue("p_subcategoryid", NpgsqlTypes.NpgsqlDbType.Integer, Form.SubCategoryId);
            }

            try
            {
                await cmd.ExecuteNonQueryAsync();
                TempData["Message"] = "SubCategory saved successfully!";
            }
            catch (PostgresException pgEx) when (pgEx.SqlState == "23502")
            {
                // NOT NULL violation
                TempData["Message"] = "Error: Please ensure all required fields are filled.";
                await PopulateInitialData(companyId);
                return Page();
            }
            catch (Exception ex)
            {
                TempData["Message"] = $"Error: {ex.Message}";
                await PopulateInitialData(companyId);
                return Page();
            }

            // Invalidate Cache
            await _redisCache.RemoveAsync($"SubCategories_{companyId}");

            return RedirectToPage("/SubCategory_Master");
        }


        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/SubCategory_Master"))
            {
                TempData["Message"] = "You do not have permission to delete sub-categories.";
                return RedirectToPage("/SubCategory_Master");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            TempData["DebugMessage"] = $"OnPostDeleteAsync called for ID: {id}, CompanyId: {companyId}";

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await using var cmd = new NpgsqlCommand(
                @"DELETE FROM public.tblsubcategory 
                  WHERE ""SubCategoryId"" = @p_subcategoryid AND ""CompanyId"" = @p_companyid", con);

            cmd.Parameters.AddWithValue("p_subcategoryid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);

            try
            {
                int rowsAffected = await cmd.ExecuteNonQueryAsync();
                if (rowsAffected > 0)
                {
                    TempData["Message"] = $"SubCategory deleted successfully! Rows affected: {rowsAffected}";
                    // Invalidate Cache
                    await _redisCache.RemoveAsync($"SubCategories_{companyId}");
                }
                else
                {
                    TempData["Message"] = $"SubCategory deletion failed: No rows affected for ID: {id}, CompanyId: {companyId}. It might not exist or be linked to other data.";
                }
            }
            catch (Exception ex)
            {
                TempData["Message"] = $"Error deleting SubCategory: {ex.Message}";
            }

            return RedirectToPage("/SubCategory_Master");
        }
        public IActionResult OnGetDownloadTemplate()
        {
            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("SubCategories");

            // Headers
            worksheet.Cell(1, 1).Value = "Category Name";
            worksheet.Cell(1, 2).Value = "Sub Category Name";

            // Sample Data
            worksheet.Cell(2, 1).Value = "Sample Category";
            worksheet.Cell(2, 2).Value = "Sample SubCategory";

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();
            return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "SubCategory_Sample.xlsx");
        }

        public async Task<IActionResult> OnPostUploadAsync()
        {
            if (ExcelFile == null || ExcelFile.Length == 0)
            {
                TempData["Message"] = "Please select a valid Excel file.";
                return RedirectToPage();
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            int successCount = 0;
            int errorCount = 0;
            var errors = new List<string>();

            try
            {
                using var stream = new MemoryStream();
                await ExcelFile.CopyToAsync(stream);
                using var workbook = new XLWorkbook(stream);
                var worksheet = workbook.Worksheet(1);
                var rows = worksheet.RangeUsed().RowsUsed().Skip(1); // Skip header

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                foreach (var row in rows)
                {
                    string categoryName = row.Cell(1).GetValue<string>().Trim();
                    string subCategoryName = row.Cell(2).GetValue<string>().Trim();

                    if (string.IsNullOrEmpty(categoryName) || string.IsNullOrEmpty(subCategoryName))
                    {
                        errorCount++;
                        continue;
                    }

                    // 1. Get CategoryId
                    int categoryId = 0;
                    await using (var cmdCat = new NpgsqlCommand(@"SELECT ""categoryid"" FROM tblcategory WHERE LOWER(""category"") = LOWER(@name) AND ""CompanyId"" = @companyid", con))
                    {
                        cmdCat.Parameters.AddWithValue("name", categoryName);
                        cmdCat.Parameters.AddWithValue("companyid", companyId);
                        var result = await cmdCat.ExecuteScalarAsync();
                        if (result != null)
                        {
                            categoryId = Convert.ToInt32(result);
                        }
                    }

                    if (categoryId == 0)
                    {
                        errorCount++;
                        errors.Add($"Category '{categoryName}' not found.");
                        continue;
                    }

                    // 2. Insert SubCategory
                    try
                    {
                        await using var cmdInsert = new NpgsqlCommand(
                            @"INSERT INTO public.tblsubcategory (""CompanyId"", ""CategoryId"", ""SubCategoryName"", ""IsActive"") 
                              VALUES (@companyid, @catid, @subcatname, true)", con);

                        cmdInsert.Parameters.AddWithValue("companyid", companyId);
                        cmdInsert.Parameters.AddWithValue("catid", categoryId);
                        cmdInsert.Parameters.AddWithValue("subcatname", subCategoryName);

                        await cmdInsert.ExecuteNonQueryAsync();
                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        errorCount++;
                        errors.Add($"Error adding '{subCategoryName}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                TempData["Message"] = $"Error checking file: {ex.Message}";
                return RedirectToPage();
            }

            string msg = $"Upload Complete. Success: {successCount}, Failed: {errorCount}.";
             if (errors.Count > 0)
            {
                msg += " Errors: " + string.Join(", ", errors.Take(5)); // Show first 5 errors to avoid huge message
                if (errors.Count > 5) msg += "...";
            }
            TempData["Message"] = msg;

            // Invalidate Cache
            await _redisCache.RemoveAsync($"SubCategories_{companyId}");

            return RedirectToPage();
        }
    }
}