using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class StockReceivedEntryItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public string Unit { get; set; }
        public decimal OrderedQty { get; set; }
        public decimal SentQty { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal DamageQty { get; set; }
        public decimal MissingQty { get; set; }
    }

    public class StockGoodsReceivedEntryModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockGoodsReceivedEntryModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty(SupportsGet = true)]
        public string DcNo { get; set; }

        [BindProperty]
        public string Remarks { get; set; }

        [BindProperty]
        public string ReceivedBy { get; set; }

        [BindProperty]
        public List<StockReceivedEntryItem> Items { get; set; } = new();

        public StockGoodsReceivedEntryModel(IConfiguration configuration, ILogger<StockGoodsReceivedEntryModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (TempData["SecureDcNo"] != null)
            {
                DcNo = TempData["SecureDcNo"].ToString();
                TempData.Keep("SecureDcNo");
            }

            if (string.IsNullOrEmpty(DcNo))
            {
                return RedirectToPage("/StockGoodsReceived_Sales");
            }

            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Updated to use tbltransstockgoodstransfer and ingredient tables
                const string sql = @"
                    SELECT 
                        t.itemid,
                        t.categoryid,
                        c.""IngreCategory"" as category,
                        i.""IngredientName"" as itemname,
                        COALESCE(u.""UomName"", i.""Units"", 'Nos') as unit,
                        t.order_qty,
                        t.received_qty
                    FROM public.tbltransstockgoodstransfer t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE t.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", DcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Items.Add(new StockReceivedEntryItem
                    {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        Unit = reader.GetString(4),
                        OrderedQty = reader.GetDecimal(5),
                        SentQty = reader.GetDecimal(6),
                        ReceivedQty = 0
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading items for Stock Goods Received Entry. DC: {DcNo}", DcNo);
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId == Guid.Empty || tenantId == Guid.Empty)
            {
                return RedirectToPage("/StockGoodsReceived_Sales");
            }

            foreach (var item in Items)
            {
                decimal total = item.ReceivedQty + item.DamageQty + item.MissingQty;
                if (item.SentQty != total)
                {
                    ModelState.AddModelError("", $"Error: Item {item.ItemName} mismatch. Sent: {item.SentQty}, Accounted: {total}");
                    return Page();
                }
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string branchCode = "", requestNo = "";
            const string fetchInfoSql = @"SELECT branchcode, requestno FROM public.tblstockgoodstransfer WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId";

            await using (var infoCmd = new NpgsqlCommand(fetchInfoSql, con))
            {
                infoCmd.Parameters.AddWithValue("@DcNo", DcNo);
                infoCmd.Parameters.AddWithValue("@CompanyId", companyId);
                using (var reader = await infoCmd.ExecuteReaderAsync())
                {
                    if (await reader.ReadAsync())
                    {
                        branchCode = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        requestNo = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    }
                }
            }

            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                // A. INSERT HEADER (tblstockgoodreceived)
                const string insertHeaderSql = @"
                    INSERT INTO public.tblstockgoodreceived (
                        requestno, branchcode, branchreqno, dc_no, receivedby, ""TenantId"", ""CompanyId""
                    ) VALUES (
                        @RequestNo, @BranchCode, @BranchReqNo, @DcNo, @ReceivedBy, @TenantId, @CompanyId
                    );";

                await using (var headCmd = new NpgsqlCommand(insertHeaderSql, con, transaction))
                {
                    headCmd.Parameters.AddWithValue("@RequestNo", requestNo);
                    headCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                    headCmd.Parameters.AddWithValue("@BranchReqNo", requestNo);
                    headCmd.Parameters.AddWithValue("@DcNo", DcNo);
                    headCmd.Parameters.AddWithValue("@ReceivedBy", ReceivedBy ?? string.Empty);
                    headCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    headCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await headCmd.ExecuteNonQueryAsync();
                }

                // Fetch StoreId for current tenant
                Guid? storeId = null;
                const string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                await using (var storeCmd = new NpgsqlCommand(storeSql, con, transaction))
                {
                    storeCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    var result = await storeCmd.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value)
                    {
                        storeId = (Guid)result;
                    }
                }

                // SQL Helpers for Main Store Stock Update (tblstoreqty) - DECREASE
                const string decreaseMainStoreSql = @"UPDATE public.tblstoreqty 
                                                      SET store_qty = store_qty - @Qty 
                                                      WHERE itemid = @ItemId 
                                                      AND ""CompanyId"" = @CompanyId 
                                                      AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";

                // SQL Helpers for Branch Store Stock Update (tblstorestock) - INCREASE
                const string checkBranchStockSql = @"SELECT stockid FROM public.tblstorestock 
                                                     WHERE itemid = @ItemId 
                                                     AND ""TenantId"" = @TenantId 
                                                     AND ""CompanyId"" = @CompanyId";
                const string updateBranchStockSql = @"UPDATE public.tblstorestock 
                                                      SET quantity = CAST(quantity AS NUMERIC) + @Qty 
                                                      WHERE itemid = @ItemId 
                                                      AND ""TenantId"" = @TenantId 
                                                      AND ""CompanyId"" = @CompanyId";
                const string insertBranchStockSql = @"INSERT INTO public.tblstorestock (itemid, categoryid, quantity, ""TenantId"", ""CompanyId"") 
                                                      VALUES (@ItemId, @CategoryId, @Qty, @TenantId, @CompanyId);";

                // B. LOOP ITEMS (tbltransstockgoodreceived)
                const string insertTransReceivedSql = @"
                    INSERT INTO public.tbltransstockgoodreceived (
                        categoryid, itemid, order_qty, received_qty, 
                        branchcode, damage_qty, missing_qty, ""TenantId"", dc_no
                    ) VALUES (
                        @CategoryId,
                        @ItemId, @OrderQty, @ReceivedQty, 
                        @BranchCode, @DamageQty, @MissingQty, @TenantId, @DcNo
                    );";

                foreach (var item in Items)
                {
                    // 1. Insert Detail
                    await using (var transCmd = new NpgsqlCommand(insertTransReceivedSql, con, transaction))
                    {
                        transCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        transCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                        transCmd.Parameters.AddWithValue("@OrderQty", item.OrderedQty);
                        transCmd.Parameters.AddWithValue("@ReceivedQty", item.ReceivedQty);
                        transCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                        transCmd.Parameters.AddWithValue("@DamageQty", item.DamageQty);
                        transCmd.Parameters.AddWithValue("@MissingQty", item.MissingQty);
                        transCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        transCmd.Parameters.AddWithValue("@DcNo", DcNo);
                        await transCmd.ExecuteNonQueryAsync();
                    }

                    // 2. Decrease Main Store Stock (tblstoreqty)
                    if (item.ReceivedQty > 0)
                    {
                        await using (var decreaseCmd = new NpgsqlCommand(decreaseMainStoreSql, con, transaction))
                        {
                            decreaseCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            decreaseCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            decreaseCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            decreaseCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            await decreaseCmd.ExecuteNonQueryAsync();
                        }

                        // 3. Conditional Stock Update (tblstock if mapped, otherwise tblstorestock)
                        int? mappedItemId = null;
                        const string getMappingSql = @"SELECT ""ItemId"" FROM public.tblstoreshopitemmapping WHERE ""IngredientId"" = @IngredientId AND ""CompanyId"" = @CompanyId LIMIT 1";
                        await using (var mapCmd = new NpgsqlCommand(getMappingSql, con, transaction))
                        {
                            mapCmd.Parameters.AddWithValue("@IngredientId", item.ItemId);
                            mapCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            var res = await mapCmd.ExecuteScalarAsync();
                            if (res != null && res != DBNull.Value)
                            {
                                mappedItemId = Convert.ToInt32(res);
                            }
                        }

                        if (mappedItemId.HasValue)
                        {
                            // A. Fetch Mapped Finished Good Category ID
                            int mappedCategoryId = 0;
                            const string getCatSql = @"SELECT ""categoryid"" FROM public.tblitems WHERE ""itemid"" = @ItemId LIMIT 1";
                            await using (var catCmd = new NpgsqlCommand(getCatSql, con, transaction))
                            {
                                catCmd.Parameters.AddWithValue("@ItemId", mappedItemId.Value);
                                var res = await catCmd.ExecuteScalarAsync();
                                if (res != null && res != DBNull.Value)
                                {
                                    mappedCategoryId = Convert.ToInt32(res);
                                }
                            }

                            // B. Update Branch Finished Item Stock (tblstock)
                            bool finishedStockExists = false;
                            const string checkFinishedStockSql = @"SELECT stockid FROM public.tblstock WHERE itemid = @ItemId AND ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                            await using (var checkFinishedCmd = new NpgsqlCommand(checkFinishedStockSql, con, transaction))
                            {
                                checkFinishedCmd.Parameters.AddWithValue("@ItemId", mappedItemId.Value);
                                checkFinishedCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                checkFinishedCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                var res = await checkFinishedCmd.ExecuteScalarAsync();
                                if (res != null) finishedStockExists = true;
                            }

                            if (finishedStockExists)
                            {
                                const string updateFinishedStockSql = @"UPDATE public.tblstock SET quantity = CAST((CAST(COALESCE(quantity, '0') AS NUMERIC) + @Qty) AS VARCHAR) WHERE itemid = @ItemId AND ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                                await using (var updateFinishedCmd = new NpgsqlCommand(updateFinishedStockSql, con, transaction))
                                {
                                    updateFinishedCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                                    updateFinishedCmd.Parameters.AddWithValue("@ItemId", mappedItemId.Value);
                                    updateFinishedCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                    updateFinishedCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                    await updateFinishedCmd.ExecuteNonQueryAsync();
                                }
                            }
                            else
                            {
                                const string insertFinishedStockSql = @"INSERT INTO public.tblstock (itemid, categoryid, quantity, ""TenantId"", ""CompanyId"") VALUES (@ItemId, @CategoryId, CAST(@Qty AS VARCHAR), @TenantId, @CompanyId)";
                                await using (var insertFinishedCmd = new NpgsqlCommand(insertFinishedStockSql, con, transaction))
                                {
                                    insertFinishedCmd.Parameters.AddWithValue("@ItemId", mappedItemId.Value);
                                    insertFinishedCmd.Parameters.AddWithValue("@CategoryId", mappedCategoryId);
                                    insertFinishedCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                                    insertFinishedCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                    insertFinishedCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                    await insertFinishedCmd.ExecuteNonQueryAsync();
                                }
                            }
                        }
                        else
                        {
                            // C. Default: Increase Branch Store Stock (tblstorestock)
                            bool branchStockExists = false;
                            await using (var checkCmd = new NpgsqlCommand(checkBranchStockSql, con, transaction))
                            {
                                checkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                checkCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                var res = await checkCmd.ExecuteScalarAsync();
                                if (res != null) branchStockExists = true;
                            }

                            if (branchStockExists)
                            {
                                await using (var updateCmd = new NpgsqlCommand(updateBranchStockSql, con, transaction))
                                {
                                    updateCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                                    updateCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                    updateCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                    updateCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                    await updateCmd.ExecuteNonQueryAsync();
                                }
                            }
                            else
                            {
                                await using (var insertCmd = new NpgsqlCommand(insertBranchStockSql, con, transaction))
                                {
                                    insertCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                    insertCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                                    insertCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                                    insertCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                    insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                    await insertCmd.ExecuteNonQueryAsync();
                                }
                            }
                        }
                    }
                }

                // C. UPDATE DC STATUS (tblstockgoodstransfer)
                const string updateTransferStatusSql = @"
                    UPDATE public.tblstockgoodstransfer 
                    SET status = 'Received' 
                    WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId;";

                await using (var statusCmd = new NpgsqlCommand(updateTransferStatusSql, con, transaction))
                {
                    statusCmd.Parameters.AddWithValue("@DcNo", DcNo);
                    statusCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await statusCmd.ExecuteNonQueryAsync();
                }

                // D. UPDATE ORIGINAL REQUEST STATUS (tblstockpurchaserequest)
                const string updateReqStatusSql = @"
                    UPDATE public.tblstockpurchaserequest
                    SET status = 'Received'
                    WHERE requestno = @RequestNo 
                      AND ""CompanyId"" = @CompanyId;";

                await using (var reqStatusCmd = new NpgsqlCommand(updateReqStatusSql, con, transaction))
                {
                    reqStatusCmd.Parameters.AddWithValue("@RequestNo", requestNo);
                    reqStatusCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await reqStatusCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                _logger.LogInformation("Stock Goods Received Entry saved. DC: {DcNo}, Req: {ReqNo} updated to Received.", DcNo, requestNo);

                return RedirectToPage("/StockGoodsReceived_Sales");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving Stock Goods Received Entry for DC: {DcNo}", DcNo);
                return Page();
            }
        }
    }
}
