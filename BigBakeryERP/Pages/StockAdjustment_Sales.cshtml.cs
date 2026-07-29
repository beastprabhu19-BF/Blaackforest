using System.Linq;
using System.Text;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    public class StockAdjustmentItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public decimal SystemQty { get; set; }
        public decimal? PhysicalQty { get; set; }
        public string Unit { get; set; }
        public bool IsInStock { get; set; }
    }

    [Authorize]
    public class StockAdjustmentSalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockAdjustmentSalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public StockAdjustmentSalesModel(IConfiguration configuration, ILogger<StockAdjustmentSalesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        [BindProperty]
        public List<StockAdjustmentItem> Items { get; set; } = new();

        [BindProperty]
        public string Remarks { get; set; }

        [BindProperty]
        public string EnteredBy { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime AdjDate { get; set; } = DateTime.Today;

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockAdjustment_Sales"))
                return RedirectToPage("/AccessDenied");

            await LoadItemsAsync();
            return Page();
        }

        private async Task LoadItemsAsync()
        {
            var tenantId = GetTenantId();
            var companyId = GetCompanyId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Load ALL items and join with stock to see current qty
                const string sql = @"
                    SELECT i.itemid, i.categoryid, c.category, i.itemname, s.quantity, 
                           COALESCE(u.""UomName"", i.uom, 'Nos') as unit
                    FROM public.tblitems i
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tblstock s ON i.itemid = s.itemid AND s.""TenantId"" = @Tid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE i.""CompanyId"" = @Cid
                    ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Tid", tenantId);
                cmd.Parameters.AddWithValue("@Cid", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string qtyStr = reader.IsDBNull(4) ? "0" : reader.GetValue(4).ToString();
                    decimal.TryParse(qtyStr, out decimal qty);

                    Items.Add(new StockAdjustmentItem
                    {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        SystemQty = qty,
                        PhysicalQty = null, // Leave null so fields load empty with placeholder
                        Unit = reader.IsDBNull(5) ? "Nos" : reader.GetString(5),
                        IsInStock = qty > 0
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items for adjustment"); }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var tenantId = GetTenantId();
            var companyId = GetCompanyId();

            if (!await _permissionService.CanAddAsync(User, "/StockAdjustment_Sales"))
                return RedirectToPage("/AccessDenied");

            if (Items == null || Items.Count == 0) return Page();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var trans = await con.BeginTransactionAsync();

                try
                {
                    // 1. Insert Header
                    const string insertHeader = @"
                        INSERT INTO public.tblstockadjustment (adjustment_date, adjustment_by, remarks, ""CompanyId"", ""TenantId"")
                        VALUES (@Date, @User, @Remarks, @Cid, @Tid) RETURNING adjustmentid";
                    
                    int adjId;
                    await using (var cmd = new NpgsqlCommand(insertHeader, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@Date", AdjDate);
                        cmd.Parameters.AddWithValue("@User", EnteredBy ?? "System");
                        cmd.Parameters.AddWithValue("@Remarks", Remarks ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@Tid", tenantId);
                        adjId = (int)await cmd.ExecuteScalarAsync();
                    }

                    // 2. Process Items (Optimized chunked batch UPSERT and variance-only insertions)
                    var itemsToAdjust = Items.Where(item => item.PhysicalQty.HasValue && item.PhysicalQty.Value != item.SystemQty).ToList();
                    
                    if (itemsToAdjust.Any())
                    {
                        const int batchSize = 100;
                        for (int chunkStart = 0; chunkStart < itemsToAdjust.Count; chunkStart += batchSize)
                        {
                            var chunk = itemsToAdjust.Skip(chunkStart).Take(batchSize).ToList();
                            var sqlBuilder = new StringBuilder();
                            await using (var cmd = new NpgsqlCommand("", con, trans))
                            {
                                cmd.Parameters.AddWithValue("@AdjId", adjId);
                                cmd.Parameters.AddWithValue("@Cid", companyId);
                                cmd.Parameters.AddWithValue("@Tid", tenantId);
                                
                                for (int i = 0; i < chunk.Count; i++)
                                {
                                    var item = chunk[i];
                                    decimal physQty = item.PhysicalQty ?? 0m;
                                    decimal variance = physQty - item.SystemQty;
                                    
                                    sqlBuilder.AppendLine($@"
                                        INSERT INTO public.tbltransstockadjustment (adjustmentid, itemid, categoryid, system_qty, physical_qty, variance, ""CompanyId"", ""TenantId"")
                                        VALUES (@AdjId, @ItemId_{i}, @CatId_{i}, @Sys_{i}, @Phys_{i}, @Var_{i}, @Cid, @Tid);
                                        
                                        UPDATE public.tblstock 
                                        SET quantity = @Qty_{i} 
                                        WHERE itemid = @ItemId_{i} AND ""TenantId"" = @Tid;
                                        
                                        INSERT INTO public.tblstock (itemid, categoryid, quantity, ""CompanyId"", ""TenantId"")
                                        SELECT @ItemId_{i}, @CatId_{i}, @Qty_{i}, @Cid, @Tid
                                        WHERE NOT EXISTS (
                                            SELECT 1 FROM public.tblstock 
                                            WHERE itemid = @ItemId_{i} AND ""TenantId"" = @Tid
                                        );");
                                        
                                    cmd.Parameters.AddWithValue($"@ItemId_{i}", item.ItemId);
                                    cmd.Parameters.AddWithValue($"@CatId_{i}", item.CategoryId);
                                    cmd.Parameters.AddWithValue($"@Sys_{i}", item.SystemQty);
                                    cmd.Parameters.AddWithValue($"@Phys_{i}", physQty);
                                    cmd.Parameters.AddWithValue($"@Var_{i}", variance);
                                    cmd.Parameters.AddWithValue($"@Qty_{i}", physQty.ToString());
                                }
                                
                                cmd.CommandText = sqlBuilder.ToString();
                                await cmd.ExecuteNonQueryAsync();
                            }
                        }
                    }

                    await trans.CommitAsync();

                    TempData["SuccessMessage"] = "Stock adjusted successfully!";
                    return RedirectToPage("/FinalSettlement_Sales", new { BusinessDate = AdjDate.ToString("yyyy-MM-dd") });
                }
                catch (Exception ex)
                {
                    await trans.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing stock adjustment");
                ModelState.AddModelError("", "Transaction failed: " + ex.Message);
                return Page();
            }
        }
    }
}
