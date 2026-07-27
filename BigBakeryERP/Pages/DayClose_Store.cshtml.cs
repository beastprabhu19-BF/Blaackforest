using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class DayCloseStoreModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DayCloseStoreModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public DayCloseStoreModel(IConfiguration configuration, ILogger<DayCloseStoreModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        [BindProperty(SupportsGet = true)]
        public DateTime SelectedDate { get; set; } = DateTime.Today;

        public List<DayCloseItem> DayCloseItems { get; set; } = new List<DayCloseItem>();
        public bool IsClosed { get; set; } = false;
        public string Message { get; set; }

        public class DayCloseItem
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; }
            public string Unit { get; set; }
            public decimal LastPurRate { get; set; }
            public decimal OpeningQty { get; set; }
            public decimal OpeningValue { get; set; }
            public decimal ReceivedQty { get; set; }
            public decimal ReceivedValue { get; set; }
            public decimal TransferredQty { get; set; }
            public decimal TransferredValue { get; set; }
            public decimal ClosingQty { get; set; }
            public decimal ClosingValue { get; set; }
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/DayClose_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;
            if (companyId == Guid.Empty || tenantId == null) return RedirectToPage("/Login");

            await LoadData(companyId, tenantId.Value);
            return Page();
        }

        private async Task LoadData(Guid companyId, Guid tenantId)
        {
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // 1. Check if already closed
            const string checkSql = @"SELECT COUNT(*) FROM public.tblstoredayclose WHERE ""Date"" = @Date AND ""CompanyId"" = @CompanyId AND ""TenantId"" = @TenantId";
            await using (var cmd = new NpgsqlCommand(checkSql, con))
            {
                cmd.Parameters.AddWithValue("@Date", SelectedDate);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                if (count > 0)
                {
                    IsClosed = true;
                    Message = "Day Close already completed for this date.";
                    await LoadExistingData(con, companyId, tenantId);
                }
                else
                {
                    IsClosed = false;
                    await CalculatePreviewData(con, companyId, tenantId);
                }
            }
        }

        private async Task LoadExistingData(NpgsqlConnection con, Guid companyId, Guid tenantId)
        {
            const string sql = @"
                SELECT c.""ItemId"", i.""IngredientName"", i.""Units"", c.""LastPurRate"", 
                       c.""OpeningQty"", c.""OpeningValue"", 
                       c.""ReceivedQty"", c.""ReceivedValue"", 
                       c.""TransferredQty"", c.""TransferredValue"", 
                       c.""ClosingQty"", c.""ClosingValue""
                FROM public.tblstoredayclose c
                JOIN public.tblingridents i ON c.""ItemId"" = i.""IngridID""
                WHERE c.""Date"" = @Date AND c.""CompanyId"" = @CompanyId AND c.""TenantId"" = @TenantId
                ORDER BY i.""IngredientName""";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Date", SelectedDate);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@TenantId", tenantId);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                DayCloseItems.Add(new DayCloseItem
                {
                    ItemId = reader.GetInt32(0),
                    ItemName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    Unit = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    LastPurRate = reader.GetDecimal(3),
                    OpeningQty = reader.GetDecimal(4),
                    OpeningValue = reader.GetDecimal(5),
                    ReceivedQty = reader.GetDecimal(6),
                    ReceivedValue = reader.GetDecimal(7),
                    TransferredQty = reader.GetDecimal(8),
                    TransferredValue = reader.GetDecimal(9),
                    ClosingQty = reader.GetDecimal(10),
                    ClosingValue = reader.GetDecimal(11)
                });
            }
        }

        private async Task CalculatePreviewData(NpgsqlConnection con, Guid companyId, Guid tenantId)
        {
            // PERFORMANCE FIX: Use a single optimized query instead of looping through items.
            // 1. Ingredients Master
            // 2. Today's Purchases (Received)
            // 3. Today's Production Transfers (Transferred Out)
            // 4. Today's Branch Transfers (Transferred Out)
            // 5. Current Live Stock (Fallback Opening)
            // 6. Previous Day's Closing (Opening)

            const string sql = @"
                WITH 
                -- 1. Today's Purchases
                TodayReceived AS (
                    SELECT t.""IngredientId"", COALESCE(SUM(t.""Qty""::numeric), 0) as Qty
                    FROM public.tbltranskitchenpurchase_prodcntrl t
                    JOIN public.tblkitchenpurchase_prodcntrl h ON t.""PurchaseId"" = h.""purchaseId""
                    WHERE h.""BillDate""::date = @Date AND h.""CompanyId"" = @CompanyId
                    GROUP BY t.""IngredientId""
                ),
                -- 2. Today's Production Transfers
                TodayProdTransfer AS (
                    SELECT t.itemid, COALESCE(SUM(t.transfer_qty::numeric), 0) as Qty
                    FROM public.tbltransstoreproductiontransfer t
                    JOIN public.tblstoreproductiontransfer h ON t.transfer_id = h.transfer_id
                    WHERE h.dc_date::date = @Date AND h.""CompanyId"" = @CompanyId
                    GROUP BY t.itemid
                ),
                -- 3. Today's Branch Transfers
                TodayBranchTransfer AS (
                    SELECT t.itemid, COALESCE(SUM(t.received_qty::numeric), 0) as Qty
                    FROM public.tbltransstockgoodstransfer t
                    JOIN public.tblstockgoodstransfer h ON t.dc_no = h.dc_no
                    WHERE h.dc_date::date = @Date AND h.""CompanyId"" = @CompanyId
                    GROUP BY t.itemid
                ),
                -- 4. Latest Previous Day Close (For Opening Stock)
                LastClose AS (
                    SELECT DISTINCT ON (""ItemId"") ""ItemId"", ""ClosingQty""
                    FROM public.tblstoredayclose
                    WHERE ""CompanyId"" = @CompanyId AND ""Date"" < @Date
                    ORDER BY ""ItemId"", ""Date"" DESC
                ),
                -- 5. Current Live Stock (Fallback)
                LiveStock AS (
                    SELECT itemid, store_qty::numeric as Qty
                    FROM public.tblstoreqty
                    WHERE ""CompanyId"" = @CompanyId 
                    AND (storeid = (SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId LIMIT 1) 
                         OR storeid IS NULL)
                )

                SELECT 
                    i.""IngridID"", 
                    i.""IngredientName"", 
                    i.""Units"", 
                    COALESCE(i.""LastPurRate""::numeric, 0) as LastPurRate,
                    
                    -- Received (Purchases)
                    COALESCE(r.Qty, 0) as ReceivedQty,
                    
                    -- Transferred (Production + Branch)
                    COALESCE(tp.Qty, 0) + COALESCE(tb.Qty, 0) as TransferredQty,
                    
                    -- Opening Stock Logic
                    CASE 
                        WHEN lc.""ClosingQty"" IS NOT NULL THEN lc.""ClosingQty""
                        ELSE COALESCE(ls.Qty, 0) -- Fallback to Current Stock
                    END as OpeningQty,
                    
                    -- Flag to know if we used fallback (optional for debugging)
                    CASE WHEN lc.""ClosingQty"" IS NOT NULL THEN 1 ELSE 0 END as HasHistory

                FROM public.tblingridents i
                LEFT JOIN TodayReceived r ON i.""IngridID"" = r.""IngredientId""
                LEFT JOIN TodayProdTransfer tp ON i.""IngridID"" = tp.itemid
                LEFT JOIN TodayBranchTransfer tb ON i.""IngridID"" = tb.itemid
                LEFT JOIN LastClose lc ON i.""IngridID"" = lc.""ItemId""
                LEFT JOIN LiveStock ls ON i.""IngridID"" = ls.itemid
                WHERE i.""CompanyId"" = @CompanyId
                ORDER BY i.""IngredientName""";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@TenantId", tenantId);
            cmd.Parameters.AddWithValue("@Date", SelectedDate);
            // CommandTimeout is important for heavy analytical queries, though this efficient one shouldn't need it.
            cmd.CommandTimeout = 120; 

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                int itemId = reader.GetInt32(0);
                string itemName = reader.GetString(1);
                string unit = reader.IsDBNull(2) ? "" : reader.GetString(2);
                decimal rate = reader.GetDecimal(3);
                
                decimal receivedQty = reader.GetDecimal(4);
                decimal transferredQty = reader.GetDecimal(5);
                decimal openingQty = reader.GetDecimal(6);
                
                // Calculate Closing
                decimal closingQty = openingQty + receivedQty - transferredQty;

                DayCloseItems.Add(new DayCloseItem
                {
                    ItemId = itemId,
                    ItemName = itemName,
                    Unit = unit,
                    LastPurRate = rate,
                    OpeningQty = openingQty,
                    OpeningValue = openingQty * rate,
                    ReceivedQty = receivedQty,
                    ReceivedValue = receivedQty * rate,
                    TransferredQty = transferredQty,
                    TransferredValue = transferredQty * rate,
                    ClosingQty = closingQty,
                    ClosingValue = closingQty * rate
                });
            }
        }

        [BindProperty]
        public string ClosingPersonName { get; set; }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/DayClose_Store"))
            {
                Message = "You do not have permission to perform Day Close.";
                return Page();
            }

            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;
            if (companyId == Guid.Empty || tenantId == null) return RedirectToPage("/Login");

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            
            // Check existence
             const string checkSql = @"SELECT COUNT(*) FROM public.tblstoredayclose WHERE ""Date"" = @Date AND ""CompanyId"" = @CompanyId AND ""TenantId"" = @TenantId";
            await using (var cmd = new NpgsqlCommand(checkSql, con))
            {
                cmd.Parameters.AddWithValue("@Date", SelectedDate);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                if (count > 0)
                {
                    Message = "Data already exists for this date.";
                    return RedirectToPage();
                }
            }

            // Get Production/Store Name
            string storeName = "Store";
            Guid? storeId = null;
            const string storeSql = @"SELECT ""BranchName"", storeid FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId";
            await using (var cmd = new NpgsqlCommand(storeSql, con))
            {
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                     storeName = reader.IsDBNull(0) ? "Store" : reader.GetString(0);
                     if (!reader.IsDBNull(1)) storeId = reader.GetGuid(1);
                }
            }


            await CalculatePreviewData(con, companyId, tenantId.Value); 

            await using var transaction = await con.BeginTransactionAsync();
            try
            {
                // Optimized Bulk Insert using COPY
                // This is much faster than running 2000+ individual INSERT statements.
                using (var writer = con.BeginBinaryImport(@"
                    COPY public.tblstoredayclose (
                        ""Date"", ""StoreId"", ""StoreName"", ""ItemId"", 
                        ""OpeningQty"", ""OpeningValue"", 
                        ""ReceivedQty"", ""ReceivedValue"", 
                        ""TransferredQty"", ""TransferredValue"", 
                        ""ClosingQty"", ""ClosingValue"", 
                        ""LastPurRate"", ""CompanyId"", ""TenantId"",
                        ""DayClosingPerson""
                    ) FROM STDIN (FORMAT BINARY)"))
                {
                    foreach (var item in DayCloseItems)
                    {
                        writer.StartRow();
                        writer.Write(SelectedDate, NpgsqlTypes.NpgsqlDbType.Date);
                        
                        if (storeId.HasValue) writer.Write(storeId.Value, NpgsqlTypes.NpgsqlDbType.Uuid);
                        else writer.WriteNull();

                        writer.Write(storeName, NpgsqlTypes.NpgsqlDbType.Varchar);
                        writer.Write(item.ItemId, NpgsqlTypes.NpgsqlDbType.Integer);
                        
                        writer.Write(Math.Round(item.OpeningQty, 3), NpgsqlTypes.NpgsqlDbType.Numeric);
                        writer.Write(Math.Round(item.OpeningValue, 2), NpgsqlTypes.NpgsqlDbType.Numeric);
                        writer.Write(Math.Round(item.ReceivedQty, 3), NpgsqlTypes.NpgsqlDbType.Numeric);
                        writer.Write(Math.Round(item.ReceivedValue, 2), NpgsqlTypes.NpgsqlDbType.Numeric);
                        writer.Write(Math.Round(item.TransferredQty, 3), NpgsqlTypes.NpgsqlDbType.Numeric);
                        writer.Write(Math.Round(item.TransferredValue, 2), NpgsqlTypes.NpgsqlDbType.Numeric);
                        writer.Write(Math.Round(item.ClosingQty, 3), NpgsqlTypes.NpgsqlDbType.Numeric);
                        writer.Write(Math.Round(item.ClosingValue, 2), NpgsqlTypes.NpgsqlDbType.Numeric);
                        writer.Write(Math.Round(item.LastPurRate, 2), NpgsqlTypes.NpgsqlDbType.Numeric);

                        writer.Write(companyId, NpgsqlTypes.NpgsqlDbType.Uuid);
                        writer.Write(tenantId, NpgsqlTypes.NpgsqlDbType.Uuid);
                        
                        if (!string.IsNullOrEmpty(ClosingPersonName)) writer.Write(ClosingPersonName, NpgsqlTypes.NpgsqlDbType.Varchar);
                        else writer.WriteNull();
                    }

                    await writer.CompleteAsync();
                }

                await transaction.CommitAsync();
                IsClosed = true;
                Message = "Day Close Processed Successfully!";
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error processing Day Close");
                Message = "Error: " + ex.Message;
            }

            return RedirectToPage();
        }
    }
}
