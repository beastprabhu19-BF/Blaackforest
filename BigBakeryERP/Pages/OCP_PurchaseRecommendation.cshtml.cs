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
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class OCP_PurchaseRecommendationModel : PageModel
    {
        private readonly ILogger<OCP_PurchaseRecommendationModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly OcpPlanningService _ocpPlanningService;
        private readonly IPermissionService _permissionService;
        private readonly string _conn;

        public OCP_PurchaseRecommendationModel(
            ILogger<OCP_PurchaseRecommendationModel> logger,
            ITenantAccessor tenantAccessor,
            OcpPlanningService ocpPlanningService,
            IPermissionService permissionService,
            IConfiguration configuration)
        {
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _ocpPlanningService = ocpPlanningService;
            _permissionService = permissionService;
            _conn = configuration.GetConnectionString("MainDb");
        }

        private Guid? GetCompanyId() => _tenantAccessor.Current?.CompanyId;

        [BindProperty] public SearchFilter Filter { get; set; } = new();
        public List<SelectListItem> Stores { get; set; } = new();
        public List<SupplierRecommendation> Recommendations { get; set; } = new();
        public bool DataLoaded { get; set; }
        public string AlertMessage { get; set; }
        public string AlertType { get; set; } = "info";

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/OCP_PurchaseRecommendation"))
            {
                return RedirectToPage("/AccessDenied");
            }

            Filter.RequestDate = DateTime.Today;
            await LoadStoresAsync();
            return Page();
        }

        public async Task<IActionResult> OnPostLoadAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/OCP_PurchaseRecommendation"))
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

            await LoadRecommendationsAsync();
            return Page();
        }

        private async Task LoadRecommendationsAsync()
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

                if (!currentUserStoreId.HasValue)
                {
                    AlertMessage = "Store association not found for the current user.";
                    AlertType = "danger";
                    return;
                }

                // 2. Fetch recommendations from persistence table
                var storedLines = await _ocpPlanningService.GetPurchaseRecommendationsAsync(
                    companyId.Value,
                    currentUserStoreId.Value,
                    Filter.RequestDate.Value,
                    Filter.StoreId
                );

                // 3. Process Recommendations
                if (storedLines.Any())
                {
                    var supplierIds = storedLines.Where(s => s.SupplierId.HasValue).Select(s => s.SupplierId.Value).Distinct().ToList();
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

                    Recommendations = storedLines
                        .GroupBy(r => r.SupplierId)
                        .Select(g => new SupplierRecommendation
                        {
                            SupplierId = g.Key ?? 0,
                            SupplierName = g.Key.HasValue ? (supplierMap.ContainsKey(g.Key.Value) ? supplierMap[g.Key.Value] : "Unknown Supplier") : "No Supplier Assigned",
                            Items = g.Select(i => new RecommendedItem
                            {
                                ItemId = i.ItemId,
                                ItemName = i.ItemName,
                                RequiredQty = i.ShortageQty,
                                Uom = i.Uom ?? "Nos",
                                LastPurRate = i.LastPurRate
                            }).ToList()
                        })
                        .OrderBy(r => r.SupplierName)
                        .ToList();
                }

                DataLoaded = true;
                if (!Recommendations.Any())
                {
                    AlertMessage = "No purchase recommendations found for the selected criteria. (Did you check availability first?)";
                    AlertType = "info";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading purchase recommendations");
                AlertMessage = "An error occurred while loading data.";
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

        public class SearchFilter
        {
            public DateTime? RequestDate { get; set; }
            public Guid? StoreId { get; set; }
        }

        public class ShortageRow
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; }
            public decimal ShortageQty { get; set; }
            public string Uom { get; set; }
            public decimal LastPurRate { get; set; }
            public int? SupplierId { get; set; }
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
