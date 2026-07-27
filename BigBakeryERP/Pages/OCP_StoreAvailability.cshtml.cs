using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using BigBakeryERP.Services.ERP;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using GovPermissionService = BigBakeryERP.Services.ERP.PermissionService;
using Microsoft.Extensions.Configuration;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class OCP_StoreAvailabilityModel : PageModel
    {
        private readonly ILogger<OCP_StoreAvailabilityModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;
        private readonly OcpPlanningService _ocpPlanningService;
        private readonly string _conn;

        public OCP_StoreAvailabilityModel(
            ILogger<OCP_StoreAvailabilityModel> logger,
            ITenantAccessor tenantAccessor,
            IPermissionService permissionService,
            OcpPlanningService ocpPlanningService,
            IConfiguration configuration)
        {
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            _ocpPlanningService = ocpPlanningService;
            _conn = configuration.GetConnectionString("MainDb");
        }

        private Guid? GetCompanyId() => _tenantAccessor.Current?.CompanyId;

        [BindProperty] public StoreFilterInput Filter { get; set; } = new();
        public List<SelectListItem> Stores { get; set; } = new();

        public List<AvailabilityRow> StoreRows { get; set; } = new();
        public bool DataLoaded { get; set; }
        public string AlertMessage { get; set; }
        public string AlertType { get; set; } = "info";
        public List<SupplierRecommendation> Recommendations { get; set; } = new();

        // KPI Summary
        public int TotalIngredients { get; set; }
        public int ItemsWithShortage { get; set; }
        public decimal TotalEstimatedCost { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/OCP_StoreAvailability"))
            {
                return RedirectToPage("/AccessDenied");
            }

            Filter.RequestDate = DateTime.Today;
            await LoadStoresAsync();
            return Page();
        }

        public async Task<IActionResult> OnPostLoadAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/OCP_StoreAvailability"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadStoresAsync();
            
            if (!Filter.RequestDate.HasValue)
            {
                AlertMessage = "Please select a Request Date.";
                AlertType = "warning";
                return Page();
            }

            await LoadAvailabilityFromRequestsAsync();
            return Page();
        }

        private async Task LoadAvailabilityFromRequestsAsync()
        {
            try
            {
                var companyId = GetCompanyId();
                if (companyId == null) return;

                var tenantId = _tenantAccessor.Current?.Id;
                Guid? currentUserStoreId = null;

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Get StoreId for the current User/Tenant (Acting as Store)
                if (tenantId.HasValue)
                {
                    const string storeIdSql = "SELECT storeid FROM public.tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using (var cmdStore = new NpgsqlCommand(storeIdSql, con))
                    {
                        cmdStore.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        var resId = await cmdStore.ExecuteScalarAsync();
                        if (resId != null && resId != DBNull.Value) currentUserStoreId = (Guid)resId;
                    }
                }

                // 2. Query tbltransproductionstockrequest for demand and tblstoreqty for stock
                // We aggregate all requests for the selected date
                var sql = @"
                    WITH RequestedItems AS (
                        SELECT 
                            t.""ItemId"", 
                            SUM(t.""Order_Qty"") AS TotalRequested
                        FROM public.tbltransproductionstockrequest t
                        JOIN public.tblproductionstockrequest h ON t.""RequestId"" = h.""RequestNo""
                                                               AND t.""CompanyId"" = h.""CompanyId""
                                                               AND t.""TenantId"" = h.""TenantId""
                        WHERE h.""CompanyId"" = @CompanyId
                          AND h.""RequestDate""::date = @RequestDate
                          AND h.""IsCancel"" = 0
                ";

                if (Filter.StoreId.HasValue)
                {
                    sql += @" AND h.""TenantId"" IN (
                                SELECT ""TenantId"" FROM public.tblbranchmaster 
                                WHERE storeid = @StoreIdFilter
                              )";
                }

                sql += @"
                        GROUP BY t.""ItemId""
                    )
                    SELECT 
                        ri.""ItemId"",
                        ing.""IngredientName"",
                        ri.TotalRequested,
                        COALESCE(sq.store_qty, 0) AS CurrentStock,
                        COALESCE(u.""UomName"", ing.""Units"", 'Nos') AS Uom,
                        COALESCE(ing.""LastPurRate"", 0) AS LastPurRate,
                        COALESCE(ing.""BufferQty"", 0) AS BufferQty,
                        ing.""SupplierId""
                    FROM RequestedItems ri
                    JOIN public.tblingridents ing ON ri.""ItemId"" = ing.""IngridID""
                    LEFT JOIN public.tbluom u ON (CASE WHEN ing.""Units"" ~ '^[0-9]+$' THEN CAST(ing.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = ing.""CompanyId""
                    LEFT JOIN public.tblstoreqty sq ON ri.""ItemId"" = sq.itemid 
                        AND sq.storeid = @StoreId
                    ORDER BY ing.""IngredientName"";";

                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId.Value);
                    cmd.Parameters.AddWithValue("@RequestDate", Filter.RequestDate.Value.Date);
                    cmd.Parameters.AddWithValue("@StoreId", (object?)currentUserStoreId ?? DBNull.Value);
                    if (Filter.StoreId.HasValue) cmd.Parameters.AddWithValue("@StoreIdFilter", Filter.StoreId.Value);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var row = new AvailabilityRow
                        {
                            IngredientId = reader.GetInt32(0),
                            IngredientName = reader.GetString(1),
                            RequiredQty = reader.GetDecimal(2),
                            CurrentStock = reader.GetDecimal(3),
                            Uom = reader.GetString(4),
                            LastPurchaseRate = reader.GetDecimal(5),
                            BufferQty = (decimal)reader.GetDouble(6),
                            SupplierId = reader.IsDBNull(7) ? null : reader.GetInt32(7)
                        };

                        if (!Filter.ShowOnlyShortage || row.Shortage > 0)
                        {
                            StoreRows.Add(row);
                        }
                    }
                }

                // 3. Process Recommendations (Group Shortages by Supplier)
                var shortages = StoreRows.Where(r => r.Shortage > 0).ToList();
                if (shortages.Any())
                {
                    // Fetch Supplier Names for these shortages
                    var supplierIds = shortages.Where(s => s.SupplierId.HasValue).Select(s => s.SupplierId.Value).Distinct().ToList();
                    var supplierMap = new Dictionary<int, string>();
                    if (supplierIds.Any())
                    {
                        var supplierSql = @"SELECT contactid, companyname FROM public.tblcontactmaster WHERE contactid = ANY(@SupplierIds)";
                        await using var cmdSup = new NpgsqlCommand(supplierSql, con);
                        cmdSup.Parameters.AddWithValue("@SupplierIds", supplierIds);
                        await using var supReader = await cmdSup.ExecuteReaderAsync();
                        while (await supReader.ReadAsync())
                        {
                            supplierMap[supReader.GetInt32(0)] = supReader.GetString(1);
                        }
                    }

                    Recommendations = shortages
                        .GroupBy(r => r.SupplierId)
                        .Select(g => new SupplierRecommendation
                        {
                            SupplierId = g.Key ?? 0,
                            SupplierName = g.Key.HasValue ? (supplierMap.ContainsKey(g.Key.Value) ? supplierMap[g.Key.Value] : "Unknown Supplier") : "No Supplier Assigned",
                            Items = g.Select(i => new RecommendedItem
                            {
                                ItemId = i.IngredientId,
                                ItemName = i.IngredientName,
                                RequiredQty = i.Shortage,
                                Uom = i.Uom,
                                LastPurRate = i.LastPurchaseRate
                            }).ToList()
                        })
                        .OrderBy(r => r.SupplierName)
                        .ToList();
                }

                TotalIngredients = StoreRows.Count;
                ItemsWithShortage = StoreRows.Count(r => r.Shortage > 0);
                TotalEstimatedCost = StoreRows.Sum(r => r.EstimatedCost);
                DataLoaded = true;

                // 4. Persist Recommendations for Purchase Recommendation Page
                if (currentUserStoreId.HasValue && companyId.HasValue)
                {
                    var persistLines = StoreRows
                        .Where(r => r.Shortage > 0)
                        .Select(r => new OcpPlanningService.PurchaseRecommendationLine
                        {
                            ItemId = r.IngredientId,
                            ItemName = r.IngredientName,
                            ShortageQty = r.Shortage,
                            Uom = r.Uom,
                            LastPurRate = r.LastPurchaseRate,
                            SupplierId = r.SupplierId
                        }).ToList();

                    await _ocpPlanningService.SavePurchaseRecommendationsAsync(
                        companyId.Value,
                        currentUserStoreId.Value,
                        Filter.RequestDate.Value,
                        Filter.StoreId,
                        persistLines
                    );
                }

                if (StoreRows.Count == 0)
                {
                    AlertMessage = "No active production requests found for this date.";
                    AlertType = "info";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading store availability from requests");
                AlertMessage = "An error occurred while loading request data.";
                AlertType = "danger";
            }
        }

        private async Task LoadStoresAsync()
        {
            Stores.Clear();
            var companyId = GetCompanyId();
            if (companyId == null) return;

            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();
                var sql = "SELECT storeid, storename FROM public.tblstore WHERE companyid = @CompanyId ORDER BY storename";
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("@CompanyId", companyId.Value);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Stores.Add(new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load stores.");
            }
        }

        public class StoreFilterInput
        {
            public DateTime? RequestDate { get; set; }
            public Guid? StoreId { get; set; }
            public bool ShowOnlyShortage { get; set; }
        }

        public class AvailabilityRow
        {
            public int IngredientId { get; set; }
            public string IngredientName { get; set; }
            public decimal RequiredQty { get; set; }
            public decimal CurrentStock { get; set; }
            public string Uom { get; set; }
            public decimal LastPurchaseRate { get; set; }
            public decimal BufferQty { get; set; }
            public int? SupplierId { get; set; }

            public decimal Shortage => Math.Max(0, (RequiredQty + BufferQty) - CurrentStock);
            public decimal EstimatedCost => Shortage * LastPurchaseRate;
        }

        public class SupplierRecommendation
        {
            public int SupplierId { get; set; }
            public string SupplierName { get; set; }
            public List<RecommendedItem> Items { get; set; } = new();
            public decimal TotalEstimatedCost => Items.Sum(i => i.EstimatedCost);
        }

        public class RecommendedItem
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; }
            public decimal RequiredQty { get; set; }
            public string Uom { get; set; }
            public decimal LastPurRate { get; set; }
            public decimal EstimatedCost => RequiredQty * LastPurRate;
        }
    }
}
