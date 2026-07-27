using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class ParFinishedStockReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ParFinishedStockReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> ProductionList { get; set; } = new();
        public List<SelectListItem> CategoryList { get; set; } = new();

        public ParFinishedStockReportModel(IConfiguration configuration, ILogger<ParFinishedStockReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private Guid? GetProductionIdForUser()
        {
            try
            {
                var tenantIdClaim = User.FindFirst("TenantId");
                if (tenantIdClaim == null || !Guid.TryParse(tenantIdClaim.Value, out Guid tid)) return null;

                using var con = new NpgsqlConnection(_conn);
                con.Open();
                var sql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@tid", tid);
                var res = cmd.ExecuteScalar();
                if (res != null && res != DBNull.Value && Guid.TryParse(res.ToString(), out Guid pid))
                {
                    return pid;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching user production id");
            }
            return null;
        }

        public async Task OnGetAsync()
        {
            // Reusing Permission for Production Report or similar
            if (!await _permissionService.CanViewAsync(User, "/ParFinishedStock_Production"))
            {
                Response.Redirect("/AccessDenied");
                return;
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadProductionListAsync();
            await LoadCategoriesAsync();
        }

        private async Task LoadProductionListAsync()
        {
            ProductionList = new List<SelectListItem>();
            var companyId = GetCompanyId();

            if (IsAdmin)
            {
                ProductionList.Add(new SelectListItem { Value = "", Text = "-- All Productions --" });
                try
                {
                    await using var con = new NpgsqlConnection(_conn);
                    await con.OpenAsync();
                    var sql = "SELECT productionid, productionname FROM tblproduction WHERE companyid = @cid ORDER BY productionname";
                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("cid", companyId);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        ProductionList.Add(new SelectListItem
                        {
                            Value = rdr.GetGuid(0).ToString(),
                            Text = rdr.GetString(1)
                        });
                    }
                }
                catch (Exception ex) { _logger.LogError(ex, "Error loading production list"); }
            }
            else
            {
                var userProdId = GetProductionIdForUser();
                if (userProdId.HasValue)
                {
                    try
                    {
                        await using var con = new NpgsqlConnection(_conn);
                        await con.OpenAsync();
                        var sql = "SELECT productionid, productionname FROM tblproduction WHERE productionid = @pid";
                        await using var cmd = new NpgsqlCommand(sql, con);
                        cmd.Parameters.AddWithValue("pid", userProdId.Value);
                        await using var rdr = await cmd.ExecuteReaderAsync();
                        if (await rdr.ReadAsync())
                        {
                            ProductionList.Add(new SelectListItem
                            {
                                Value = rdr.GetGuid(0).ToString(),
                                Text = rdr.GetString(1),
                                Selected = true
                            });
                        }
                    }
                    catch (Exception ex) { _logger.LogError(ex, "Error loading user production"); }
                }
            }
        }

        private async Task LoadCategoriesAsync()
        {
            CategoryList = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY ""category"";";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    CategoryList.Add(new SelectListItem
                    {
                        Value = reader["categoryid"].ToString(),
                        Text = reader["category"].ToString()
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading categories."); }
        }

        public async Task<JsonResult> OnGetGenerateReportAsync(Guid? productionId)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Session timeout." });

            var rows = new List<object>();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string selectedProdName = "All Production Units";
            if (!IsAdmin)
            {
                var userProdId = GetProductionIdForUser();
                if (userProdId.HasValue) productionId = userProdId.Value;
            }

            if (productionId.HasValue && productionId.Value != Guid.Empty)
            {
                using (var cmdName = new NpgsqlCommand("SELECT productionname FROM tblproduction WHERE productionid = @Pid", con))
                {
                    cmdName.Parameters.AddWithValue("@Pid", productionId.Value);
                    var pRes = await cmdName.ExecuteScalarAsync();
                    if (pRes != null) selectedProdName = pRes.ToString();
                }
            }
            string storeInfo = $"Unit : {selectedProdName} - Par Finished Stock Report (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";

            var sql = @"
                SELECT 
                    c.category,
                    i.itemname,
                    p.prod_qty,
                    COALESCE(u.""UomName"", i.uom, 'Nos') as unit,
                    (p.prod_qty * COALESCE(i.mrpprice, 0)) as value
                FROM public.tblparproductionqty p
                JOIN public.tblitems i ON p.itemid = i.itemid
                JOIN public.tblcategory c ON i.categoryid = c.categoryid
                LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                WHERE i.""CompanyId"" = @CompanyId";

            if (productionId.HasValue && productionId.Value != Guid.Empty) sql += " AND p.productionid = @ProdId";
            else if (!IsAdmin) sql += " AND 1=0";

            sql += " ORDER BY c.category, i.itemname";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            if (productionId.HasValue && productionId.Value != Guid.Empty) cmd.Parameters.AddWithValue("@ProdId", productionId.Value);

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rows.Add(new
                    {
                        category = reader.GetString(0),
                        itemName = reader.GetString(1),
                        quantity = reader.GetDecimal(2).ToString("0.00"),
                        unit = reader.GetString(3),
                        value = reader.GetDecimal(4).ToString("0.00")
                    });
                }
                return new JsonResult(new { success = true, rows = rows, storeInfo = storeInfo });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating report.");
                return new JsonResult(new { success = false, message = "Error loading data." });
            }
        }

        public async Task<JsonResult> OnGetRawMaterialsAsync(string finishNo, int itemId, decimal prodQty)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false });

            var materials = new List<dynamic>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string recipeSql = @"SELECT recipesettingid, totalqty FROM public.tblrecipesetting WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId LIMIT 1";
                decimal recipeBaseQty = 0;
                int recipeSettingId = 0;

                await using (var cmdRec = new NpgsqlCommand(recipeSql, con))
                {
                    cmdRec.Parameters.AddWithValue("@ItemId", itemId);
                    cmdRec.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var rdr = await cmdRec.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        recipeSettingId = rdr.GetInt32(0);
                        recipeBaseQty = rdr.GetDecimal(1);
                    }
                }

                if (recipeSettingId > 0 && recipeBaseQty > 0)
                {
                    const string matSql = @"
                        SELECT ing.""IngredientName"", trs.recqty, COALESCE(ing.""Units"", 'Nos')
                        FROM public.tbltransrecipesetting trs
                        JOIN public.tblingridents ing ON trs.semiitemid = ing.""IngridID""
                        WHERE trs.recipesettingid = @RecipeSettingId";

                    await using var cmdMat = new NpgsqlCommand(matSql, con);
                    cmdMat.Parameters.AddWithValue("@RecipeSettingId", recipeSettingId);
                    await using var rdrMat = await cmdMat.ExecuteReaderAsync();
                    while (await rdrMat.ReadAsync())
                    {
                        var compQty = rdrMat.GetDecimal(1);
                        var usedQty = (prodQty / recipeBaseQty) * compQty;
                        materials.Add(new { ingredientName = rdrMat.GetString(0), usedQty = usedQty.ToString("0.000"), unit = rdrMat.GetString(2) });
                    }
                }
                return new JsonResult(new { success = true, materials = materials });
            }
            catch (Exception ex) { _logger.LogError(ex, "Error raw materials"); return new JsonResult(new { success = false }); }
        }
    }
}
