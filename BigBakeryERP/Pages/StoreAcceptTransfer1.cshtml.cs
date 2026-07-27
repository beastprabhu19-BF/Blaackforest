using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class StoreTransferItem1Model
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public decimal ProductionQty { get; set; }
        public decimal RequestedQty { get; set; }
        public decimal TransferQty { get; set; }
        public string Unit { get; set; }
        public decimal Rate { get; set; }
    }

    public class StoreAcceptTransfer1Model : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreAcceptTransfer1Model> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty]
        public string? TransferNo { get; set; }

        [BindProperty]
        public DateTime TransferDate { get; set; } = DateTime.Now;

        [BindProperty]
        public string? AcceptedBy { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? RequestNo { get; set; }

        [BindProperty]
        public List<StoreTransferItem1Model> TransferItems { get; set; } = new();

        public StoreAcceptTransfer1Model(IConfiguration configuration, ILogger<StoreAcceptTransfer1Model> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (TempData["SecureRequestNo"] != null)
            {
                RequestNo = TempData["SecureRequestNo"].ToString();
            }

            TempData.Keep("SecureRequestNo");

            if (string.IsNullOrEmpty(RequestNo))
            {
                return RedirectToPage("/StockRequestFromIcing_Store");
            }

            var companyId = GetCompanyId();
            await GenerateTransferNo(companyId);

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // 1. Get TenantId from tblingstorestockrequest
            Guid targetTenantId = Guid.Empty;
            const string getTenantSql = @"SELECT ""TenantId"" FROM public.tblingstorestockrequest WHERE ""RequestNo"" = @RequestNo AND ""CompanyId"" = @CompanyId";
            await using (var tCmd = new NpgsqlCommand(getTenantSql, con))
            {
                tCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                tCmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await tCmd.ExecuteScalarAsync();
                if (result != null) targetTenantId = (Guid)result;
            }

            // 2. Load Items from tbltransingstorestockrequest
            const string sql = @"
                SELECT 
                    t.""ItemId"",
                    t.""CategoryId"",
                    c.""IngreCategory"" as category,
                    i.""IngredientName"" as itemname,
                    COALESCE(pq.store_qty, 0) as production_qty,
                    t.""Order_Qty"",      
                    t.""Received_Qty"",   
                    COALESCE(t.""Units"", i.""Units"", 'Nos') as unit,
                    0 as rate
                FROM public.tbltransingstorestockrequest t
                JOIN public.tblingridents i ON t.""ItemId"" = i.""IngridID""
                JOIN public.tblingridentscategory c ON t.""CategoryId"" = c.""IngCatID""
                LEFT JOIN public.tblstoreqty pq ON t.""ItemId"" = pq.itemid AND pq.storeid = (SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @CompanyTenantId LIMIT 1)
                WHERE TRIM(t.""RequestId"") = TRIM(@RequestNo) 
                  AND t.""CompanyId"" = @CompanyId";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@RequestNo", RequestNo);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@CompanyTenantId", _tenantAccessor.Current?.Id ?? Guid.Empty);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var originalOrderQty = reader.GetDecimal(5);
                var alreadyReceivedQty = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6);
                var remainingQty = originalOrderQty - alreadyReceivedQty;
                if (remainingQty < 0) remainingQty = 0;

                if (remainingQty > 0)
                {
                    TransferItems.Add(new StoreTransferItem1Model
                    {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        ProductionQty = reader.GetDecimal(4),
                        RequestedQty = remainingQty,
                        Unit = reader.GetString(7),
                        Rate = reader.GetDecimal(8)
                    });
                }
            }

            return Page();
        }

        private async Task GenerateTransferNo(Guid companyId)
        {
            if (companyId == Guid.Empty)
            {
                TransferNo = "1";
                return;
            }
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT COALESCE(MAX(CAST(REGEXP_REPLACE(dc_no, '[^0-9]', '', 'g') AS INTEGER)), 0) + 1 FROM public.tblstoretoicingtransfer WHERE ""CompanyId"" = @CompanyId";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await cmd.ExecuteScalarAsync();
                TransferNo = result?.ToString() ?? "1";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Transfer No.");
                TransferNo = "1";
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            // Clear binder errors for manually set/regenerated fields
            ModelState.Remove(nameof(RequestNo));
            ModelState.Remove(nameof(TransferNo));
            ModelState.Remove(nameof(AcceptedBy));

            if (companyId == Guid.Empty || tenantId == null)
            {
                return RedirectToPage("/StockRequestFromIcing_Store");
            }

            if (string.IsNullOrEmpty(RequestNo))
            {
                if (TempData["SecureRequestNo"] != null) RequestNo = TempData["SecureRequestNo"].ToString();
                else return RedirectToPage("/StockRequestFromIcing_Store");
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // 1. Fetch Request & Requester Info
            string reqBranchName = ""; 
            Guid? targetIcingId = null; 
            Guid? targetTenantId = null;

            const string fetchIcingInfoSql = @"
                SELECT i.icingname, r.""TenantId""
                FROM public.tblingstorestockrequest r
                LEFT JOIN public.tblbranchmaster b ON r.""TenantId"" = b.""TenantId""
                LEFT JOIN public.tblicing i ON b.icingid = i.icingid
                WHERE r.""RequestNo"" = @RequestNo AND r.""CompanyId"" = @CompanyId
                LIMIT 1";
            
            await using (var infoCmd = new NpgsqlCommand(fetchIcingInfoSql, con))
            {
                infoCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                infoCmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await infoCmd.ExecuteReaderAsync();
                if(await reader.ReadAsync())
                {
                    reqBranchName = reader.IsDBNull(0) ? "Icing" : reader.GetString(0);
                    if(!reader.IsDBNull(1)) targetTenantId = reader.GetGuid(1);
                }
            }

            if(targetTenantId.HasValue)
            {
                const string getIcingIdSql = @"SELECT icingid FROM public.tblbranchmaster WHERE ""TenantId"" = @Tid";
                await using(var pidCmd = new NpgsqlCommand(getIcingIdSql, con))
                {
                    pidCmd.Parameters.AddWithValue("@Tid", targetTenantId.Value);
                    var res = await pidCmd.ExecuteScalarAsync();
                    if(res != null && res != DBNull.Value) targetIcingId = (Guid)res; 
                }
            }

            // 2. Get Source Store ID
            Guid? storeId = null;
            const string storeInfoSql = @"SELECT storeid FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId";
            await using (var prodCmd = new NpgsqlCommand(storeInfoSql, con))
            {
                prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                var res = await prodCmd.ExecuteScalarAsync();
                if (res != null && res != DBNull.Value) storeId = (Guid)res;
            }

            // --- VALIDATION PHASE: CHECK STOCK AND REQUESTED LIMITS ---
            bool hasValidationError = false;
            foreach (var item in TransferItems)
            {
                if (item.TransferQty > 0)
                {
                    decimal availableStock = 0;
                    const string checkStockSql = @"
                        SELECT COALESCE(store_qty, 0) 
                        FROM public.tblstoreqty 
                        WHERE itemid = @ItemId 
                          AND ""CompanyId"" = @CompanyId 
                          AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";

                    await using (var stockCheckCmd = new NpgsqlCommand(checkStockSql, con))
                    {
                        stockCheckCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        stockCheckCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        stockCheckCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        
                        var res = await stockCheckCmd.ExecuteScalarAsync();
                        availableStock = res != null ? Convert.ToDecimal(res) : 0;
                    }

                    if (item.TransferQty < 0)
                    {
                        ModelState.AddModelError("", $"Transfer quantity for '{item.ItemName}' cannot be negative.");
                        hasValidationError = true;
                    }

                    if (item.TransferQty > availableStock)
                    {
                        ModelState.AddModelError("", $"Transfer quantity for '{item.ItemName}' ({item.TransferQty}) cannot exceed available Store Stock ({availableStock}).");
                        hasValidationError = true;
                    }

                    if (item.TransferQty > item.RequestedQty)
                    {
                        ModelState.AddModelError("", $"Transfer quantity for '{item.ItemName}' ({item.TransferQty}) cannot exceed Requested Quantity ({item.RequestedQty}).");
                        hasValidationError = true;
                    }
                }
            }

            if (hasValidationError)
            {
                // Repopulate ProductionQty (store stock) for all items
                foreach (var item in TransferItems)
                {
                    const string getStockSql = @"
                        SELECT COALESCE(store_qty, 0) 
                        FROM public.tblstoreqty 
                        WHERE itemid = @ItemId 
                          AND ""CompanyId"" = @CompanyId 
                          AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";

                    await using (var stockCmd = new NpgsqlCommand(getStockSql, con))
                    {
                        stockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        stockCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        stockCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        
                        var res = await stockCmd.ExecuteScalarAsync();
                        item.ProductionQty = res != null ? Convert.ToDecimal(res) : 0;
                    }
                }

                TempData.Keep("SecureRequestNo");
                
                await GenerateTransferNo(companyId);
                return Page();
            }

            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                // A. Generate DC No
                const string nextNoSql = @"SELECT COALESCE(MAX(CAST(REGEXP_REPLACE(dc_no, '[^0-9]', '', 'g') AS INTEGER)), 0) + 1 FROM public.tblstoretoicingtransfer WHERE ""CompanyId"" = @CompanyId";
                string nextDcNo = "1";
                await using (var nextCmd = new NpgsqlCommand(nextNoSql, con, transaction))
                {
                    nextCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var result = await nextCmd.ExecuteScalarAsync();
                    nextDcNo = result?.ToString() ?? "1";
                }

                // Check Dispatch Setting
                bool dispatchRequired = true; // Default to true unless explicitly disabled
                const string dispatchSql = @"SELECT ""IsDispatchEnabled"" FROM tbldispatchsetting WHERE ""UrlPath"" = @UrlPath AND ""CompanyId"" = @CompanyId LIMIT 1";
                await using (var dCmd = new NpgsqlCommand(dispatchSql, con, transaction))
                {
                    dCmd.Parameters.AddWithValue("@UrlPath", "/StockRequestFromIcing_Store");
                    dCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var result = await dCmd.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value && !(bool)result)
                    {
                        dispatchRequired = false;
                    }
                }
                string newStatus = dispatchRequired ? "Transferred" : "Dispatched";

                // B. Insert Header
                int transferId = 0;
                const string headerSql = @"
                    INSERT INTO public.tblstoretoicingtransfer (
                        dc_no, dc_date, icingid, icing_name, storeid,
                        prepared_by, remarks, status, ""CompanyId"", ""TenantId""
                    ) VALUES (
                        @DcNo, @DcDate, @IcingId, @IcingName, @StoreId,
                        @PreparedBy, @Remarks, @Status, @CompanyId, @TenantId
                    ) RETURNING transfer_id;";

                await using (var headCmd = new NpgsqlCommand(headerSql, con, transaction))
                {
                    headCmd.Parameters.AddWithValue("@DcNo", nextDcNo);
                    headCmd.Parameters.AddWithValue("@DcDate", DateTime.Now);
                    headCmd.Parameters.AddWithValue("@IcingId", targetIcingId.HasValue ? (object)targetIcingId.Value : DBNull.Value);
                    headCmd.Parameters.AddWithValue("@IcingName", reqBranchName);
                    headCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                    headCmd.Parameters.AddWithValue("@PreparedBy", (object)AcceptedBy ?? DBNull.Value);
                    headCmd.Parameters.AddWithValue("@Remarks", DBNull.Value);
                    headCmd.Parameters.AddWithValue("@Status", newStatus);
                    headCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    headCmd.Parameters.AddWithValue("@TenantId", tenantId.Value); 

                    var res = await headCmd.ExecuteScalarAsync();
                    if (res != null) transferId = (int)res;
                }

                // C. Insert Details & Update Stock
                const string detailSql = @"
                    INSERT INTO public.tbltransstoretoicingtransfer (
                        transfer_id, dc_no, itemid, categoryid, transfer_qty, unit, ""CompanyId""
                    ) VALUES (
                        @TransferId, @DcNo, @ItemId, @CategoryId, @TransferQty, @Unit, @CompanyId
                    );";

                const string updateStockSql = @"
                    UPDATE public.tblstoreqty 
                    SET store_qty = store_qty - @Qty 
                    WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL));";

                const string updateRequestQtySql = @"
                    UPDATE public.tbltransingstorestockrequest
                    SET ""Received_Qty"" = COALESCE(""Received_Qty"", 0) + @Qty
                    WHERE ""RequestId"" = @RequestNo
                      AND ""ItemId"" = @ItemId 
                      AND ""CompanyId"" = @CompanyId;";

                foreach (var item in TransferItems)
                {
                    if (item.TransferQty > 0)
                    {
                        // 1. Detail
                        await using (var detCmd = new NpgsqlCommand(detailSql, con, transaction))
                        {
                            detCmd.Parameters.AddWithValue("@TransferId", transferId);
                            detCmd.Parameters.AddWithValue("@DcNo", nextDcNo);
                            detCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            detCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                            detCmd.Parameters.AddWithValue("@TransferQty", item.TransferQty);
                            detCmd.Parameters.AddWithValue("@Unit", (object)item.Unit ?? DBNull.Value);
                            detCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            await detCmd.ExecuteNonQueryAsync();
                        }

                        // 2. Stock Deduction
                        await using (var stockCmd = new NpgsqlCommand(updateStockSql, con, transaction))
                        {
                            stockCmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                            stockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            stockCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            stockCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            await stockCmd.ExecuteNonQueryAsync();
                        }

                        // 3. Request Qty Update
                        await using (var reqUpdateCmd = new NpgsqlCommand(updateRequestQtySql, con, transaction))
                        {
                            reqUpdateCmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                            reqUpdateCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                            reqUpdateCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            reqUpdateCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            await reqUpdateCmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                // D. Update Status
                const string updateReqStatusSql = @"
                    UPDATE public.tblingstorestockrequest
                    SET ""Status"" = 'Transferred'
                    WHERE ""RequestNo"" = @RequestNo 
                      AND ""CompanyId"" = @CompanyId;";

                await using (var reqStatusCmd = new NpgsqlCommand(updateReqStatusSql, con, transaction))
                {
                    reqStatusCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                    reqStatusCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await reqStatusCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                _logger.LogInformation("Icing Store Transfer {DC} saved successfully.", nextDcNo);

                return RedirectToPage("/StockRequestFromIcing_Store");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving icing store transfer.");
                return Page();
            }
        }
    }
}
