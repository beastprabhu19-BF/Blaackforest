using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class ProductionReceivedEntryItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public string Unit { get; set; }
        public decimal TransferredQty { get; set; } // Qty sent from Store
        public decimal ReceivedQty { get; set; }
        public decimal DamageQty { get; set; }
        public decimal MissingQty { get; set; }
    }

    public class ProductionGoodsReceivedEntryProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionGoodsReceivedEntryProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        [BindProperty(SupportsGet = true)]
        public string DcNo { get; set; }

        [BindProperty]
        public string ReceivedBy { get; set; }

        [BindProperty]
        public List<ProductionReceivedEntryItem> Items { get; set; } = new();

        public ProductionGoodsReceivedEntryProductionModel(IConfiguration configuration, ILogger<ProductionGoodsReceivedEntryProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/ProductionGoodsReceived_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (TempData["SecureDcNo"] != null)
            {
                DcNo = TempData["SecureDcNo"].ToString();
                TempData.Keep("SecureDcNo");
            }

            if (string.IsNullOrEmpty(DcNo))
            {
                return RedirectToPage("/ProductionGoodsReceived_Production");
            }

            var companyId = GetCompanyId();
            
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Read from tbltransstoreproductiontransfer
                const string sql = @"
                    SELECT 
                        t.itemid,
                        t.categoryid,
                        c.""IngreCategory"" as category,
                        i.""IngredientName"" as itemname,
                        COALESCE(u.""UomName"", i.""Units"", 'Nos') as unit,
                        t.transfer_qty
                    FROM public.tbltransstoreproductiontransfer t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON i.""IngCatID"" = c.""IngCatID""
                    JOIN public.tblstoreproductiontransfer g ON t.transfer_id = g.transfer_id AND t.""CompanyId"" = g.""CompanyId""
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE g.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", DcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Items.Add(new ProductionReceivedEntryItem
                    {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        Unit = reader.GetString(4),
                        TransferredQty = reader.GetDecimal(5),
                        ReceivedQty = 0 // Default to 0, user must fill
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading items for Production Goods Received Entry. DC: {DcNo}", DcNo);
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/ProductionGoodsReceived_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId == Guid.Empty || tenantId == Guid.Empty)
            {
                return RedirectToPage("/ProductionGoodsReceived_Production");
            }

            // Validation: Transferred = Received + Damage + Missing
            foreach (var item in Items)
            {
                decimal total = item.ReceivedQty + item.DamageQty + item.MissingQty;
                // Allow small precision diff
                if (Math.Abs(item.TransferredQty - total) > 0.001m)
                {
                    ModelState.AddModelError("", $"Error: Item {item.ItemName} mismatch. Sent: {item.TransferredQty}, Accounted: {total}");
                    return Page();
                }
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            Guid? productionId = null;
            Guid? storeId = null;
            string productionName = "";

            // Fetch info from existing Transfer Header
            const string fetchInfoSql = @"SELECT productionid, storeid, production_name FROM public.tblstoreproductiontransfer WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId";

            await using (var infoCmd = new NpgsqlCommand(fetchInfoSql, con))
            {
                infoCmd.Parameters.AddWithValue("@DcNo", DcNo);
                infoCmd.Parameters.AddWithValue("@CompanyId", companyId);
                using (var reader = await infoCmd.ExecuteReaderAsync())
                {
                    if (await reader.ReadAsync())
                    {
                        if (!reader.IsDBNull(0)) productionId = reader.GetGuid(0);
                        if (!reader.IsDBNull(1)) storeId = reader.GetGuid(1);
                        productionName = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    }
                }
            }

            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                // A. INSERT HEADER (tblstoreproductiongoodreceived)
                const string insertHeaderSql = @"
                    INSERT INTO public.tblstoreproductiongoodreceived (
                        dc_no, productionid, productionname, storeid, ""TenantId"", ""CompanyId"", received_by
                    ) VALUES (
                        @DcNo, @ProductionId, @ProductionName, @StoreId, @TenantId, @CompanyId, @ReceivedBy
                    ) RETURNING received_id;";

                int receivedId;
                await using (var headCmd = new NpgsqlCommand(insertHeaderSql, con, transaction))
                {
                    headCmd.Parameters.AddWithValue("@DcNo", DcNo);
                    headCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                    headCmd.Parameters.AddWithValue("@ProductionName", productionName);
                    headCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                    headCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    headCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    headCmd.Parameters.AddWithValue("@ReceivedBy", (object?)ReceivedBy ?? DBNull.Value);
                    
                    var res = await headCmd.ExecuteScalarAsync();
                    receivedId = (int)res;
                }

                // B. LOOP ITEMS (tbltransstoreproductiongoodreceived) + UPDATE STOCK (tblproductionqty)
                const string insertDetailSql = @"
                    INSERT INTO public.tbltransstoreproductiongoodreceived (
                        received_id, itemid, categoryid, unit,
                        order_qty, received_qty, damage_qty, missing_qty,
                        ""TenantId"", ""CompanyId""
                    ) VALUES (
                        @ReceivedId, @ItemId, @CategoryId, @Unit,
                        @OrderQty, @ReceivedQty, @DamageQty, @MissingQty,
                        @TenantId, @CompanyId
                    );";

                // Stock update: tblproductionstoreqty (INCREASE) - Replaces tblproductionqty
                const string checkProdStockSql = @"SELECT stockid FROM public.tblproductionstoreqty 
                                                  WHERE itemid = @ItemId 
                                                  AND ""CompanyId"" = @CompanyId 
                                                  AND (productionid = @ProductionId OR (productionid IS NULL AND @ProductionId IS NULL))";
                
                const string updateProdStockSql = @"UPDATE public.tblproductionstoreqty 
                                                   SET quantity = quantity + @Qty,
                                                       updated_at = NOW()
                                                   WHERE stockid = @StockId";
                
                const string insertProdStockSql = @"INSERT INTO public.tblproductionstoreqty(
                                                       itemid, categoryid, quantity, productionid, ""TenantId"", ""CompanyId""
                                                   ) 
                                                   VALUES (
                                                       @ItemId, @CategoryId, @Qty, @ProductionId, @TenantId, @CompanyId
                                                   )";


                foreach (var item in Items)
                {
                    // 1. Insert Detail
                    await using (var detCmd = new NpgsqlCommand(insertDetailSql, con, transaction))
                    {
                        detCmd.Parameters.AddWithValue("@ReceivedId", receivedId);
                        detCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        detCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                        detCmd.Parameters.AddWithValue("@Unit", item.Unit);
                        detCmd.Parameters.AddWithValue("@OrderQty", item.TransferredQty);
                        detCmd.Parameters.AddWithValue("@ReceivedQty", item.ReceivedQty);
                        detCmd.Parameters.AddWithValue("@DamageQty", item.DamageQty);
                        detCmd.Parameters.AddWithValue("@MissingQty", item.MissingQty);
                        detCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        detCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await detCmd.ExecuteNonQueryAsync();
                    }

                    // 2. Update Production Stock (Increase) - tblproductionstoreqty
                    if (item.ReceivedQty > 0)
                    {
                        int? existingStockId = null;
                        await using (var checkCmd = new NpgsqlCommand(checkProdStockSql, con, transaction))
                        {
                            checkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            checkCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                            var res = await checkCmd.ExecuteScalarAsync();
                            if (res != null && res != DBNull.Value)
                            {
                                existingStockId = Convert.ToInt32(res);
                            }
                        }

                        if (existingStockId.HasValue)
                        {
                            await using (var updateCmd = new NpgsqlCommand(updateProdStockSql, con, transaction))
                            {
                                updateCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                                updateCmd.Parameters.AddWithValue("@StockId", existingStockId.Value);
                                await updateCmd.ExecuteNonQueryAsync();
                            }
                        }
                        else
                        {
                            await using (var insertCmd = new NpgsqlCommand(insertProdStockSql, con, transaction))
                            {
                                insertCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                insertCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                                insertCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                                insertCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                                insertCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                await insertCmd.ExecuteNonQueryAsync();
                            }
                        }
                    }
                }

                // C. UPDATE TRANSFER STATUS (tblstoreproductiontransfer)
                const string updateTransferStatusSql = @"
                    UPDATE public.tblstoreproductiontransfer 
                    SET status = 'Received' 
                    WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId;";

                await using (var statusCmd = new NpgsqlCommand(updateTransferStatusSql, con, transaction))
                {
                    statusCmd.Parameters.AddWithValue("@DcNo", DcNo);
                    statusCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await statusCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                _logger.LogInformation("Production Goods Received Entry saved. DC: {DcNo}", DcNo);

                return RedirectToPage("/ProductionGoodsReceived_Production");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving Production Goods Received Entry for DC: {DcNo}", DcNo);
                return Page();
            }
        }
    }
}
