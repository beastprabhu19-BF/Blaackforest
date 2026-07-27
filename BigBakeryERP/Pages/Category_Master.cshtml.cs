using BigBakeryERP.Api.Models;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using System.IdentityModel.Tokens.Jwt;

using BigBakeryERP.Services; // Added namespace
using ClosedXML.Excel;

namespace BigBakeryERP.Pages
{
    [Authorize]
    [ValidateAntiForgeryToken]
    public class CategorymasterModel : PageModel
    {
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IWebHostEnvironment _webHostEnvironment;
        private readonly string _conn;
        private readonly RedisCacheService _redisCache;
        private readonly IPermissionService _permissionService; // Injected service
        private readonly ILogger<CategorymasterModel> _logger; // Added Logger

        public CategorymasterModel(
            ITenantAccessor tenantAccessor,
            IWebHostEnvironment webHostEnvironment,
            IConfiguration configuration,
            RedisCacheService redisCache,
            IPermissionService permissionService,
            ILogger<CategorymasterModel> logger) // Injected Logger
        {
            _tenantAccessor = tenantAccessor;
            _webHostEnvironment = webHostEnvironment;
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _redisCache = redisCache;
            _permissionService = permissionService;
            _logger = logger;
        }

        public List<Categorymaster> Categories { get; set; } = new List<Categorymaster>();
        public List<SelectListItem> Printers { get; set; } = new List<SelectListItem>();

        [BindProperty]
        public CategorymasterForm Form { get; set; } = new CategorymasterForm();

        [BindProperty]
        public IFormFile? ExcelFile { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;

            _logger.LogWarning("CompanyId claim not found or invalid.");
            return Guid.Empty;
        }

        private async Task PopulateInitialData()
        {
            var companyId = GetCompanyId();
            _logger.LogInformation("PopulateInitialData called. CompanyId: {CompanyId}", companyId);

            if (companyId != Guid.Empty)
            {
                string cacheKey = $"Categories_Full_{companyId}";
                var cachedCategories = await _redisCache.GetAsync<List<Categorymaster>>(cacheKey);

                if (cachedCategories != null)
                {
                    _logger.LogInformation("Categories found in cache. Count: {Count}", cachedCategories.Count);
                    Categories = cachedCategories;
                }
                else
                {
                    _logger.LogInformation("Categories not in cache. Fetching from DB.");
                    Categories.Clear();
                    try 
                    {
                        await using var con = new NpgsqlConnection(_conn);
                        await con.OpenAsync();

                        await using var cmd = new NpgsqlCommand(
                            @"SELECT ""categoryid"", ""category"", ""PrintCategory"", ""CatType"", ""IsActive"" 
                              FROM tblcategory 
                              WHERE ""CompanyId"" = @companyid", con);
                        cmd.Parameters.AddWithValue("companyid", companyId);

                        await using var reader = await cmd.ExecuteReaderAsync();
                        while (await reader.ReadAsync())
                        {
                            int ordCategoryId = reader.GetOrdinal("categoryid");
                            int ordCategory = reader.GetOrdinal("category");
                            int ordPrintCategory = reader.GetOrdinal("PrintCategory");
                            int ordCatType = reader.GetOrdinal("CatType");
                            int ordIsActive = reader.GetOrdinal("IsActive");

                            var categoryItem = new Categorymaster
                            {
                                Categoryid = reader.IsDBNull(ordCategoryId) ? 0 : reader.GetInt32(ordCategoryId),
                                Category = reader.IsDBNull(ordCategory) ? null : reader.GetString(ordCategory),
                                PrintCategory = reader.IsDBNull(ordPrintCategory) ? null : reader.GetString(ordPrintCategory),
                                CatType = reader.IsDBNull(ordCatType) ? null : reader.GetString(ordCatType),
                                IsActive = reader.IsDBNull(ordIsActive) ? "Y" : reader.GetString(ordIsActive)
                            };

                            Categories.Add(categoryItem);
                        }
                        _logger.LogInformation("Fetched {Count} categories from DB.", Categories.Count);
                        await _redisCache.SetAsync(cacheKey, Categories, absolute: TimeSpan.FromHours(1));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error fetching categories from DB.");
                    }
                }
            }
            else
            {
                _logger.LogWarning("CompanyId is Empty. Skipping category fetch.");
            }

            Printers = new List<SelectListItem>
            {
                new SelectListItem { Value = "1", Text = "Kitchen Printer 1" },
                new SelectListItem { Value = "2", Text = "Bar Printer" },
            };
        }

        public async Task<IActionResult> OnPostEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Category_Master"))
            {
                TempData["Error"] = "You do not have permission to edit categories.";
                return RedirectToPage("/Category_Master");
            }

            TempData["EditCategoryId"] = id;
            return RedirectToPage("/Category_Master");
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Category_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Check if user is tenant (User role) and deny access to master pages
            if (User.IsInRole("User"))
            {
                TempData["Error"] = "Access denied. Tenants can only access Billing.";
                return RedirectToPage("/Billing_Sales");
            }

            await PopulateInitialData();

            int? id = TempData["EditCategoryId"] as int?;
            if (id.HasValue)
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return Unauthorized();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                await using var cmd = new NpgsqlCommand(
                    @"SELECT ""categoryid"", ""CategoryCode"", ""category"", ""PrintCategory"", ""CatType"", 
                              ""ProductionType"", ""PrinterId"", ""Request"", ""Poduction"", ""ManualGrn"", ""ImagePath"", ""IsActive"" 
                       FROM tblcategory 
                       WHERE ""categoryid"" = @id AND ""CompanyId"" = @companyid", con);

                cmd.Parameters.AddWithValue("id", id.Value);
                cmd.Parameters.AddWithValue("companyid", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    // get ordinals once
                    int ordCategoryid = reader.GetOrdinal("Categoryid");
                    int ordCategoryCode = reader.GetOrdinal("CategoryCode");
                    int ordCategory = reader.GetOrdinal("Category");
                    int ordPrintCategory = reader.GetOrdinal("PrintCategory");
                    int ordCatType = reader.GetOrdinal("CatType");
                    int ordProductionType = reader.GetOrdinal("ProductionType");
                    int ordPrinterId = reader.GetOrdinal("PrinterId");
                    int ordRequest = reader.GetOrdinal("Request");
                    int ordPoduction = reader.GetOrdinal("Poduction");
                    int ordManualGrn = reader.GetOrdinal("ManualGrn");
                    int ordImagePath = reader.GetOrdinal("ImagePath");
                    int ordIsActive = reader.GetOrdinal("IsActive");

                    Form = new CategorymasterForm
                    {
                        Categoryid = reader.IsDBNull(ordCategoryid) ? 0 : reader.GetInt32(ordCategoryid),
                        CategoryCode = reader.IsDBNull(ordCategoryCode) ? null : reader.GetString(ordCategoryCode),
                        Category = reader.IsDBNull(ordCategory) ? null : reader.GetString(ordCategory),
                        PrintCategory = reader.IsDBNull(ordPrintCategory) ? null : reader.GetString(ordPrintCategory),
                        CatType = reader.IsDBNull(ordCatType) ? null : reader.GetString(ordCatType),
                        ProductionType = reader.IsDBNull(ordProductionType) ? null : reader.GetString(ordProductionType),
                        PrinterId = reader.IsDBNull(ordPrinterId) ? (int?)null : reader.GetInt32(ordPrinterId),
                        RequestCheck = !reader.IsDBNull(ordRequest) && reader.GetInt32(ordRequest) == 1,
                        PoductionCheck = !reader.IsDBNull(ordPoduction) && reader.GetInt32(ordPoduction) == 1,
                        ManualGrnCheck = !reader.IsDBNull(ordManualGrn) && reader.GetInt32(ordManualGrn) == 1,
                        ExistingImagePath = reader.IsDBNull(ordImagePath) ? null : reader.GetString(ordImagePath),
                        IsActiveCheck = reader.IsDBNull(ordIsActive) || reader.GetString(ordIsActive) == "Y"
                    };
                }
                else
                {
                    return NotFound();
                }
            }
            else
            {
                Form = new CategorymasterForm();
            }

            return Page();
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            _logger.LogInformation("OnPostSaveAsync called.");
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) 
            {
                _logger.LogWarning("CompanyId is empty in OnPostSaveAsync.");
                return Unauthorized();
            }

            if (!ModelState.IsValid)
            {
                _logger.LogWarning("ModelState is invalid in OnPostSaveAsync.");
                foreach (var modelState in ModelState.Values)
                {
                    foreach (var error in modelState.Errors)
                    {
                        _logger.LogWarning("Model Error: {ErrorMessage}", error.ErrorMessage);
                    }
                }
                await PopulateInitialData();
                return Page();
            }

            // Check Permissions
            if (Form.Categoryid > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Category_Master"))
                {
                    _logger.LogWarning("User denied Edit permission.");
                    TempData["Error"] = "You do not have permission to edit categories.";
                    return RedirectToPage("/Category_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Category_Master"))
                {
                    _logger.LogWarning("User denied Add permission.");
                    TempData["Error"] = "You do not have permission to add categories.";
                    return RedirectToPage("/Category_Master");
                }
            }
            
            _logger.LogInformation("Saving Category. Code: {Code}, Name: {Name}, Type: {Type}", Form.CategoryCode, Form.Category, Form.CatType);

            try
            {
                string? imagePath = Form.ExistingImagePath;
                if (Form.ImageUpload != null)
                {
                    string uploadsFolder = Path.Combine(_webHostEnvironment.WebRootPath, "uploads");
                    string uniqueFileName = Guid.NewGuid() + "_" + Form.ImageUpload.FileName;
                    string filePath = Path.Combine(uploadsFolder, uniqueFileName);
                    Directory.CreateDirectory(uploadsFolder);
                    await using var fileStream = new FileStream(filePath, FileMode.Create);
                    await Form.ImageUpload.CopyToAsync(fileStream);
                    imagePath = "/uploads/" + uniqueFileName;
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (Form.Categoryid > 0)
                {
                    // UPDATE
                    await using var cmd = new NpgsqlCommand(
                        @"UPDATE tblcategory SET
                            ""CatType"" = @p_categorytype,
                            ""CategoryCode"" = @p_categorycode,
                            ""category"" = @p_category,
                            ""ImagePath"" = @p_imagepath,
                            ""InvoiceShown"" = @p_invoiceshown,
                            ""IsActive"" = @p_isactive,
                            ""IsLiveKitchen"" = @p_islivekitchen,
                            ""MandatoryCheck"" = @p_mandatorycheck,
                            ""ManualGrn"" = @p_manualgrn,
                            ""Pagepath"" = @p_pagepath,
                            ""Poduction"" = @p_poduction,
                            ""PrintCategory"" = @p_printcategory,
                            ""PrinterId"" = @p_printerid,
                            ""ProductionType"" = @p_productiontype,
                            ""Request"" = @p_request,
                            ""ShownOrder"" = @p_shownorder
                          WHERE ""categoryid"" = @p_categoryid AND ""CompanyId"" = @p_companyid", con);

                    cmd.Parameters.AddWithValue("p_categorytype", (object)Form.CatType ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_categorycode", (object)Form.CategoryCode ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_category", (object)Form.Category ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_imagepath", (object)imagePath ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_invoiceshown", "Y");
                    cmd.Parameters.AddWithValue("p_isactive", Form.IsActiveCheck ? "Y" : "N");
                    cmd.Parameters.AddWithValue("p_islivekitchen", 0);
                    cmd.Parameters.AddWithValue("p_mandatorycheck", 0);
                    cmd.Parameters.AddWithValue("p_manualgrn", Form.ManualGrnCheck ? 1 : 0);
                    cmd.Parameters.AddWithValue("p_pagepath", "");
                    cmd.Parameters.AddWithValue("p_poduction", Form.PoductionCheck ? 1 : 0);
                    cmd.Parameters.AddWithValue("p_printcategory", (object)Form.PrintCategory ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_printerid", Form.PrinterId.HasValue ? (object)Form.PrinterId.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("p_productiontype", (object)Form.ProductionType ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_request", Form.RequestCheck ? 1 : 0);
                    cmd.Parameters.AddWithValue("p_shownorder", "0");
                    cmd.Parameters.AddWithValue("p_categoryid", Form.Categoryid);
                    cmd.Parameters.AddWithValue("p_companyid", companyId);

                    await cmd.ExecuteNonQueryAsync();
                }
                else
                {
                    // INSERT
                    await using var cmd = new NpgsqlCommand(
                        @"INSERT INTO tblcategory (
                            ""CatType"", ""CategoryCode"", ""category"", ""ImagePath"", ""InvoiceShown"", ""IsActive"",
                            ""IsLiveKitchen"", ""MandatoryCheck"", ""ManualGrn"", ""MinHours"", ""Pagepath"", ""Poduction"",
                            ""PrintCategory"", ""PrinterId"", ""ProductionType"", ""Request"", ""ShownOrder"", ""CompanyId""
                        ) VALUES (
                            @p_categorytype, @p_categorycode, @p_category, @p_imagepath, @p_invoiceshown, @p_isactive,
                            @p_islivekitchen, @p_mandatorycheck, @p_manualgrn, @p_minhours, @p_pagepath, @p_poduction,
                            @p_printcategory, @p_printerid, @p_productiontype, @p_request, @p_shownorder, @p_companyid
                        )", con);

                    cmd.Parameters.AddWithValue("p_categorytype", (object)Form.CatType ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_categorycode", (object)Form.CategoryCode ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_category", (object)Form.Category ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_imagepath", (object)imagePath ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_invoiceshown", "Y");
                    cmd.Parameters.AddWithValue("p_isactive", Form.IsActiveCheck ? "Y" : "N");
                    cmd.Parameters.AddWithValue("p_islivekitchen", 0);
                    cmd.Parameters.AddWithValue("p_mandatorycheck", 0);
                    cmd.Parameters.AddWithValue("p_manualgrn", Form.ManualGrnCheck ? 1 : 0);
                    cmd.Parameters.AddWithValue("p_minhours", DBNull.Value);
                    cmd.Parameters.AddWithValue("p_pagepath", "");
                    cmd.Parameters.AddWithValue("p_poduction", Form.PoductionCheck ? 1 : 0);
                    cmd.Parameters.AddWithValue("p_printcategory", (object)Form.PrintCategory ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_printerid", Form.PrinterId.HasValue ? (object)Form.PrinterId.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("p_productiontype", (object)Form.ProductionType ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("p_request", Form.RequestCheck ? 1 : 0);
                    cmd.Parameters.AddWithValue("p_shownorder", "0");
                    cmd.Parameters.AddWithValue("p_companyid", companyId);

                    await cmd.ExecuteNonQueryAsync();
                }

                await _redisCache.RemoveAsync($"Categories_Full_{companyId}");
                await _redisCache.RemoveAsync($"Categories_List_{companyId}");

                _logger.LogInformation("Category saved successfully.");
                TempData["Message"] = "Category saved successfully!";
                return RedirectToPage("/Category_Master");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving category.");
                TempData["Error"] = "Error saving category: " + ex.Message;
                await PopulateInitialData();
                return Page();
            }
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Category_Master"))
            {
                TempData["Error"] = "You do not have permission to delete categories.";
                return RedirectToPage("/Category_Master");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await using var cmd = new NpgsqlCommand(
                @"DELETE FROM tblcategory WHERE ""categoryid"" = @p_categoryid AND ""CompanyId"" = @p_companyid", con);

            cmd.Parameters.AddWithValue("p_categoryid", id);
            cmd.Parameters.AddWithValue("p_companyid", companyId);

            await cmd.ExecuteNonQueryAsync();

            await _redisCache.RemoveAsync($"Categories_Full_{companyId}");
            await _redisCache.RemoveAsync($"Categories_List_{companyId}");

            TempData["Message"] = "Category deleted successfully!";
            return RedirectToPage("/Category_Master");
        }

        public async Task<IActionResult> OnPostUploadAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            if (ExcelFile == null || ExcelFile.Length == 0)
            {
                TempData["Error"] = "Please select a valid Excel file.";
                return RedirectToPage("/Category_Master");
            }

            try
            {
                await using var stream = new MemoryStream();
                await ExcelFile.CopyToAsync(stream);
                using var workbook = new XLWorkbook(stream);
                var worksheet = workbook.Worksheet(1);
                var rows = worksheet.RangeUsed().RowsUsed().Skip(1); // Skip header

                int successCount = 0;
                int errorCount = 0;

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                foreach (var row in rows)
                {
                    try
                    {
                        string code = row.Cell(1).GetValue<string>();
                        string name = row.Cell(2).GetValue<string>();
                        string printName = row.Cell(3).GetValue<string>();
                        string type = row.Cell(4).GetValue<string>();

                        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
                        {
                            errorCount++;
                            continue;
                        }

                        // Direct INSERT
                         await using var cmd = new NpgsqlCommand(
                            @"INSERT INTO tblcategory (
                                ""CatType"", ""CategoryCode"", ""category"", ""ImagePath"", ""InvoiceShown"", ""IsActive"",
                                ""IsLiveKitchen"", ""MandatoryCheck"", ""ManualGrn"", ""MinHours"", ""Pagepath"", ""Poduction"",
                                ""PrintCategory"", ""PrinterId"", ""ProductionType"", ""Request"", ""ShownOrder"", ""CompanyId""
                            ) VALUES (
                                @p_categorytype, @p_categorycode, @p_category, NULL, 'Y', 'Y',
                                0, 0, 0, NULL, '', 0,
                                @p_printcategory, NULL, NULL, 0, '0', @p_companyid
                            )", con);

                        cmd.Parameters.AddWithValue("p_categorytype", (object)type ?? "N");
                        cmd.Parameters.AddWithValue("p_categorycode", code);
                        cmd.Parameters.AddWithValue("p_category", name);
                        cmd.Parameters.AddWithValue("p_printcategory", (object)printName ?? name); // Default print name to name
                        cmd.Parameters.AddWithValue("p_companyid", companyId);

                        await cmd.ExecuteNonQueryAsync();
                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error processing row.");
                        errorCount++;
                    }
                }

                await _redisCache.RemoveAsync($"Categories_Full_{companyId}");
                await _redisCache.RemoveAsync($"Categories_List_{companyId}");
                TempData["Message"] = $"Bulk Upload Completed. Success: {successCount}, Errors: {errorCount}";
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Error reading Excel file: " + ex.Message;
            }

            return RedirectToPage("/Category_Master");
        }
        public IActionResult OnGetDownloadTemplate()
        {
            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Categories");
            
            // Allow wrapping for header
            // worksheet.Style.Alignment.WrapText = true;

            // Headers
            worksheet.Cell(1, 1).Value = "Category Code";
            worksheet.Cell(1, 2).Value = "Category Name";
            worksheet.Cell(1, 3).Value = "Print Category Name";
            worksheet.Cell(1, 4).Value = "Type (N/A/B/P)";

            // Sample Data
            worksheet.Cell(2, 1).Value = "CAT001";
            worksheet.Cell(2, 2).Value = "Sample Cake";
            worksheet.Cell(2, 3).Value = "Sample Cake";
            worksheet.Cell(2, 4).Value = "N";

            worksheet.Cell(3, 1).Value = "ACC001";
            worksheet.Cell(3, 2).Value = "Candle";
            worksheet.Cell(3, 3).Value = "Candle";
            worksheet.Cell(3, 4).Value = "B";

            // Styling
            var headerRange = worksheet.Range("A1:D1");
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;
            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Category_Sample.xlsx");
        }
    }
}
