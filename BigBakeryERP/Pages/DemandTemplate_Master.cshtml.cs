using BigBakeryERP.Api.Models;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using BigBakeryERP.Services.ERP;
using GovPermissionService = BigBakeryERP.Services.ERP.PermissionService;
using Npgsql;
using Microsoft.AspNetCore.Http;
using ClosedXML.Excel;
using System.IO;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DemandTemplateMasterModel : PageModel
    {
        private readonly ILogger<DemandTemplateMasterModel> _logger;
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;
        private readonly GovPermissionService _permission;

        public DemandTemplateMasterModel(ILogger<DemandTemplateMasterModel> logger, IConfiguration configuration, GovPermissionService permission)
        {
            _logger = logger;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("MainDb");
            _permission = permission;
        }

        [BindProperty]
        public TemplateInput Input { get; set; } = new TemplateInput();

        public string NextEffectiveDate { get; set; } = DateTime.Now.AddDays(1).ToString("yyyy-MM-dd");
        public List<ProductGridItem> Products { get; set; } = new();
        public decimal TotalProducts { get; set; }
        public int TotalActiveBranches { get; set; }
        public string LastVersion { get; set; }
        public string CurrentVersion { get; set; }
        public decimal AvgDailyQuantity { get; set; }
        public string TemplateStatus { get; set; } = "Draft";
        public List<BranchModel> AvailableBranches { get; set; } = new();
        public List<BranchModel> SelectedBranches { get; set; } = new();
        public List<ProductLookupItem> AvailableItems { get; set; } = new();

        private Guid GetCompanyId() { var companyIdClaim = User.FindFirst("CompanyId"); if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId)) return companyId; return Guid.Empty; }

        private async Task InitializeSchemaAsync()
        {
            try {
                using(var con = new NpgsqlConnection(_connectionString)) {
                    await con.OpenAsync();
                    string path = @"d:\BlaackForest\BigBakeryERP\BigBakeryERP\BigBakeryERP\DemandSystem_Init.sql";
                    if (!System.IO.File.Exists(path))
                    {
                        path = System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "DemandSystem_Init.sql");
                    }
                    if (!System.IO.File.Exists(path))
                    {
                        path = @"d:\Priya\BigBakeryERP\Feb2026\26Feb2026\blaackforest_march03\BigBakeryERP (4)\BigBakeryERP\BigBakeryERP\DemandSystem_Init.sql";
                    }
                    var sql = System.IO.File.ReadAllText(path);
                    using(var cmd = new NpgsqlCommand(sql, con)) {
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
            } catch(Exception) { /* Schema exists or error handled */ }
        }

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            await InitializeSchemaAsync();
            // Enforcement: Check Role Permission - Allow 'Admin' and 'SuperAdmin' bypass
            bool isPrivileged = User.IsInRole("Admin") || string.Equals(User.FindFirst("IsSuperAdmin")?.Value, "true", StringComparison.OrdinalIgnoreCase);
            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            
            if (!isPrivileged && !await _permission.HasPermissionAsync(currentUserId, "demand_template", "view")) return Forbid();

            await LoadAvailableBranchesAsync();
            await LoadAvailableItemsAsync();
            
            if (id.HasValue && id.Value > 0)
            {
                Input.TemplateId = id.Value;
                await LoadTemplateDataAsync(id.Value);
            }
            else
            {
                // Blank canvas for new Super Admin template, empty by default to allow UI dynamic adding
                Products.Clear();
                CurrentVersion = "1.0";
                TemplateStatus = "Draft";
                NextEffectiveDate = DateTime.Now.AddDays(1).ToString("yyyy-MM-dd");
            }
            
            // Recalculate basic dash stats based on loaded logic
            TotalProducts = Products.Count;
            TotalActiveBranches = SelectedBranches.Count;
            AvgDailyQuantity = Products.Sum(p => p.FinalQty);
            return Page();
        }

        public async Task<IActionResult> OnGetDownloadTemplateAsync(int? id)
        {
            try
            {
                await LoadAvailableItemsAsync();

                // If template ID is provided, load its current details so we can pre-populate the quantities
                var currentQuantities = new Dictionary<int, ProductGridItem>();
                string templateName = "New_Demand_Template";

                if (id.HasValue && id.Value > 0)
                {
                    using (var conn = new NpgsqlConnection(_connectionString))
                    {
                        await conn.OpenAsync();
                        
                        // Get template name
                        string nameSql = "SELECT \"TemplateName\" FROM \"DemandTemplate_Header\" WHERE \"TemplateId\" = @id";
                        using (var cmd = new NpgsqlCommand(nameSql, conn))
                        {
                            cmd.Parameters.AddWithValue("id", id.Value);
                            var nameRes = await cmd.ExecuteScalarAsync();
                            if (nameRes != null) templateName = nameRes.ToString()?.Replace(" ", "_");
                        }

                        // Get current details
                        string dSql = @"
                            SELECT ""ItemId"", ""DefaultQty"", ""MinQty"", ""MaxQty"", ""BufferPercent"", ""IsActive""
                            FROM ""DemandTemplate_Detail""
                            WHERE ""TemplateId"" = @id";
                        using (var cmd = new NpgsqlCommand(dSql, conn))
                        {
                            cmd.Parameters.AddWithValue("id", id.Value);
                            using (var reader = await cmd.ExecuteReaderAsync())
                            {
                                while (await reader.ReadAsync())
                                {
                                    int itemId = reader.GetInt32(0);
                                    currentQuantities[itemId] = new ProductGridItem
                                    {
                                        Id = itemId,
                                        DefaultQty = reader.GetDecimal(1),
                                        MinQty = reader.GetDecimal(2),
                                        MaxQty = reader.GetDecimal(3),
                                        BufferPct = reader.GetDecimal(4),
                                        IsActive = reader.GetBoolean(5)
                                    };
                                }
                            }
                        }
                    }
                }

                using (var workbook = new ClosedXML.Excel.XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("Demand Matrix");

                    // Set headers
                    worksheet.Cell(1, 1).Value = "Item ID";
                    worksheet.Cell(1, 2).Value = "Item Name";
                    worksheet.Cell(1, 3).Value = "Category";
                    worksheet.Cell(1, 4).Value = "Base Qty";
                    worksheet.Cell(1, 5).Value = "Buffer %";
                    worksheet.Cell(1, 6).Value = "Min Qty";
                    worksheet.Cell(1, 7).Value = "Max Qty";
                    worksheet.Cell(1, 8).Value = "Active (Yes/No)";

                    // Styles for headers
                    var headerRange = worksheet.Range("A1:H1");
                    headerRange.Style.Font.Bold = true;
                    headerRange.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#2563eb"); // Primary color
                    headerRange.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;

                    int rowIdx = 2;
                    foreach (var item in AvailableItems)
                    {
                        worksheet.Cell(rowIdx, 1).Value = item.Id;
                        worksheet.Cell(rowIdx, 2).Value = item.Name;
                        worksheet.Cell(rowIdx, 3).Value = item.Category;

                        if (currentQuantities.TryGetValue(item.Id, out var current))
                        {
                            worksheet.Cell(rowIdx, 4).Value = current.DefaultQty;
                            worksheet.Cell(rowIdx, 5).Value = current.BufferPct;
                            worksheet.Cell(rowIdx, 6).Value = current.MinQty;
                            worksheet.Cell(rowIdx, 7).Value = current.MaxQty;
                            worksheet.Cell(rowIdx, 8).Value = current.IsActive ? "Yes" : "No";
                        }
                        else
                        {
                            worksheet.Cell(rowIdx, 4).Value = 0;
                            worksheet.Cell(rowIdx, 5).Value = 0;
                            worksheet.Cell(rowIdx, 6).Value = 0;
                            worksheet.Cell(rowIdx, 7).Value = 0;
                            worksheet.Cell(rowIdx, 8).Value = "Yes";
                        }

                        // Style read-only columns
                        worksheet.Cell(rowIdx, 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#f1f5f9");
                        worksheet.Cell(rowIdx, 2).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#f1f5f9");
                        worksheet.Cell(rowIdx, 3).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#f1f5f9");

                        rowIdx++;
                    }

                    worksheet.Columns().AdjustToContents();

                    using (var stream = new MemoryStream())
                    {
                        workbook.SaveAs(stream);
                        var content = stream.ToArray();
                        string fileName = $"{templateName}_Template.xlsx";
                        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating demand template Excel file");
                return RedirectToPage(new { id = id, error = "Failed to generate template Excel file" });
            }
        }

        private async Task<int> SaveTemplateInternalAsync(NpgsqlConnection conn, NpgsqlTransaction trans, int templateId, List<ProductGridItem> gridItems, List<Guid> selectedBranchIds, Guid currentUserId)
        {
            // 1. Upsert Header Governance
            if (templateId == 0)
            {
                string code = "TPL-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                string headSql = @"
                    INSERT INTO ""DemandTemplate_Header"" (""TemplateName"", ""TemplateCode"", ""VersionNo"", ""EffectiveFrom"", ""DayType"", ""Status"", ""CreatedBy"")
                    VALUES (@name, @code, 1.0, @eff, @day, 'Draft', @uid) RETURNING ""TemplateId""";
                using (var cmd = new NpgsqlCommand(headSql, conn, trans))
                {
                    cmd.Parameters.AddWithValue("name", Input.TemplateName ?? "Untitled Template");
                    cmd.Parameters.AddWithValue("code", code);
                    cmd.Parameters.AddWithValue("eff", DateTime.Parse(Request.Form["NextEffectiveDate"]));
                    cmd.Parameters.AddWithValue("day", Input.DayType ?? "Weekday");
                    cmd.Parameters.AddWithValue("uid", currentUserId == Guid.Empty ? (object)DBNull.Value : currentUserId);
                    templateId = (int)await cmd.ExecuteScalarAsync();
                }
            }
            else
            {
                string updateSql = "UPDATE \"DemandTemplate_Header\" SET \"TemplateName\" = @name, \"DayType\" = @day, \"EffectiveFrom\" = @eff, \"ModifiedBy\" = @uid, \"ModifiedDate\" = CURRENT_TIMESTAMP WHERE \"TemplateId\" = @id AND \"Status\" != 'Locked'";
                using (var cmd = new NpgsqlCommand(updateSql, conn, trans))
                {
                    cmd.Parameters.AddWithValue("name", Input.TemplateName ?? "Untitled Template");
                    cmd.Parameters.AddWithValue("day", Input.DayType ?? "Weekday");
                    cmd.Parameters.AddWithValue("eff", DateTime.Parse(Request.Form["NextEffectiveDate"]));
                    cmd.Parameters.AddWithValue("uid", currentUserId == Guid.Empty ? (object)DBNull.Value : currentUserId);
                    cmd.Parameters.AddWithValue("id", templateId);
                    await cmd.ExecuteNonQueryAsync();
                }
            }

            // 2. Erase existing mappings & Rewrite Details Matrix (Clean sync strategy)
            string clearSql = "DELETE FROM \"DemandTemplate_Detail\" WHERE \"TemplateId\" = @id";
            using (var cmd = new NpgsqlCommand(clearSql, conn, trans))
            {
                cmd.Parameters.AddWithValue("id", templateId);
                await cmd.ExecuteNonQueryAsync();
            }

            if (gridItems != null && gridItems.Any())
            {
                foreach (var item in gridItems)
                {
                    string detSql = @"
                        INSERT INTO ""DemandTemplate_Detail"" (""TemplateId"", ""ItemId"", ""DefaultQty"", ""MinQty"", ""MaxQty"", ""BufferPercent"", ""IsActive"")
                        VALUES (@tid, @iid, @def, @min, @max, @buf, @act)";
                    using (var cmd = new NpgsqlCommand(detSql, conn, trans))
                    {
                        cmd.Parameters.AddWithValue("tid", templateId);
                        cmd.Parameters.AddWithValue("iid", item.Id);
                        cmd.Parameters.AddWithValue("def", item.DefaultQty);
                        cmd.Parameters.AddWithValue("min", item.MinQty);
                        cmd.Parameters.AddWithValue("max", item.MaxQty);
                        cmd.Parameters.AddWithValue("buf", item.BufferPct);
                        cmd.Parameters.AddWithValue("act", item.IsActive);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
            }

            // 3. Update Branch Applications
            string clearMap = "DELETE FROM \"DemandTemplate_Branch_Map\" WHERE \"TemplateId\" = @id";
            using (var cmd = new NpgsqlCommand(clearMap, conn, trans))
            {
                cmd.Parameters.AddWithValue("id", templateId);
                await cmd.ExecuteNonQueryAsync();
            }

            if (selectedBranchIds != null)
            {
                foreach (var bid in selectedBranchIds)
                {
                    string mapSql = "INSERT INTO \"DemandTemplate_Branch_Map\" (\"TemplateId\", \"BranchId\", \"IsActive\") VALUES (@tid, @bid, true)";
                    using (var cmd = new NpgsqlCommand(mapSql, conn, trans))
                    {
                        cmd.Parameters.AddWithValue("tid", templateId);
                        cmd.Parameters.AddWithValue("bid", bid);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
            }

            return templateId;
        }

        public async Task<IActionResult> OnPostSaveAsync(List<ProductGridItem> gridItems, List<Guid> selectedBranchIds)
        {
            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                
                using (var trans = await conn.BeginTransactionAsync())
                {
                    try
                    {
                        int templateId = await SaveTemplateInternalAsync(conn, trans, Input.TemplateId, gridItems, selectedBranchIds, currentUserId);
                        await trans.CommitAsync();
                        return RedirectToPage(new { id = templateId });
                    }
                    catch (Exception ex)
                    {
                        await trans.RollbackAsync();
                        _logger.LogError(ex, "Error saving template logic");
                        return RedirectToPage(new { error = "Save failed due to system error" });
                    }
                }
            }
        }

        public async Task<JsonResult> OnPostUploadExcelAsync(IFormFile file)
        {
            if (file == null || file.Length == 0)
            {
                return new JsonResult(new { success = false, message = "Please select a valid Excel file." });
            }

            try
            {
                await LoadAvailableItemsAsync();
                var itemsMap = AvailableItems.ToDictionary(i => i.Id);

                var list = new List<ProductGridItem>();

                using (var stream = new MemoryStream())
                {
                    await file.CopyToAsync(stream);
                    using (var workbook = new ClosedXML.Excel.XLWorkbook(stream))
                    {
                        var worksheet = workbook.Worksheet(1);
                        var rows = worksheet.RangeUsed().RowsUsed().Skip(1); // Skip header row

                        foreach (var row in rows)
                        {
                            var idCell = row.Cell(1).Value;
                            if (idCell.IsBlank) continue;

                            if (!int.TryParse(idCell.ToString(), out int itemId))
                            {
                                continue;
                            }

                            // Verify item exists in system
                            if (!itemsMap.TryGetValue(itemId, out var lookupItem))
                            {
                                continue;
                            }

                            // Read numerical cells
                            decimal baseQty = 0;
                            decimal.TryParse(row.Cell(4).Value.ToString(), out baseQty);

                            decimal bufferPct = 0;
                            decimal.TryParse(row.Cell(5).Value.ToString(), out bufferPct);

                            decimal minQty = 0;
                            decimal.TryParse(row.Cell(6).Value.ToString(), out minQty);

                            decimal maxQty = 0;
                            decimal.TryParse(row.Cell(7).Value.ToString(), out maxQty);

                            string activeStr = row.Cell(8).Value.ToString()?.Trim();
                            bool isActive = true;
                            if (!string.IsNullOrEmpty(activeStr))
                            {
                                isActive = !string.Equals(activeStr, "false", StringComparison.OrdinalIgnoreCase) && 
                                           !string.Equals(activeStr, "no", StringComparison.OrdinalIgnoreCase) && 
                                           !string.Equals(activeStr, "0", StringComparison.OrdinalIgnoreCase);
                            }

                            if (baseQty > 0)
                            {
                                list.Add(new ProductGridItem
                                {
                                    Id = itemId,
                                    Name = lookupItem.Name,
                                    Category = lookupItem.Category,
                                    Uom = "PCS",
                                    DefaultQty = baseQty,
                                    BufferPct = bufferPct,
                                    MinQty = minQty,
                                    MaxQty = maxQty,
                                    IsActive = isActive
                                });
                            }
                        }
                    }
                }

                if (list.Count == 0)
                {
                    return new JsonResult(new { success = false, message = "No valid product rows with quantities were found in the Excel sheet." });
                }

                return new JsonResult(new { success = true, data = list });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading and parsing Excel demand template");
                return new JsonResult(new { success = false, message = "Error processing file: " + ex.Message });
            }
        }

        public async Task<IActionResult> OnPostLockAsync(List<ProductGridItem> gridItems, List<Guid> selectedBranchIds)
        {
            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                using (var trans = await conn.BeginTransactionAsync())
                {
                    try
                    {
                        int templateId = Input.TemplateId;

                        // 1. Save all pending changes first
                        templateId = await SaveTemplateInternalAsync(conn, trans, templateId, gridItems, selectedBranchIds, currentUserId);

                        // 2. Lock the template in the header
                        string lockSql = "UPDATE \"DemandTemplate_Header\" SET \"Status\" = 'Locked', \"IsLocked\" = true, \"ModifiedBy\" = @uid, \"ModifiedDate\" = CURRENT_TIMESTAMP WHERE \"TemplateId\" = @id";
                        using (var cmd = new NpgsqlCommand(lockSql, conn, trans))
                        {
                            cmd.Parameters.AddWithValue("uid", currentUserId == Guid.Empty ? (object)DBNull.Value : currentUserId);
                            cmd.Parameters.AddWithValue("id", templateId);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        // 3. Deactivate other active templates for all target branches
                        if (selectedBranchIds != null && selectedBranchIds.Any())
                        {
                            foreach (var bid in selectedBranchIds)
                            {
                                string deactivateSql = "UPDATE \"DemandTemplate_Branch_Map\" SET \"IsActive\" = false WHERE \"BranchId\" = @bid AND \"TemplateId\" != @tid";
                                using (var cmd = new NpgsqlCommand(deactivateSql, conn, trans))
                                {
                                    cmd.Parameters.AddWithValue("bid", bid);
                                    cmd.Parameters.AddWithValue("tid", templateId);
                                    await cmd.ExecuteNonQueryAsync();
                                }
                            }
                        }

                        await trans.CommitAsync();
                        return RedirectToPage(new { id = templateId });
                    }
                    catch (Exception ex)
                    {
                        await trans.RollbackAsync();
                        _logger.LogError(ex, "Error locking template");
                        return RedirectToPage(new { error = "Locking failed due to system error" });
                    }
                }
            }
        }

        public async Task<IActionResult> OnPostNewVersionAsync(bool isMajor)
        {
            // Fully duplicates the existing Header + Grid + Branch configuration to form a new Branch Version draft.
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                using (var trans = await conn.BeginTransactionAsync())
                {
                    try
                    {
                        decimal currentVer = 1.0m;
                        string curSql = "SELECT \"VersionNo\" FROM \"DemandTemplate_Header\" WHERE \"TemplateId\" = @id";
                        using(var cmd = new NpgsqlCommand(curSql, conn, trans)) {
                            cmd.Parameters.AddWithValue("id", Input.TemplateId);
                            var res = await cmd.ExecuteScalarAsync();
                            if (res != null) currentVer = (decimal)res;
                        }

                        Guid userId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uidInner) ? uidInner : Guid.Empty;
                        decimal nextVer = isMajor ? Math.Floor(currentVer) + 1.0m : currentVer + 0.1m;

                        string code = "TPL-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                        string cloneHead = @"
                            INSERT INTO ""DemandTemplate_Header"" (""TemplateName"", ""TemplateCode"", ""VersionNo"", ""ParentTemplateId"", ""EffectiveFrom"", ""DayType"", ""Status"", ""CreatedBy"")
                            SELECT ""TemplateName"", @code, @next, @id, ""EffectiveFrom"", ""DayType"", 'Draft', @uid
                            FROM ""DemandTemplate_Header"" WHERE ""TemplateId"" = @id
                            RETURNING ""TemplateId""";
                        
                        int newId;
                        using(var cmd = new NpgsqlCommand(cloneHead, conn, trans)) {
                            cmd.Parameters.AddWithValue("code", code);
                            cmd.Parameters.AddWithValue("next", nextVer);
                            cmd.Parameters.AddWithValue("uid", userId == Guid.Empty ? (object)DBNull.Value : userId);
                            cmd.Parameters.AddWithValue("id", Input.TemplateId);
                            newId = (int)await cmd.ExecuteScalarAsync();
                        }

                        // Duplicate Products Grid
                        string cloneDet = @"
                            INSERT INTO ""DemandTemplate_Detail"" (""TemplateId"", ""ItemId"", ""DefaultQty"", ""MinQty"", ""MaxQty"", ""BufferPercent"", ""IsActive"")
                            SELECT @newId, ""ItemId"", ""DefaultQty"", ""MinQty"", ""MaxQty"", ""BufferPercent"", ""IsActive""
                            FROM ""DemandTemplate_Detail"" WHERE ""TemplateId"" = @id";
                        using(var cmd = new NpgsqlCommand(cloneDet, conn, trans)) {
                            cmd.Parameters.AddWithValue("newId", newId);
                            cmd.Parameters.AddWithValue("id", Input.TemplateId);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        // Duplicate Target Selection
                        string cloneMap = @"
                            INSERT INTO ""DemandTemplate_Branch_Map"" (""TemplateId"", ""BranchId"", ""IsActive"")
                            SELECT @newId, ""BranchId"", ""IsActive""
                            FROM ""DemandTemplate_Branch_Map"" WHERE ""TemplateId"" = @id";
                        using(var cmd = new NpgsqlCommand(cloneMap, conn, trans)) {
                            cmd.Parameters.AddWithValue("newId", newId);
                            cmd.Parameters.AddWithValue("id", Input.TemplateId);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        await trans.CommitAsync();
                        return RedirectToPage(new { id = newId });
                    }
                    catch (Exception ex)
                    {
                        await trans.RollbackAsync();
                        _logger.LogError(ex, "Versioning cloning failed system constraints.");
                        return Page();
                    }
                }
            }
        }

        private async Task LoadAvailableBranchesAsync()
        {
            AvailableBranches.Clear();
            SelectedBranches.Clear();
            try {
                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();
                    
                    var companyId = GetCompanyId();
                    if (companyId == Guid.Empty) return;

                    // Maps available physical branches from tblbranchmaster
                    string sql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName"" LIMIT 200";
                    using (var cmd = new NpgsqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                AvailableBranches.Add(new BranchModel 
                                { 
                                    TenantId = (Guid)reader["TenantId"], 
                                    Name = reader["BranchName"].ToString() 
                                });
                            }
                        }
                    }
                }
            } catch (Exception ex) {
                _logger.LogError(ex, "Failed to load branches from tblbranchmaster");
                AvailableBranches.Add(new BranchModel { TenantId = Guid.NewGuid(), Name = "Sample Branch HQ" });
            }
        }

        private async Task LoadAvailableItemsAsync()
        {
            AvailableItems.Clear();
            try {
                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();
                    // Load real product catalog to ensure strict foreign key alignment
                    string sql = @"
                        SELECT i.itemid, i.itemname, COALESCE(c.category, 'General') 
                        FROM tblitems i 
                        LEFT JOIN tblcategory c ON i.categoryid = c.categoryid 
                        ORDER BY i.itemid ASC
                        LIMIT 5000";
                    using (var cmd = new NpgsqlCommand(sql, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            AvailableItems.Add(new ProductLookupItem 
                            { 
                                Id = reader.GetInt32(0), 
                                Name = reader.GetString(1),
                                Category = reader.GetString(2)
                            });
                        }
                    }
                }
            } catch (Exception ex) {
                _logger.LogError(ex, "Failed to load true internal items lookup");
                AvailableItems.Add(new ProductLookupItem { Id = 1, Name = "Fallback Item", Category = "General" });
            }
        }

        private async Task LoadTemplateDataAsync(int id)
        {
            try {
                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();
                    
                    // Header Loading
                    string hSql = "SELECT \"TemplateName\", \"DayType\", \"EffectiveFrom\", \"VersionNo\", \"Status\" FROM \"DemandTemplate_Header\" WHERE \"TemplateId\" = @id";
                    using (var cmd = new NpgsqlCommand(hSql, conn))
                    {
                        cmd.Parameters.AddWithValue("id", id);
                        using (var readerH = await cmd.ExecuteReaderAsync())
                        {
                            if (await readerH.ReadAsync())
                            {
                                Input.TemplateName = readerH.GetString(0);
                                Input.DayType = readerH.GetString(1);
                                NextEffectiveDate = readerH.GetDateTime(2).ToString("yyyy-MM-dd");
                                CurrentVersion = readerH.GetDecimal(3).ToString("0.0");
                                TemplateStatus = readerH.GetString(4);
                            }
                        }
                    }

                    // Product Matrix Query Sync
                    Products.Clear();
                    string dSql = @"
                        SELECT i.itemid, i.itemname, COALESCE(c.category, 'General'), d.""DefaultQty"", d.""MinQty"", d.""MaxQty"", d.""BufferPercent"", d.""IsActive""
                        FROM ""DemandTemplate_Detail"" d
                        JOIN tblitems i ON d.""ItemId"" = i.itemid
                        LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                        WHERE d.""TemplateId"" = @id";
                    using (var cmd = new NpgsqlCommand(dSql, conn))
                    {
                        cmd.Parameters.AddWithValue("id", id);
                        using (var readerD = await cmd.ExecuteReaderAsync())
                        {
                            while (await readerD.ReadAsync())
                            {
                                Products.Add(new ProductGridItem {
                                    Id = readerD.GetInt32(0),
                                    Name = readerD.GetString(1),
                                    Category = readerD.GetString(2),
                                    Uom = "PCS",
                                    DefaultQty = readerD.GetDecimal(3),
                                    MinQty = readerD.GetDecimal(4),
                                    MaxQty = readerD.GetDecimal(5),
                                    BufferPct = readerD.GetDecimal(6),
                                    IsActive = readerD.GetBoolean(7)
                                });
                            }
                        }
                    }

                    // Selected Application Targets Hook Check
                    string bSql = "SELECT \"BranchId\" FROM \"DemandTemplate_Branch_Map\" WHERE \"TemplateId\" = @id AND \"IsActive\" = true";
                    using (var cmd = new NpgsqlCommand(bSql, conn))
                    {
                        cmd.Parameters.AddWithValue("id", id);
                        using (var rdr = await cmd.ExecuteReaderAsync())
                        {
                            var selectedIds = new List<Guid>();
                            while (await rdr.ReadAsync()) selectedIds.Add(rdr.GetGuid(0));
                            
                            foreach(var item in AvailableBranches.Where(x => selectedIds.Contains(x.TenantId)).ToList())
                            {
                                SelectedBranches.Add(item);
                                AvailableBranches.Remove(item);
                            }
                        }
                    }
                }
            } catch (Exception ex) { 
                _logger.LogError(ex, "Failed to load DemandTemplate details!");
            }
        }

        public class ProductGridItem
        {
            public int Id { get; set; }
            public string Category { get; set; }
            public string Name { get; set; }
            public string Uom { get; set; }
            public decimal DefaultQty { get; set; }
            public decimal MinQty { get; set; }
            public decimal MaxQty { get; set; }
            public decimal BufferPct { get; set; }
            public decimal FinalQty => DefaultQty + (DefaultQty * (BufferPct / 100m));
            public bool IsActive { get; set; }
        }

        public class TemplateInput
        {
            public int TemplateId { get; set; }
            public string TemplateName { get; set; }
            public string DayType { get; set; }
        }

        public class ProductLookupItem
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Category { get; set; }
        }

        public class BranchModel
        {
            public Guid TenantId { get; set; }
            public string Name { get; set; }
        }
    }
}
