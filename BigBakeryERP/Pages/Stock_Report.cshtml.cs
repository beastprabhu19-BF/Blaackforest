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
    public class StockReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> ProductionList { get; set; } = new();
        public List<SelectListItem> CategoryList { get; set; } = new();

        public async Task OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/Stock_Report"))
            {
                Response.Redirect("/AccessDenied");
                return;
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            LoadProductionList();

            await LoadCategoriesAsync();
        }

        private void LoadProductionList()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                var companyId = GetCompanyId();

                if (IsAdmin)
                {
                    var sql = "SELECT productionid, productionname FROM tblproduction WHERE companyid = @cid ORDER BY productionname";
                    using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("cid", companyId);
                    using var rdr = cmd.ExecuteReader();
                    while (rdr.Read())
                    {
                        ProductionList.Add(new SelectListItem
                        {
                            Value = rdr.GetGuid(0).ToString(),
                            Text = rdr.GetString(1)
                        });
                    }
                }
                else
                {
                    // Non-Admin: Load only their assigned production
                    var userProdId = GetProductionIdForUser();
                    if (userProdId.HasValue)
                    {
                        var sql = "SELECT productionid, productionname FROM tblproduction WHERE productionid = @pid";
                        using var cmd = new NpgsqlCommand(sql, con);
                        cmd.Parameters.AddWithValue("pid", userProdId.Value);
                        using var rdr = cmd.ExecuteReader();
                        if (rdr.Read())
                        {
                            ProductionList.Add(new SelectListItem
                            {
                                Value = rdr.GetGuid(0).ToString(),
                                Text = rdr.GetString(1),
                                Selected = true
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading production list");
            }
        }

        private Guid? GetProductionIdForUser()
        {
            try
            {
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId == null) return null;

                using var con = new NpgsqlConnection(_conn);
                con.Open();
                var sql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@tid", tenantId);
                var res = cmd.ExecuteScalar();
                if (res != null && res != DBNull.Value)
                {
                    return (Guid)res;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching user production id");
            }
            return null;
        }

        public StockReportModel(IConfiguration configuration, ILogger<StockReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            [FromForm] string stockType, // All, Without0, With0, Negative
            [FromForm] string reportType, // Qty, Value
            [FromForm] Guid? productionId
            )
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

                // Determine Effective Production ID based on Role
                Guid? effectiveProdId = null;
                bool forceShowNothing = false;

                if (IsAdmin)
                {
                    if (productionId.HasValue && productionId != Guid.Empty)
                    {
                        effectiveProdId = productionId;
                    }
                }
                else
                {
                    var userProdId = GetProductionIdForUser();
                    if (userProdId.HasValue)
                    {
                        effectiveProdId = userProdId.Value;
                    }
                    else
                    {
                        forceShowNothing = true;
                    }
                }


                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string selectedProdName = "All Production Units";
                if (effectiveProdId.HasValue)
                {
                    using (var cmdName = new NpgsqlCommand("SELECT productionname FROM tblproduction WHERE productionid = @Pid", con))
                    {
                        cmdName.Parameters.AddWithValue("@Pid", effectiveProdId.Value);
                        var pRes = await cmdName.ExecuteScalarAsync();
                        if (pRes != null) selectedProdName = pRes.ToString();
                    }
                }

                // Dynamic JOIN Strategy
                // User complained "All" shows orphans (irrelevant). So we use INNER JOIN for All/Without0.
                // User complained "With 0" shows nothing. So we use LEFT JOIN for With 0.
                
                string joinType = "JOIN"; // Default INNER JOIN
                if (stockType == "With0")
                {
                    joinType = "LEFT JOIN";
                }

                sqlBuilder.Append($@"
                SELECT 
                    MAX(c.category) as category,
                    MAX(i.itemname) as itemname,
                    MAX(i.rate) as rate,
                    MAX(i.taxrate) as taxrate,
                    MAX(i.mrpprice) as mrpprice,
                    SUM(COALESCE(p.prod_qty, 0)) AS quantity
                FROM public.tblitems i
                JOIN public.tblcategory c ON i.categoryid = c.categoryid
                {joinType} public.tblproductionqty p ON i.itemid = p.itemid");

                // If Inner Join, we also join tblproduction to ensure validity
                // If Left Join, we join tblproduction strictly on ID match?
                // Actually, if LEFT JOIN p, p.productionid is NULL for orphans.
                // If we also JOIN tblproduction pr ON p.productionId = pr.productionId, 
                // then orphans (p.prodId NULL) will be filtered out by the INNER JOIN on pr! 
                // So for With0 (Left Join), we must LEFT JOIN pr too.

                if (stockType == "With0")
                {
                     sqlBuilder.Append(@" LEFT JOIN public.tblproduction pr ON p.productionid = pr.productionid");
                }
                else
                {
                     sqlBuilder.Append(@" JOIN public.tblproduction pr ON p.productionid = pr.productionid");
                }

                // Inject Production Filter into JOIN Logic
                if (effectiveProdId.HasValue)
                {
                    sqlBuilder.Append(" AND p.productionid = @ProdId");
                }

                // If LEFT JOIN, pr.companyid is NULL for orphans.
                // We want to keep orphans for "With 0"?
                // If yes, we can't enforce pr.companyid = @cid.
                // But we must enforce i.companyid = @cid.
                
                if (stockType == "With0")
                {
                    sqlBuilder.Append(@" WHERE i.""CompanyId"" = @CompanyId");
                }
                else
                {
                    sqlBuilder.Append(@" WHERE i.""CompanyId"" = @CompanyId AND pr.""companyid"" = @CompanyId");
                }

                // Non-admin with no assignment
                if (forceShowNothing)
                {
                    sqlBuilder.Append(" AND 1=0");
                }

                // Filter: Category
                if (categoryId > 0)
                {
                    sqlBuilder.Append(@" AND i.categoryid = @CategoryId");
                }
                
                // Grouping first, then filtering by stock value? 
                // Stock filter (With0/Without0) needs to apply to the SUM.
                // So we add GROUP BY here.
                
                sqlBuilder.Append(@" GROUP BY i.itemid, c.category, i.itemname");

                // Filter: Stock Type (HAVING clause because we are filtering on aggregate)
                switch (stockType)
                {
                    case "Without0":
                        sqlBuilder.Append(@" HAVING SUM(COALESCE(p.prod_qty, 0)) != 0");
                        break;
                    case "With0":
                        sqlBuilder.Append(@" HAVING SUM(COALESCE(p.prod_qty, 0)) = 0");
                        break;
                    case "Negative":
                        sqlBuilder.Append(@" HAVING SUM(COALESCE(p.prod_qty, 0)) < 0");
                        break;
                    case "All":
                    default:
                        // No extra filter
                        break;
                }

                sqlBuilder.Append(@" ORDER BY category, itemname");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (effectiveProdId.HasValue)
                {
                    cmd.Parameters.AddWithValue("@ProdId", effectiveProdId.Value);
                }

                if (categoryId > 0)
                {
                    cmd.Parameters.AddWithValue("@CategoryId", categoryId);
                }

                try
                {
                    await using var reader = await cmd.ExecuteReaderAsync();
                    int sno = 1;
                    while (await reader.ReadAsync())
                    {
                        decimal qty = reader["quantity"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["quantity"]);
                        decimal rate = reader["rate"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["rate"]);
                        decimal tax = reader["taxrate"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["taxrate"]);
                        decimal mrp = reader["mrpprice"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["mrpprice"]);
                        decimal totalAmount = qty * rate;

                        reportRows.Add(new
                        {
                            sno = sno++,
                            category = reader["category"].ToString(),
                            itemName = reader["itemname"].ToString(),
                            rate = rate.ToString("0.00"),
                            tax = tax.ToString("0.00"),
                            mrp = mrp.ToString("0.00"),
                            qty = qty.ToString("0.00"),
                            totalAmount = totalAmount.ToString("0.00")
                        });
                    }

                    return new JsonResult(new { 
                        success = true, 
                        rows = reportRows,
                        storeInfo = $"Production : {selectedProdName} - Stock Report (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})"
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error generating Stock Report.");
                    return new JsonResult(new { success = false, message = "An error occurred while loading data." });
                }
            }
        }
    }
}
