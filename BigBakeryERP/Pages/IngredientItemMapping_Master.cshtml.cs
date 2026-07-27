using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class IngredientItemMapping_MasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IngredientItemMapping_MasterModel> _logger;
        private readonly IPermissionService _permissionService;

        public IngredientItemMapping_MasterModel(IConfiguration configuration, ILogger<IngredientItemMapping_MasterModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _permissionService = permissionService;
        }

        public List<SelectListItem> IngredientCategories { get; set; } = new();
        public List<SelectListItem> ItemCategories { get; set; } = new();
        public List<MappingRow> ExistingMappings { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            // Verify permission
            if (!await _permissionService.CanViewAsync(User, "/IngredientItemMapping_Master"))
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
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    CREATE TABLE IF NOT EXISTS public.tblstoreshopitemmapping (
                        ""MappingId"" SERIAL PRIMARY KEY,
                        ""IngredientId"" INTEGER NOT NULL,
                        ""ItemId"" INTEGER NOT NULL,
                        ""CompanyId"" UUID,
                        ""CreatedDate"" TIMESTAMP DEFAULT NOW()
                    );";
                using var cmd = new NpgsqlCommand(sql, con);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error initializing tblstoreshopitemmapping schema.");
            }
        }

        private async Task LoadCategoriesAsync()
        {
            var companyId = GetCompanyId();
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Load Ingredient Categories
            const string ingCatSql = @"
                SELECT ""IngCatID"", ""IngreCategory"" 
                FROM public.tblingridentscategory 
                WHERE ""CompanyId"" = @CompanyId 
                ORDER BY ""IngreCategory""";
            using (var cmd = new NpgsqlCommand(ingCatSql, con))
            {
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    IngredientCategories.Add(new SelectListItem
                    {
                        Value = reader[0].ToString(),
                        Text = reader[1].ToString()
                    });
                }
            }

            // Load Finished Item Categories
            const string itemCatSql = @"
                SELECT ""categoryid"", ""category"" 
                FROM public.tblcategory 
                WHERE ""CompanyId"" = @CompanyId 
                ORDER BY ""category""";
            using (var cmd = new NpgsqlCommand(itemCatSql, con))
            {
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ItemCategories.Add(new SelectListItem
                    {
                        Value = reader[0].ToString(),
                        Text = reader[1].ToString()
                    });
                }
            }
        }

        private async Task LoadMappingsAsync()
        {
            var companyId = GetCompanyId();
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"
                SELECT 
                    m.""MappingId"",
                    ic.""IngreCategory"" as IngredientCategory,
                    ing.""IngredientName"" as IngredientName,
                    c.""category"" as ItemCategory,
                    itm.""itemname"" as ItemName
                FROM public.tblstoreshopitemmapping m
                JOIN public.tblingridents ing ON m.""IngredientId"" = ing.""IngridID""
                LEFT JOIN public.tblingridentscategory ic ON ing.""IngCatID"" = ic.""IngCatID""
                JOIN public.tblitems itm ON m.""ItemId"" = itm.""itemid""
                LEFT JOIN public.tblcategory c ON itm.""categoryid"" = c.""categoryid""
                WHERE m.""CompanyId"" = @CompanyId
                ORDER BY m.""CreatedDate"" DESC";

            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                ExistingMappings.Add(new MappingRow
                {
                    MappingId = reader.GetInt32(0),
                    IngredientCategory = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    IngredientName = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    ItemCategory = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    ItemName = reader.IsDBNull(4) ? "" : reader.GetString(4)
                });
            }
        }

        public async Task<JsonResult> OnGetIngredientsByCategoryAsync(int categoryId)
        {
            var items = new List<SelectListItem>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT ""IngridID"", ""IngredientName"" 
                    FROM public.tblingridents 
                    WHERE ""IngCatID"" = @CatId AND ""CompanyId"" = @CompId 
                    ORDER BY ""IngredientName""";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CatId", categoryId);
                cmd.Parameters.AddWithValue("@CompId", GetCompanyId());

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new SelectListItem 
                    { 
                        Value = reader[0].ToString(), 
                        Text = reader[1].ToString() 
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting ingredients by category.");
            }
            return new JsonResult(items);
        }

        public async Task<JsonResult> OnGetItemsByCategoryAsync(int categoryId)
        {
            var items = new List<SelectListItem>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT ""itemid"", ""itemname"" 
                    FROM public.tblitems 
                    WHERE ""categoryid"" = @CatId AND ""CompanyId"" = @CompId 
                    ORDER BY ""itemname""";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CatId", categoryId);
                cmd.Parameters.AddWithValue("@CompId", GetCompanyId());

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new SelectListItem 
                    { 
                        Value = reader[0].ToString(), 
                        Text = reader[1].ToString() 
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting items by category.");
            }
            return new JsonResult(items);
        }

        public async Task<JsonResult> OnPostSaveMappingAsync(int ingredientId, int itemId)
        {
            if (!await _permissionService.CanAddAsync(User, "/IngredientItemMapping_Master"))
            {
                return new JsonResult(new { success = false, message = "Permission denied." });
            }

            var companyId = GetCompanyId();
            if (ingredientId <= 0 || itemId <= 0)
            {
                return new JsonResult(new { success = false, message = "Invalid ingredient or finished item selected." });
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Check duplicate mapping
                const string checkSql = @"
                    SELECT COUNT(1) 
                    FROM public.tblstoreshopitemmapping 
                    WHERE ""IngredientId"" = @IngId AND ""CompanyId"" = @CompId";
                using (var checkCmd = new NpgsqlCommand(checkSql, con))
                {
                    checkCmd.Parameters.AddWithValue("@IngId", ingredientId);
                    checkCmd.Parameters.AddWithValue("@CompId", companyId);
                    var count = Convert.ToInt32(await checkCmd.ExecuteScalarAsync());
                    if (count > 0)
                    {
                        return new JsonResult(new { success = false, message = "This ingredient is already mapped to a finished item." });
                    }
                }

                // Insert mapping
                const string insertSql = @"
                    INSERT INTO public.tblstoreshopitemmapping (""IngredientId"", ""ItemId"", ""CompanyId"")
                    VALUES (@IngId, @ItemId, @CompId)";
                using (var insertCmd = new NpgsqlCommand(insertSql, con))
                {
                    insertCmd.Parameters.AddWithValue("@IngId", ingredientId);
                    insertCmd.Parameters.AddWithValue("@ItemId", itemId);
                    insertCmd.Parameters.AddWithValue("@CompId", companyId);
                    await insertCmd.ExecuteNonQueryAsync();
                }

                return new JsonResult(new { success = true, message = "Mapping saved successfully!" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving mapping in tblstoreshopitemmapping.");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public async Task<JsonResult> OnPostDeleteMappingAsync(int mappingId)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/IngredientItemMapping_Master"))
            {
                return new JsonResult(new { success = false, message = "Permission denied." });
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                using var cmd = new NpgsqlCommand(@"DELETE FROM public.tblstoreshopitemmapping WHERE ""MappingId"" = @Id", con);
                cmd.Parameters.AddWithValue("@Id", mappingId);
                await cmd.ExecuteNonQueryAsync();
                return new JsonResult(new { success = true, message = "Mapping deleted successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting mapping ID: {MappingId}", mappingId);
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        private Guid GetCompanyId() => Guid.TryParse(User.FindFirst("CompanyId")?.Value, out var g) ? g : Guid.Empty;

        public class MappingRow
        {
            public int MappingId { get; set; }
            public string IngredientCategory { get; set; } = string.Empty;
            public string IngredientName { get; set; } = string.Empty;
            public string ItemCategory { get; set; } = string.Empty;
            public string ItemName { get; set; } = string.Empty;
        }
    }
}
