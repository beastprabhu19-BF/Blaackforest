using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services; // For ITenantAccessor
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    // Simple DTO for listing recipe items in the page table
    public class RecipeItem
    {
        public int ItemId { get; set; }
        public string ItemName { get; set; } = string.Empty;
    }

    // Header data for the recipe view modal
    public class RecipeHeaderView
    {
        public string ItemName { get; set; } = string.Empty;
        public decimal PerQty { get; set; }
    }

    // Row detail for the recipe view modal
    public class RecipeDetailView
    {
        public string RawName { get; set; } = string.Empty;
        public decimal RecQty { get; set; }
        public string Uom { get; set; } = string.Empty;
        public decimal LastPurRate { get; set; }
    }

    // Entire view model returned for the recipe modal
    public class RecipeViewModel
    {
        public RecipeHeaderView Header { get; set; } = new RecipeHeaderView();
        public List<RecipeDetailView> Details { get; set; } = new List<RecipeDetailView>();
    }

    public class RecipeSettingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<RecipeSettingModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanView { get; set; }
        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }

        // Holds the list for the table in the Razor page
        public List<RecipeItem> RecipeItems { get; set; } = new List<RecipeItem>();

        public RecipeSettingModel(
            IConfiguration configuration,
            ILogger<RecipeSettingModel> logger,
            ITenantAccessor tenantAccessor,
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")
                ?? throw new ArgumentNullException(nameof(configuration), "Connection string 'MainDb' not found.");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }

            _logger.LogWarning("Could not get CompanyId from Claims - returning Guid.Empty.");
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/RecipeSetting_Production");
            var isAdmin = User.IsInRole("Admin");

            _logger.LogInformation("OnGetAsync: User={User}, CanView={CanView}, IsAdmin={IsAdmin}", 
                User.Identity?.Name, CanView, isAdmin);

            if (!isAdmin && !CanView)
            {
                _logger.LogWarning("Access Denied: CanView={CanView}, IsAdmin={IsAdmin}", CanView, isAdmin);
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/RecipeSetting_Production");
            CanEdit = await _permissionService.CanEditAsync(User, "/RecipeSetting_Production");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/RecipeSetting_Production");

            var companyId = GetCompanyId();
            _logger.LogInformation("OnGetAsync: Retrieved CompanyId={CompanyId}", companyId);

            if (companyId == Guid.Empty)
            {
                _logger.LogWarning("OnGetAsync: CompanyId is Guid.Empty, skipping data load.");
                return Page();
            }

            await LoadSavedRecipesAsync(companyId);
            _logger.LogInformation("OnGetAsync: Loaded {Count} recipes.", RecipeItems.Count);

            return Page();
        }

        /// <summary>
        /// Loads items that have recipe settings for the given company.
        /// </summary>
        private async Task LoadSavedRecipesAsync(Guid companyId)
        {
            const string sql = @"
                SELECT i.""itemid"", i.""itemname""
                FROM public.tblrecipesetting rs
                JOIN public.tblitems i ON rs.""itemid"" = i.""itemid""
                WHERE rs.""CompanyId"" = @CompanyId
                ORDER BY i.""itemname"";";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    RecipeItems.Add(new RecipeItem
                    {
                        ItemId = reader.GetInt32(0),
                        ItemName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading saved recipes for Recipe Setting page.");
            }
        }

        /// <summary>
        /// Delete recipe by ItemId (deletes child trans rows first then master row) and returns JSON result.
        /// </summary>
        public async Task<JsonResult> OnPostDeleteAsync(int itemId)
        {
            var isAdmin = User.IsInRole("Admin");
            var canDelete = await _permissionService.CanDeleteAsync(User, "/RecipeSetting_Production");

            if (!isAdmin && !canDelete)
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to delete recipes." });

            if (itemId <= 0)
            {
                return new JsonResult(new { success = false, message = "Invalid Item ID." });
            }

            _logger.LogInformation("Attempting to delete recipe for ItemId: {ItemId}", itemId);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                // 1) find recipesettingid for the item
                int recipeSettingId = 0;
                const string findSql = @"
                    SELECT recipesettingid
                    FROM public.tblrecipesetting
                    WHERE itemid = @ItemId
                    LIMIT 1;";

                await using (var findCmd = new NpgsqlCommand(findSql, con, transaction))
                {
                    findCmd.Parameters.AddWithValue("@ItemId", itemId);
                    var result = await findCmd.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value)
                    {
                        recipeSettingId = Convert.ToInt32(result);
                    }
                }

                if (recipeSettingId == 0)
                {
                    _logger.LogWarning("Delete failed: No recipe found for ItemId: {ItemId}", itemId);
                    return new JsonResult(new { success = false, message = "No recipe found for this item." });
                }

                // 2) delete from transaction/child table
                const string deleteTransSql = @"
                    DELETE FROM public.tbltransrecipesetting
                    WHERE recipesettingid = @RecipeSettingId;";

                await using (var transCmd = new NpgsqlCommand(deleteTransSql, con, transaction))
                {
                    transCmd.Parameters.AddWithValue("@RecipeSettingId", recipeSettingId);
                    await transCmd.ExecuteNonQueryAsync();
                }

                // 3) delete master row
                const string deleteMasterSql = @"
                    DELETE FROM public.tblrecipesetting
                    WHERE recipesettingid = @RecipeSettingId;";

                int rowsAffected;
                await using (var masterCmd = new NpgsqlCommand(deleteMasterSql, con, transaction))
                {
                    masterCmd.Parameters.AddWithValue("@RecipeSettingId", recipeSettingId);
                    rowsAffected = await masterCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();

                _logger.LogInformation("Successfully deleted recipe (RecipesettingId: {RecipeSettingId}) for ItemId: {ItemId}. Rows affected in master: {RowsAffected}",
                    recipeSettingId, itemId, rowsAffected);

                return new JsonResult(new { success = true, message = "Recipe deleted successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting recipe for ItemId: {ItemId}", itemId);
                return new JsonResult(new { success = false, message = "An error occurred while deleting the recipe." });
            }
        }

        /// <summary>
        /// Returns recipe header + details for a given ItemId (used by AJAX view modal).
        /// </summary>
        /// <summary>
        /// Returns recipe header + details for a given ItemId (used by AJAX view modal).
        /// </summary>
        public async Task<JsonResult> OnGetViewDetailsAsync(int itemId)
        {
            // --- ✅ NEW LOG ---
            _logger.LogInformation("OnGetViewDetailsAsync called for ItemId: {ItemId}", itemId);

            var isAdmin = User.IsInRole("Admin");
            var canView = await _permissionService.CanViewAsync(User, "/RecipeSetting_Production");

            if (itemId <= 0 || (!isAdmin && !canView))
            {
                _logger.LogWarning("Invalid ItemId ({ItemId}) or unauthorized access received. (Admin={IsAdmin}, CanView={CanView})", itemId, isAdmin, canView);
                return new JsonResult(new { success = false, message = "Access Denied or Invalid Item ID." });
            }

            var viewModel = new RecipeViewModel();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1) header: itemname + totalqty (PerQty)
                const string headerSql = @"
                    SELECT i.""itemname"", rs.totalqty
                    FROM public.tblrecipesetting rs
                    JOIN public.tblitems i ON rs.itemid = i.itemid
                    WHERE rs.itemid = @ItemId
                    LIMIT 1;";

                await using (var cmd = new NpgsqlCommand(headerSql, con))
                {
                    cmd.Parameters.AddWithValue("@ItemId", itemId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        viewModel.Header.ItemName = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                        viewModel.Header.PerQty = reader.IsDBNull(1) ? 0m : reader.GetDecimal(1);

                        // --- ✅ NEW LOG ---
                        _logger.LogInformation("Successfully fetched header for {ItemName}", viewModel.Header.ItemName);
                    }
                    else
                    {
                        _logger.LogWarning("No recipe header found for ItemId: {ItemId}", itemId);
                    }
                }

                // 2) details: raw ingredient name, rec qty, uom, AND LastPurRate
                // --- ✅ UPDATED THE QUERY TO FETCH UOM NAME ---
                const string detailSql = @"
                    SELECT ing.""IngredientName"", trs.recqty, COALESCE(ing.""Units"", 'Nos'), ing.""LastPurRate""
                    FROM public.tbltransrecipesetting trs
                    JOIN public.tblingridents ing ON trs.semiitemid = ing.""IngridID""
                    WHERE trs.recipesettingid = (
                        SELECT recipesettingid FROM public.tblrecipesetting WHERE itemid = @ItemId
                    );";

                await using (var cmd = new NpgsqlCommand(detailSql, con))
                {
                    cmd.Parameters.AddWithValue("@ItemId", itemId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var rawName = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                        var recQty = reader.IsDBNull(1) ? 0m : reader.GetDecimal(1);
                        var uom = reader.IsDBNull(2) ? "Nos" : reader.GetString(2);
                        var lastPurRate = reader.IsDBNull(3) ? 0m : reader.GetDecimal(3);

                        viewModel.Details.Add(new RecipeDetailView
                        {
                            RawName = rawName,
                            RecQty = recQty,
                            Uom = uom,
                            LastPurRate = lastPurRate
                        });
                    }

                    // --- ✅ NEW LOG ---
                    _logger.LogInformation("Found {DetailCount} ingredients for ItemId: {ItemId}", viewModel.Details.Count, itemId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching recipe details for ItemId: {ItemId}", itemId);
                return new JsonResult(new { success = false, message = ex.Message });
            }

            return new JsonResult(new { success = true, data = viewModel });
        }
    }
}
