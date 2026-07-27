using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Services;

namespace BigBakeryERP.Pages
{
    // This class holds the data for the Raw Materials table
    public class RawMaterialItem
    {
        public int RawId { get; set; }     // Maps to IngridID
        public string RawName { get; set; } // Maps to IngredientName
        public string Uom { get; set; }     // Maps to Units
    }

    // This class binds to the form's header fields
    public class RecipeHeader
    {
        // This is the primary key of tblrecipesetting
        public int recipesettingid { get; set; }

        // This is the foreign key to tblitems
        public int itemid { get; set; }

        // Maps to totalqty (numeric)
        public decimal PerQty { get; set; }

        // Maps to prodhours (varchar)
        public string Duration { get; set; }

        // Maps to coolingtime (varchar)
        public string CoolingTime { get; set; }
    }

    // --- These classes hold the data for the "Edit" function ---
    public class RecipeEditModel
    {
        public RecipeHeader Header { get; set; }
        public List<RecipeDetail> Details { get; set; }
    }

    public class RecipeDetail
    {
        public int RawId { get; set; }
        public decimal RequiredQty { get; set; }
    }

    public class AddRecipeModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<AddRecipeModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        // --- Properties to hold data for the page ---
        public List<SelectListItem> ItemNameList { get; set; }
        public List<RawMaterialItem> RawMaterials { get; set; }

        // --- Properties to bind to the form ---
        [BindProperty]
        public RecipeHeader Header { get; set; }

        [BindProperty]
        public Dictionary<int, decimal> RawQuantities { get; set; }

        [BindProperty]
        public List<int> SelectedRawItemIds { get; set; }


        public AddRecipeModel(IConfiguration configuration, ILogger<AddRecipeModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            ItemNameList = new List<SelectListItem>();
            RawMaterials = new List<RawMaterialItem>();
            Header = new RecipeHeader();
            RawQuantities = new Dictionary<int, decimal>();
            SelectedRawItemIds = new List<int>();
        }

        // --- Gets CompanyId from Tenant (used by all queries) ---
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

        // --- OnGet (Handles BOTH "New" and "Edit") ---
        public async Task<IActionResult> OnGetAsync(int? id)
        {
            var isAdmin = User.IsInRole("Admin");
            var hasAccess = id.HasValue 
                ? await _permissionService.CanEditAsync(User, "/RecipeSetting_Production")
                : await _permissionService.CanAddAsync(User, "/RecipeSetting_Production");

            if (!isAdmin && !hasAccess)
            {
                return RedirectToPage("/AccessDenied");
            }
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                _logger.LogWarning("OnGetAsync: CompanyId is Guid.Empty, cannot load page.");
                return Page();
            }

            await Task.WhenAll(
                LoadAllRecipeItemsAsync(companyId),
                LoadAllRawMaterialsAsync(companyId)
            );

            if (id.HasValue)
            {
                _logger.LogInformation("Loading recipe for edit. ItemId: {Id}", id.Value);
                await LoadRecipeForEdit(id.Value);
            }
            else
            {
                _logger.LogInformation("Creating new recipe.");
            }
            return Page();
        }

        // --- OnPost (Handles "Save" and "Update") ---
        public async Task<IActionResult> OnPostAsync()
        {
            var isAdmin = User.IsInRole("Admin");
            var hasAccess = Header.recipesettingid > 0
                ? await _permissionService.CanEditAsync(User, "/RecipeSetting_Production")
                : await _permissionService.CanAddAsync(User, "/RecipeSetting_Production");

            if (!isAdmin && !hasAccess)
            {
                return RedirectToPage("/AccessDenied");
            }
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                ModelState.AddModelError(string.Empty, "Your session has expired. Please log in again.");
                return Page();
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            int masterId = Header.recipesettingid;

            try
            {
                if (masterId == 0)
                {
                    // --- 1. INSERT Logic (New Recipe) ---
                    _logger.LogInformation("Inserting new recipe for ItemId: {ItemId}", Header.itemid);
                    const string insertHeaderSql = @"
                        INSERT INTO public.tblrecipesetting
                            (itemid, totalqty, prodhours, coolingtime, ""CompanyId"", isactive)
                        VALUES
                            (@ItemId, @TotalQty, @ProdHours, @CoolingTime, @CompanyId, 'Y')
                        RETURNING recipesettingid;";

                    await using var cmd = new NpgsqlCommand(insertHeaderSql, con, transaction);
                    cmd.Parameters.AddWithValue("@ItemId", Header.itemid);
                    cmd.Parameters.AddWithValue("@TotalQty", Header.PerQty);
                    cmd.Parameters.AddWithValue("@ProdHours", (object)Header.Duration ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@CoolingTime", (object)Header.CoolingTime ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);

                    masterId = (int)await cmd.ExecuteScalarAsync();
                }
                else
                {
                    // --- 2. UPDATE Logic (Existing Recipe) ---
                    _logger.LogInformation("Updating recipe for RecipeSettingId: {RecipeSettingId}", masterId);
                    const string updateHeaderSql = @"
                        UPDATE public.tblrecipesetting SET
                            itemid = @ItemId,
                            totalqty = @TotalQty,
                            prodhours = @ProdHours,
                            coolingtime = @CoolingTime
                        WHERE recipesettingid = @RecipeSettingId;";

                    await using var cmd = new NpgsqlCommand(updateHeaderSql, con, transaction);
                    cmd.Parameters.AddWithValue("@ItemId", Header.itemid);
                    cmd.Parameters.AddWithValue("@TotalQty", Header.PerQty);
                    cmd.Parameters.AddWithValue("@ProdHours", (object)Header.Duration ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@CoolingTime", (object)Header.CoolingTime ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@RecipeSettingId", masterId);
                    await cmd.ExecuteNonQueryAsync();

                    // Delete old details before re-inserting
                    const string deleteDetailsSql =
                        "DELETE FROM public.tbltransrecipesetting WHERE recipesettingid = @RecipeSettingId";

                    await using var deleteCmd = new NpgsqlCommand(deleteDetailsSql, con, transaction);
                    deleteCmd.Parameters.AddWithValue("@RecipeSettingId", masterId);
                    await deleteCmd.ExecuteNonQueryAsync();
                }

                // --- 3. Insert Details (for both New and Update) ---
                const string insertDetailSql = @"
                    INSERT INTO public.tbltransrecipesetting
                        (recipesettingid, semiitemid, recqty)
                    VALUES
                        (@RecipeSettingId, @SemiItemId, @RecQty);";

                _logger.LogInformation("Saving {Count} selected raw items.", SelectedRawItemIds.Count);

                foreach (var rawId in SelectedRawItemIds)
                {
                    if (RawQuantities.TryGetValue(rawId, out decimal qty) && qty > 0)
                    {
                        await using var detailCmd = new NpgsqlCommand(insertDetailSql, con, transaction);
                        detailCmd.Parameters.AddWithValue("@RecipeSettingId", masterId);
                        detailCmd.Parameters.AddWithValue("@SemiItemId", rawId);
                        detailCmd.Parameters.AddWithValue("@RecQty", qty);
                        await detailCmd.ExecuteNonQueryAsync();
                    }
                    else
                    {
                        _logger.LogWarning("Raw item {RawId} was selected but had 0 or invalid quantity. It will not be saved.", rawId);
                    }
                }

                await transaction.CommitAsync();
                _logger.LogInformation("Successfully saved recipe for RecipeSettingId: {RecipeSettingId}", masterId);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving recipe for ItemId: {ItemId}", Header.itemid);
                await Task.WhenAll(
                    LoadAllRecipeItemsAsync(companyId),
                    LoadAllRawMaterialsAsync(companyId)
                );
                ModelState.AddModelError(string.Empty, "An error occurred while saving. Please try again.");
                return Page();
            }

            return RedirectToPage("./RecipeSetting_Production");
        }

        // --- Data Loading Methods ---

        // Loads the "Select Item Name" dropdown
        private async Task LoadAllRecipeItemsAsync(Guid companyId)
        {
            const string sql =
                @"SELECT ""itemid"", ""itemname"" FROM public.tblitems WHERE ""CompanyId"" = @CompanyId ORDER BY ""itemname"";";
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                ItemNameList.Add(new SelectListItem { Value = "", Text = "Select an Item" });
                while (await reader.ReadAsync())
                {
                    ItemNameList.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items for dropdown."); }
        }

        // Loads the Raw Materials table
        private async Task LoadAllRawMaterialsAsync(Guid companyId)
        {
            const string sql = @"SELECT i.""IngridID"", i.""IngredientName"", COALESCE(i.""Units"", 'Nos') AS UomName
                                 FROM public.tblingridents i
                                 WHERE i.""CompanyId"" = @CompanyId 
                                 ORDER BY i.""IngredientName"";";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();

                int idOrdinal = reader.GetOrdinal("IngridID");
                int nameOrdinal = reader.GetOrdinal("IngredientName");
                int uomOrdinal = reader.GetOrdinal("UomName");

                while (await reader.ReadAsync())
                {
                    RawMaterials.Add(new RawMaterialItem
                    {
                        RawId = reader.GetInt32(idOrdinal),
                        RawName = reader.GetString(nameOrdinal),
                        Uom = reader.GetString(uomOrdinal)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading raw materials from tblingridents."); }
        }

        // --- Loads existing data for "Edit" mode ---
        private async Task LoadRecipeForEdit(int itemId)
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                int recipeSettingId = 0;

                // --- 1. Get Header Data ---
                const string headerSql = @"SELECT ""recipesettingid"", ""itemid"", ""totalqty"", ""prodhours"", ""coolingtime"" 
                                           FROM public.tblrecipesetting 
                                           WHERE ""itemid"" = @ItemId";

                await using (var cmd = new NpgsqlCommand(headerSql, con))
                {
                    cmd.Parameters.AddWithValue("@ItemId", itemId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Header = new RecipeHeader
                        {
                            recipesettingid = reader.GetInt32(0),
                            itemid = reader.GetInt32(1),
                            PerQty = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                            Duration = reader.IsDBNull(3) ? "" : reader.GetString(3),
                            CoolingTime = reader.IsDBNull(4) ? "" : reader.GetString(4)
                        };
                        recipeSettingId = Header.recipesettingid;
                    }
                }

                if (recipeSettingId > 0)
                {
                    // --- 2. Get Detail Data ---
                    const string detailSql =
                        @"SELECT ""semiitemid"", ""recqty"" 
                          FROM public.tbltransrecipesetting 
                          WHERE ""recipesettingid"" = @RecipeSettingId";

                    await using (var cmd = new NpgsqlCommand(detailSql, con))
                    {
                        cmd.Parameters.AddWithValue("@RecipeSettingId", recipeSettingId);
                        await using var reader = await cmd.ExecuteReaderAsync();
                        while (await reader.ReadAsync())
                        {
                            RawQuantities[reader.GetInt32(0)] = reader.GetDecimal(1);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching recipe data for item {ItemId}", itemId);
            }
        }
    }
}
