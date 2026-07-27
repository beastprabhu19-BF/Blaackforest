using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Npgsql;
using System.Text.Json;
using BigBakeryERP.Services;
using ExcelDataReader;
using System.Data;

namespace BigBakeryERP.Pages
{
    public class FrozenMapping_MasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<FrozenMapping_MasterModel> _logger;
        private readonly IPermissionService _permissionService;

        public FrozenMapping_MasterModel(IConfiguration configuration, ILogger<FrozenMapping_MasterModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
        }

        public List<SelectListItem> Categories { get; set; } = new List<SelectListItem>();
        public List<MappingRow> ExistingMappings { get; set; } = new List<MappingRow>();
        
        [BindProperty]
        public IFormFile UploadFile { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/FrozenMapping_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await InitializeSchemaAsync();
            await LoadCategoriesAsync();
            await LoadMappingsAsync();

            return Page();
        }

        private async Task InitializeSchemaAsync()
        {
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"
                CREATE TABLE IF NOT EXISTS public.tblfrozenfgmapping (
                    ""MappingId"" SERIAL PRIMARY KEY,
                    ""FrozenCategoryId"" INTEGER,
                    ""OtherCategoryId"" INTEGER,
                    ""FrozenItemId"" INTEGER NOT NULL,
                    ""FGItemId"" INTEGER NOT NULL,
                    ""Quantity"" NUMERIC(18, 4) DEFAULT 1,
                    ""IsActive"" BOOLEAN DEFAULT TRUE,
                    ""CompanyId"" UUID,
                    ""ProductionId"" UUID,
                    ""CreatedDate"" TIMESTAMP DEFAULT NOW()
                );";
            using var cmd = new NpgsqlCommand(sql, con);
            await cmd.ExecuteNonQueryAsync();

            // Migration: Ensure IsActive column exists
            const string alterSql = @"ALTER TABLE public.tblfrozenfgmapping ADD COLUMN IF NOT EXISTS ""IsActive"" BOOLEAN DEFAULT TRUE;";
            using var cmdAlter = new NpgsqlCommand(alterSql, con);
            await cmdAlter.ExecuteNonQueryAsync();
        }

        private async Task LoadCategoriesAsync()
        {
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY ""category""";
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Categories.Add(new SelectListItem
                {
                    Value = reader[0].ToString(),
                    Text = reader[1].ToString()
                });
            }
        }

        private async Task LoadMappingsAsync()
        {
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"
                SELECT 
                    m.""MappingId"",
                    cf.""category"" as FrozenCategory,
                    if.""itemname"" as FrozenItem,
                    co.""category"" as FGCategory,
                    ig.""itemname"" as FGItem,
                    m.""Quantity"",
                    m.""IsActive""
                FROM public.tblfrozenfgmapping m
                LEFT JOIN public.tblcategory cf ON m.""FrozenCategoryId"" = cf.""categoryid""
                LEFT JOIN public.tblcategory co ON m.""OtherCategoryId"" = co.""categoryid""
                JOIN public.tblitems if ON m.""FrozenItemId"" = if.""itemid""
                JOIN public.tblitems ig ON m.""FGItemId"" = ig.""itemid""
                WHERE m.""CompanyId"" = @CompanyId
                ORDER BY m.""CreatedDate"" DESC";

            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                ExistingMappings.Add(new MappingRow
                {
                    MappingId = reader.GetInt32(0),
                    FrozenCategory = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    FrozenItem = reader.GetString(2),
                    FGCategory = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    FGItem = reader.GetString(4),
                    Quantity = reader.GetDecimal(5),
                    IsActive = reader.IsDBNull(6) || reader.GetBoolean(6)
                });
            }
        }

        public async Task<JsonResult> OnGetItemsByCategoryAsync(int categoryId)
        {
            var items = new List<SelectListItem>();
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"SELECT ""itemid"", ""itemname"" FROM public.tblitems WHERE ""categoryid"" = @CatId AND ""CompanyId"" = @CompId ORDER BY ""itemname""";
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CatId", categoryId);
            cmd.Parameters.AddWithValue("@CompId", GetCompanyId());

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                items.Add(new SelectListItem { Value = reader[0].ToString(), Text = reader[1].ToString() });
            }
            return new JsonResult(items);
        }

        public async Task<IActionResult> OnGetDownloadTemplateAsync()
        {
            var csv = "FrozenItemName,FGItemName,Quantity\r\nFrozen Item 1,Finished Good 1,1\r\nFrozen Item 2,Finished Good 2,0.5";
            var bytes = System.Text.Encoding.UTF8.GetBytes(csv);
            await Task.CompletedTask;
            return File(bytes, "text/csv", "FrozenToFGMapping_Template.csv");
        }

        public async Task<IActionResult> OnPostBulkUploadAsync()
        {
            if (UploadFile == null || UploadFile.Length == 0)
            {
                TempData["ErrorMessage"] = "Please select an Excel file.";
                return RedirectToPage();
            }

            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            try
            {
                var companyId = GetCompanyId();
                var prodId = await GetProductionIdAsync();

                // Load all items into a dictionary for fast lookup
                var itemLookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var catLookup = new Dictionary<int, int>();

                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    using var cmd = new NpgsqlCommand(@"SELECT ""itemid"", ""itemname"", ""categoryid"" FROM public.tblitems WHERE ""CompanyId"" = @CompId", con);
                    cmd.Parameters.AddWithValue("@CompId", companyId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        string name = reader.GetString(1).Trim();
                        int id = reader.GetInt32(0);
                        int catId = reader.GetInt32(2);
                        itemLookup[name] = id;
                        catLookup[id] = catId;
                    }
                }

                int successCount = 0;
                int errorCount = 0;
                var errors = new List<string>();

                using (var stream = UploadFile.OpenReadStream())
                using (var reader = ExcelReaderFactory.CreateReader(stream))
                {
                    var result = reader.AsDataSet(new ExcelDataSetConfiguration()
                    {
                        ConfigureDataTable = (_) => new ExcelDataTableConfiguration() { UseHeaderRow = true }
                    });

                    if (result.Tables.Count == 0) throw new Exception("No worksheets found in Excel file.");
                    var table = result.Tables[0];

                    foreach (DataRow row in table.Rows)
                    {
                        string frozenName = row["FrozenItemName"]?.ToString()?.Trim();
                        string fgName = row["FGItemName"]?.ToString()?.Trim();
                        decimal qty = 0;
                        
                        if (string.IsNullOrEmpty(frozenName) || string.IsNullOrEmpty(fgName)) continue;

                        if (!decimal.TryParse(row["Quantity"]?.ToString(), out qty) || qty <= 0)
                        {
                            errors.Add($"Invalid quantity for {frozenName} -> {fgName}");
                            errorCount++;
                            continue;
                        }

                        if (itemLookup.TryGetValue(frozenName, out int frozenId) && itemLookup.TryGetValue(fgName, out int fgId))
                        {
                            await SaveMappingInternalAsync(frozenId, frozenId != 0 ? catLookup[frozenId] : 0, fgId, fgId != 0 ? catLookup[fgId] : 0, qty, true, companyId, prodId);
                            successCount++;
                        }
                        else
                        {
                            errorCount++;
                            if (!itemLookup.ContainsKey(frozenName)) errors.Add($"Frozen Item not found: {frozenName}");
                            if (!itemLookup.ContainsKey(fgName)) errors.Add($"FG Item not found: {fgName}");
                        }
                    }
                }

                TempData["SuccessMessage"] = $"Bulk upload complete. {successCount} mappings created.";
                if (errorCount > 0)
                {
                    TempData["ErrorMessage"] = $"Errors in {errorCount} rows: {string.Join(", ", errors.Distinct().Take(5))}";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Bulk upload failed");
                TempData["ErrorMessage"] = "Upload failed: " + ex.Message;
            }

            return RedirectToPage();
        }

        private async Task SaveMappingInternalAsync(int frozenId, int frozenCatId, int fgId, int fgCatId, decimal quantity, bool isActive, Guid companyId, Guid prodId)
        {
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"
                INSERT INTO public.tblfrozenfgmapping 
                (""FrozenCategoryId"", ""FrozenItemId"", ""OtherCategoryId"", ""FGItemId"", ""Quantity"", ""IsActive"", ""CompanyId"", ""ProductionId"")
                VALUES (@FCat, @FItem, @OCat, @FGItem, @Qty, @Active, @CompId, @ProdId)";

            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@FCat", frozenCatId);
            cmd.Parameters.AddWithValue("@FItem", frozenId);
            cmd.Parameters.AddWithValue("@OCat", fgCatId);
            cmd.Parameters.AddWithValue("@FGItem", fgId);
            cmd.Parameters.AddWithValue("@Qty", quantity);
            cmd.Parameters.AddWithValue("@Active", isActive);
            cmd.Parameters.AddWithValue("@CompId", companyId);
            cmd.Parameters.AddWithValue("@ProdId", prodId);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<JsonResult> OnPostSaveMappingAsync(int frozenCatId, int frozenItemId, int fgCatId, int fgItemId, decimal quantity, bool isActive)
        {
            if (!await _permissionService.CanAddAsync(User, "/FrozenMapping_Master"))
                return new JsonResult(new { success = false, message = "Permission denied." });

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    INSERT INTO public.tblfrozenfgmapping 
                    (""FrozenCategoryId"", ""FrozenItemId"", ""OtherCategoryId"", ""FGItemId"", ""Quantity"", ""IsActive"", ""CompanyId"", ""ProductionId"")
                    VALUES (@FCat, @FItem, @OCat, @FGItem, @Qty, @Active, @CompId, @ProdId)";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@FCat", frozenCatId);
                cmd.Parameters.AddWithValue("@FItem", frozenItemId);
                cmd.Parameters.AddWithValue("@OCat", fgCatId);
                cmd.Parameters.AddWithValue("@FGItem", fgItemId);
                cmd.Parameters.AddWithValue("@Qty", quantity);
                cmd.Parameters.AddWithValue("@Active", isActive);
                cmd.Parameters.AddWithValue("@CompId", GetCompanyId());
                cmd.Parameters.AddWithValue("@ProdId", await GetProductionIdAsync());

                await cmd.ExecuteNonQueryAsync();
                return new JsonResult(new { success = true, message = "Mapping saved successfully!" });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public async Task<JsonResult> OnPostDeleteMappingAsync(int mappingId)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/FrozenMapping_Master"))
                return new JsonResult(new { success = false, message = "Permission denied." });

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var cmd = new NpgsqlCommand(@"DELETE FROM public.tblfrozenfgmapping WHERE ""MappingId"" = @Id", con);
            cmd.Parameters.AddWithValue("@Id", mappingId);
            await cmd.ExecuteNonQueryAsync();
            return new JsonResult(new { success = true, message = "Deleted successfully." });
        }

        private Guid GetCompanyId() => Guid.TryParse(User.FindFirst("CompanyId")?.Value, out var g) ? g : Guid.Empty;

        private async Task<Guid> GetProductionIdAsync()
        {
            // First try claim
            var prodIdClaim = User.FindFirst("ProductionId")?.Value;
            if (Guid.TryParse(prodIdClaim, out var g)) return g;

            // Otherwise fetch from tblbranchmaster via TenantId
            var tenantId = Guid.TryParse(User.FindFirst("TenantId")?.Value, out var t) ? t : Guid.Empty;
            if (tenantId == Guid.Empty) return Guid.Empty;

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var cmd = new NpgsqlCommand(@"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid", con);
            cmd.Parameters.AddWithValue("@tid", tenantId);
            var res = await cmd.ExecuteScalarAsync();
            return res != null && res != DBNull.Value ? (Guid)res : Guid.Empty;
        }

        public class MappingRow
        {
            public int MappingId { get; set; }
            public string FrozenCategory { get; set; }
            public string FrozenItem { get; set; }
            public string FGCategory { get; set; }
            public string FGItem { get; set; }
            public decimal Quantity { get; set; }
            public bool IsActive { get; set; } = true;
        }
    }
}
