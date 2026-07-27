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
    public class ProductionReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> ProductionList { get; set; } = new();
        public List<SelectListItem> CategoryList { get; set; } = new();

        public async Task OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/Production_Report"))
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
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading production list");
                }
            }
            else
            {
                 // Non-admin: Load only their assigned production unit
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

        public ProductionReportModel(IConfiguration configuration, ILogger<ProductionReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories.");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] int categoryId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate,
            [FromForm] Guid? productionId)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty)
                {
                    return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
                }

                var reportRows = new List<dynamic>();
                var sqlBuilder = new StringBuilder();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string selectedProdName = "All Productions";
                
                if (!IsAdmin)
                {
                    var userProdId = GetProductionIdForUser();
                    if (userProdId.HasValue)
                    {
                        productionId = userProdId.Value;
                    }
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
                string storeInfo = $"Unit : {selectedProdName} - Production Report from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";

                // Query: Finish No, Finish Date, Prepared By, Category, Item Name, Production Qty, Damage Qty (Assuming 0 for now)
                sqlBuilder.Append(@"
                SELECT 
                    h.""finishno"",
                    h.""finishdate"",
                    c.""category"",
                    i.""itemname"",
                    i.""itemid"",
                    d.""qty"" AS production_qty,
                    0 AS damage_qty,
                    COALESCE(h.""prepared"", '') AS prepared_by
                FROM public.tblfinishitemmaterials h
                JOIN public.tbltransfinishitemmaterials d ON h.""finishno"" = d.""finishno""
                JOIN public.tblitems i ON d.""itemid"" = i.""itemid""
                JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
                WHERE h.""CompanyId"" = @CompanyId
                  AND h.""finishdate"" >= @FromDate 
                  AND h.""finishdate"" <= @ToDate
            ");

            if (productionId.HasValue && productionId.Value != Guid.Empty)
            {
                sqlBuilder.Append(" AND h.productionid = @ProdId");
            }
            else if (!IsAdmin)
            {
                // Safety: If non-admin has no prod unit, show nothing
                sqlBuilder.Append(" AND 1=0");
            }


            if (categoryId > 0)
            {
                sqlBuilder.Append(@" AND i.""categoryid"" = @CategoryId");
            }

                sqlBuilder.Append(@" ORDER BY h.""finishdate"" DESC, h.""finishno"" DESC, i.""itemname""");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (productionId.HasValue && productionId.Value != Guid.Empty)
                {
                    cmd.Parameters.AddWithValue("@ProdId", productionId.Value);
                }
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

                if (categoryId > 0)
                {
                    cmd.Parameters.AddWithValue("@CategoryId", categoryId);
                }

                try
                {
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        reportRows.Add(new
                        {
                            finishNo = reader["finishno"].ToString(),
                            finishDate = Convert.ToDateTime(reader["finishdate"]).ToString("dd-MMM-yyyy"),
                            category = reader["category"].ToString(),
                            itemName = reader["itemname"].ToString(),
                            itemId = reader["itemid"].ToString(),
                            productionQty = Convert.ToDecimal(reader["production_qty"]).ToString("0.00"),
                            damageQty = Convert.ToDecimal(reader["damage_qty"]).ToString("0.00"),
                            preparedBy = reader["prepared_by"].ToString()
                        });
                    }

                    return new JsonResult(new { success = true, rows = reportRows, storeInfo = storeInfo });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error generating Production Report.");
                    return new JsonResult(new { success = false, message = "An error occurred while loading data." });
                }
            }
        }

        public async Task<JsonResult> OnGetRawMaterialsAsync(int finishNo, int itemId, decimal prodQty)
        {
             var companyId = GetCompanyId();
             if (companyId == Guid.Empty) return new JsonResult(new { success=false, message="Session Timeout" });

             var materials = new List<dynamic>();

             try
             {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Get Recipe Base Qty (totalqty) from tblrecipesetting
                const string recipeSql = @"SELECT recipesettingid, totalqty FROM public.tblrecipesetting WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId LIMIT 1";
                
                decimal recipeBaseQty = 0;
                int recipeSettingId = 0;

                await using (var cmdRec = new NpgsqlCommand(recipeSql, con)) {
                    cmdRec.Parameters.AddWithValue("@ItemId", itemId);
                    cmdRec.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var rdr = await cmdRec.ExecuteReaderAsync();
                    if(await rdr.ReadAsync()) {
                        recipeSettingId = rdr.GetInt32(0);
                        recipeBaseQty = rdr.GetDecimal(1);
                    }
                }

                if (recipeSettingId == 0 || recipeBaseQty == 0) {
                     return new JsonResult(new { success = true, materials = new List<object>(), message = "No recipe found for this item." });
                }

                // 2. Get Recipe Details and Calculate Usage
                // UsedQty = (ProdQty / BaseQty) * ComponentQty
                const string matSql = @"
                    SELECT 
                        ing.""IngredientName"",
                        trs.recqty AS component_qty,
                        COALESCE(ing.""Units"", 'Nos') AS unit
                    FROM public.tbltransrecipesetting trs
                    JOIN public.tblingridents ing ON trs.semiitemid = ing.""IngridID""
                    WHERE trs.recipesettingid = @RecipeSettingId
                ";

                await using var cmdMat = new NpgsqlCommand(matSql, con);
                cmdMat.Parameters.AddWithValue("@RecipeSettingId", recipeSettingId);

                await using var rdrMat = await cmdMat.ExecuteReaderAsync();
                while(await rdrMat.ReadAsync()) {
                     var componentQty = rdrMat.GetDecimal(1);
                     var usedQty = (prodQty / recipeBaseQty) * componentQty;
                     
                     materials.Add(new {
                         ingredientName = rdrMat.GetString(0),
                         usedQty = usedQty.ToString("0.000"), // 3 decimals for ingredients usually better
                         unit = rdrMat.GetString(2)
                     });
                }
                
                return new JsonResult(new { success = true, materials = materials });

             }
             catch(Exception ex)
             {
                 _logger.LogError(ex, "Error fetching raw materials.");
                 return new JsonResult(new { success = false, message = "Error loading raw materials." });
             }
        }
    }
}
