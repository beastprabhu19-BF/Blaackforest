using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class StoreStockDetailed_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreStockDetailed_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> StoreList { get; set; } = new();
        public List<SelectListItem> Categories { get; set; } = new();
        public List<SelectListItem> ItemList { get; set; } = new();

        public StoreStockDetailed_ReportModel(IConfiguration configuration, ILogger<StoreStockDetailed_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty)
            {
                var claim = User.FindFirst("CompanyId");
                if (claim != null && Guid.TryParse(claim.Value, out var id))
                {
                    companyId = id;
                }
            }
            return companyId;
        }

        public bool IsAdmin { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreStockDetailed_Report"))
            {
                return Forbid();
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            LoadStoreList();
            await LoadCategoriesAsync();
            await LoadItemsAsync();
            return Page();
        }

        private void LoadStoreList()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                var companyId = GetCompanyId();

                if (IsAdmin)
                {
                    var sql = @"SELECT storeid, storename FROM tblstore WHERE companyid = @cid ORDER BY storename";
                    using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("cid", companyId);
                    using var rdr = cmd.ExecuteReader();
                    while (rdr.Read())
                    {
                        StoreList.Add(new SelectListItem
                        {
                            Value = rdr.GetGuid(0).ToString(),
                            Text = rdr.GetString(1)
                        });
                    }
                }
                else
                {
                    // Non-Admin: Load only user's store
                    var userStoreId = GetStoreIdForUser();
                    if (userStoreId.HasValue)
                    {
                        var sql = @"SELECT storeid, storename FROM tblstore WHERE storeid = @sid";
                        using var cmd = new NpgsqlCommand(sql, con);
                        cmd.Parameters.AddWithValue("sid", userStoreId.Value);
                        using var rdr = cmd.ExecuteReader();
                        if (rdr.Read())
                        {
                            StoreList.Add(new SelectListItem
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
                _logger.LogError(ex, "Error loading store list");
            }
        }

        private Guid? GetStoreIdForUser()
        {
            try
            {
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId == null) return null;

                using var con = new NpgsqlConnection(_conn);
                con.Open();
                // Usually storeid is derived from TenantId in tblbranchmaster
                var sql = @"SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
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
                _logger.LogError(ex, "Error fetching user store id");
            }
            return null;
        }

        private async Task LoadCategoriesAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                // Assuming tblingridentscategory is the category table, same as StoreStock_Store
                const string sql = @"SELECT ""IngCatID"", ""IngreCategory"" FROM public.tblingridentscategory 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY ""IngreCategory"";";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories for StoreStockDetailed_Report.");
            }
        }

        private async Task LoadItemsAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                const string sql = @"SELECT ""IngridID"", ""IngredientName"" FROM public.tblingridents 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY ""IngredientName"";";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ItemList.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading items for StoreStockDetailed_Report.");
            }
        }

        public async Task<JsonResult> OnGetItemsByCategoryAsync(string categoryIds)
        {
            var companyId = GetCompanyId();
            var items = new List<SelectListItem>();
            if (companyId == Guid.Empty) return new JsonResult(items);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"SELECT ""IngridID"", ""IngredientName"" 
                            FROM public.tblingridents 
                            WHERE ""CompanyId"" = @CompanyId";

                bool filterByCat = false;
                List<int> catIds = new List<int>();

                if (!string.IsNullOrEmpty(categoryIds))
                {
                    var parts = categoryIds.Split(',', StringSplitOptions.RemoveEmptyEntries);
                    foreach (var p in parts)
                    {
                        if (int.TryParse(p, out int cid))
                        {
                            if (cid == 0) // "All" selected
                            {
                                filterByCat = false;
                                break;
                            }
                            catIds.Add(cid);
                            filterByCat = true;
                        }
                    }
                }

                if (filterByCat && catIds.Count > 0)
                {
                    sql += $" AND \"IngCatID\" IN ({string.Join(",", catIds)})";
                }

                sql += " ORDER BY \"IngredientName\";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching items by category for StoreStockDetailed_Report.");
            }

            return new JsonResult(items);
        }

        public async Task<JsonResult> OnGetGenerateReportAsync(DateTime? date, string type, string stockType, string displayType, string categoryIds, int? itemId, Guid? storeId)
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreStockDetailed_Report"))
            {
                return new JsonResult(new List<StockDetailedRow>());
            }

            var companyId = GetCompanyId();
            var rows = new List<StockDetailedRow>();

            if (companyId == Guid.Empty) return new JsonResult(rows);

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            // Resolve Store ID first
            Guid? targetStoreId = null;
            if (IsAdmin)
            {
                if (storeId.HasValue && storeId != Guid.Empty)
                {
                    targetStoreId = storeId;
                }
            }
            else
            {
                targetStoreId = GetStoreIdForUser();
            }

            string selectedStoreName = "All Stores";
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (targetStoreId.HasValue)
                {
                    using (var cmdName = new NpgsqlCommand("SELECT storename FROM tblstore WHERE storeid = @Sid", con))
                    {
                        cmdName.Parameters.AddWithValue("@Sid", targetStoreId.Value);
                        var sRes = await cmdName.ExecuteScalarAsync();
                        if (sRes != null) selectedStoreName = sRes.ToString();
                    }
                }

                // Base Query: Get Items
                // We join with tblstoreqty to get current stock for the specific store
                
                var sql = @"
                    SELECT 
                        c.""IngreCategory"" as GroupName,
                        i.""IngredientName"" as ItemName,
                        COALESCE(s.store_qty, 0) as CurrentStock,
                        COALESCE(i.""LastPurRate""::numeric, 0) as LastPurRate,
                        COALESCE(i.""TaxValue"", 0) as TaxValue
                    FROM public.tblingridents i
                    LEFT JOIN public.tblingridentscategory c ON i.""IngCatID"" = c.""IngCatID""
                    LEFT JOIN public.tblstoreqty s ON i.""IngridID"" = s.itemid 
                ";

                // targetStoreId resolved above


                // Adjust Join Condition based on targetStoreId
                if (targetStoreId.HasValue)
                {
                    // tblstoreqty usually uses lowercase storeid
                    sql += " AND s.storeid = @TargetStoreId";
                }

                // Ensure strict quoting for CompanyId as per tblingridents schema
                sql += " WHERE i.\"CompanyId\" = @CompanyId AND COALESCE(s.store_qty, 0) > 0";
                
                // Filter by Category
                // Check if '0' or 'All' is in the list, or if list is empty -> No filter
                bool filterByCat = false;
                List<int> catIds = new List<int>();

                if (!string.IsNullOrEmpty(categoryIds))
                {
                    var parts = categoryIds.Split(',', StringSplitOptions.RemoveEmptyEntries);
                    foreach(var p in parts)
                    {
                        if (int.TryParse(p, out int cid))
                        {
                            if (cid == 0) // "All" selected
                            {
                                filterByCat = false;
                                break; 
                            }
                            catIds.Add(cid);
                            filterByCat = true;
                        }
                    }
                }

                if (filterByCat && catIds.Count > 0)
                {
                    sql += $" AND i.\"IngCatID\" IN ({string.Join(",", catIds)})";
                }

                if (itemId.HasValue && itemId.Value > 0)
                {
                    sql += " AND i.\"IngridID\" = @ItemId";
                }

                sql += @" ORDER BY c.""IngreCategory"", i.""IngredientName""";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                
                if (targetStoreId.HasValue)
                {
                     cmd.Parameters.AddWithValue("@TargetStoreId", targetStoreId.Value);
                }

                if (itemId.HasValue && itemId.Value > 0)
                {
                    cmd.Parameters.AddWithValue("@ItemId", itemId.Value);
                }
                
                // TenantId is no longer needed for join if we filter by storeid directly
                // But if logic relied on it elsewhere... here we changed the join to use storeid directly.


                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var currentStock = reader.GetDecimal(2);
                    var taxableRate = reader.GetDecimal(3);
                    decimal taxPercent = 0;
                    if (!reader.IsDBNull(4))
                    {
                        taxPercent = Convert.ToDecimal(reader.GetValue(4));
                    }
                    
                    var mrpValue = Math.Round(currentStock * taxableRate, 2);
                    decimal taxableValue = mrpValue;
                    decimal taxAmount = 0;

                    if (taxPercent > 0)
                    {
                        taxableValue = Math.Round(mrpValue / (1m + (taxPercent / 100m)), 2);
                        taxAmount = mrpValue - taxableValue;
                    }
                    else
                    {
                        taxableValue = mrpValue;
                        taxAmount = 0;
                    }
                    
                    rows.Add(new StockDetailedRow
                    {
                        Group = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        Item = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        OpStock = 0, // Placeholder
                        BranchTransfer = 0,
                        KitchenTransfer = 0,
                        GrnP = 0,
                        GrnM = 0,
                        InvoiceStock = 0,
                        ReturnStock = 0,
                        ClosingStock = currentStock, 
                        StockAdj = 0,
                        TaxPercent = taxPercent,
                        Taxable = taxableValue,
                        Tax = taxAmount,
                        MRP = mrpValue
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Detailed Store Stock Report.");
            }

            return new JsonResult(new { 
                success = true, 
                rows = rows,
                storeInfo = $"Store : {selectedStoreName} - Stock Detailed Report (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})"
            });
        }

        public class StockDetailedRow
        {
            public string Group { get; set; }
            public string Item { get; set; }
            public decimal OpStock { get; set; }
            public decimal BranchTransfer { get; set; }
            public decimal KitchenTransfer { get; set; }
            public decimal GrnP { get; set; }
            public decimal GrnM { get; set; }
            public decimal InvoiceStock { get; set; }
            public decimal ReturnStock { get; set; }
            public decimal ClosingStock { get; set; }
            public decimal StockAdj { get; set; }
            public decimal TaxPercent { get; set; }
            public decimal Taxable { get; set; }
            public decimal Tax { get; set; }
            public decimal MRP { get; set; }
        }
    }
}
