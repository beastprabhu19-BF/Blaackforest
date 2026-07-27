using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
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
    public class StoreTransferItemModel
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

    public class StoreAcceptTransferModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreAcceptTransferModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty]
        public string? TransferNo { get; set; }

        [BindProperty]
        public DateTime TransferDate { get; set; } = DateTime.Now;

        [BindProperty]
        [Required(ErrorMessage = "Accepted By is required.")]
        public string? AcceptedBy { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? RequestNo { get; set; }

        [BindProperty(SupportsGet = true)]
        public long SpId { get; set; }

        [BindProperty]
        public bool IsProductionRequest { get; set; }

        [BindProperty]
        public List<StoreTransferItemModel> TransferItems { get; set; } = new();

        public StoreAcceptTransferModel(IConfiguration configuration, ILogger<StoreAcceptTransferModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Retrieve Data from TempData (Secure)
            if (TempData["SecureRequestNo"] != null)
            {
                RequestNo = TempData["SecureRequestNo"].ToString();
            }

            if (TempData["SecureSpId"] != null && long.TryParse(TempData["SecureSpId"].ToString(), out long tempSpId))
            {
                SpId = tempSpId;
            }

            if (TempData["IsProductionRequest"] != null)
            {
                MarkAsProductionRequest();
            }

            TempData.Keep("SecureRequestNo");
            TempData.Keep("SecureSpId");
            TempData.Keep("IsProductionRequest");


            if (string.IsNullOrEmpty(RequestNo) || (SpId == 0 && !IsProductionRequest))
            {
                return RedirectToPage("/StoreStockRequestFromBranches_Store");
            }

            var companyId = GetCompanyId();
            await GenerateTransferNo(companyId);

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            Guid targetTenantId = Guid.Empty;

            if (IsProductionRequest)
            {
                // PRODUCTION REQUEST: Get TenantId from tblproductionstockrequest
                 const string getTenantSql = @"SELECT ""TenantId"" FROM public.tblproductionstockrequest WHERE ""RequestNo"" = @RequestNo AND ""CompanyId"" = @CompanyId";
                 await using (var tCmd = new NpgsqlCommand(getTenantSql, con))
                 {
                     tCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                     tCmd.Parameters.AddWithValue("@CompanyId", companyId);
                     var result = await tCmd.ExecuteScalarAsync();
                     if (result != null) targetTenantId = (Guid)result;
                 }
            }
            else
            {
                // BRANCH REQUEST: Get TenantId from tblstockpurchaserequest
                const string getTenantSql = @"SELECT ""TenantId"" FROM public.tblstockpurchaserequest WHERE sp_id = @SpId";
                await using (var tCmd = new NpgsqlCommand(getTenantSql, con))
                {
                    tCmd.Parameters.AddWithValue("@SpId", SpId);
                    var result = await tCmd.ExecuteScalarAsync();
                    if (result != null) targetTenantId = (Guid)result;
                }
            }

            // 3. LOAD ITEMS
            string sql;
            if (IsProductionRequest)
            {
                 sql = @"
                    SELECT 
                        t.""ItemId"",
                        t.""CategoryId"",
                        c.""IngreCategory"" as category,
                        i.""IngredientName"" as itemname,
                        COALESCE(pq.store_qty, 0) as production_qty,
                        t.""Order_Qty"",      
                        t.""Received_Qty"",   
                        COALESCE(i.""Units"", 'Nos') as unit,
                        0 as rate
                    FROM public.tbltransproductionstockrequest t
                    JOIN public.tblingridents i ON t.""ItemId"" = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.""CategoryId"" = c.""IngCatID""
                    LEFT JOIN public.tblstoreqty pq ON t.""ItemId"" = pq.itemid AND pq.storeid = (SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @CompanyTenantId LIMIT 1)
                    WHERE t.""RequestId"" = @RequestNo 
                      AND t.""CompanyId"" = @CompanyId
                      AND t.""TenantId"" = @TargetTenantId";
            }
            else
            {
                sql = @"
                    SELECT 
                        t.itemid,
                        t.categoryid,
                        c.""IngreCategory"" as category,
                        i.""IngredientName"" as itemname,
                        COALESCE(pq.store_qty, 0) as production_qty,
                        t.order_qty,      
                        t.received_qty,   
                        COALESCE(i.""Units"", 'Nos') as unit,
                        0 as rate
                    FROM public.tbltransstockpurchaserequest t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    LEFT JOIN public.tblstoreqty pq ON t.itemid = pq.itemid AND pq.storeid = (SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @CompanyTenantId LIMIT 1)
                    WHERE TRIM(t.requestid) = TRIM(@RequestNo) 
                      AND t.""CompanyId"" = @CompanyId
                      AND t.""TenantId"" = @TargetTenantId";
            }

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@RequestNo", RequestNo);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@TargetTenantId", targetTenantId);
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
                    TransferItems.Add(new StoreTransferItemModel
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

        private void MarkAsProductionRequest()
        {
            IsProductionRequest = true;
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
                const string sql = @"SELECT COALESCE(MAX(CAST(dc_no AS INTEGER)), 0) + 1 FROM public.tblstockgoodstransfer WHERE ""CompanyId"" = @CompanyId";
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

            // Clear any binder-generated required errors for fields we resolve/regenerate manually
            ModelState.Remove(nameof(RequestNo));
            ModelState.Remove(nameof(TransferNo));

            if (companyId == Guid.Empty || tenantId == null)
            {
                return RedirectToPage("/StoreStockRequestFromBranches_Store");
            }

            // Ensure RequestNo is present
            if (string.IsNullOrEmpty(RequestNo))
            {
                if (TempData["SecureRequestNo"] != null) RequestNo = TempData["SecureRequestNo"].ToString();
                else
                {
                    if(!IsProductionRequest)
                       return RedirectToPage("/StoreStockRequestFromBranches_Store");
                    else
                       return RedirectToPage("/StoreStockRequestFromProduction_Store");
                }
            }

            long spId = 0;
            if (TempData["SecureSpId"] != null) long.TryParse(TempData["SecureSpId"].ToString(), out spId);

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // --- STEP 2: FETCH INFO ---
            string branchName = "";
            string branchCode = ""; 
            string productionName = "Store"; 
            string reqBranchName = ""; 
            Guid? targetProductionId = null; 
            Guid? targetTenantId = null;

            if (IsProductionRequest)
            {
                 const string fetchProdInfoSql = @"
                    SELECT p.productionname, r.""TenantId""
                    FROM public.tblproductionstockrequest r
                    LEFT JOIN public.tblbranchmaster b ON r.""TenantId"" = b.""TenantId""
                    LEFT JOIN public.tblproduction p ON b.productionid = p.productionid
                    WHERE r.""RequestNo"" = @RequestNo AND r.""CompanyId"" = @CompanyId
                    LIMIT 1";
                
                 await using (var infoCmd = new NpgsqlCommand(fetchProdInfoSql, con))
                 {
                    infoCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                    infoCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await infoCmd.ExecuteReaderAsync();
                    if(await reader.ReadAsync())
                    {
                        var realName = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        if (!string.IsNullOrEmpty(realName)) reqBranchName = realName;
                        else reqBranchName = "Production";

                        if(!reader.IsDBNull(1)) targetTenantId = reader.GetGuid(1);
                        
                        branchName = reqBranchName; 
                        branchCode = "PROD"; 
                    }
                 }

                 if(targetTenantId.HasValue)
                 {
                     const string getProdIdSql = @"SELECT productionid FROM public.tblbranchmaster WHERE ""TenantId"" = @Tid";
                     await using(var pidCmd = new NpgsqlCommand(getProdIdSql, con))
                     {
                         pidCmd.Parameters.AddWithValue("@Tid", targetTenantId.Value);
                         var res = await pidCmd.ExecuteScalarAsync();
                         if(res != null && res != DBNull.Value) targetProductionId = (Guid)res;
                     }
                 }
            }
            else
            {
                const string fetchInfoSql = @"
                    SELECT r.branch, b.""BranchName""
                    FROM public.tblstockpurchaserequest r
                    LEFT JOIN public.tblbranchmaster b ON r.""TenantId"" = b.""TenantId""
                    WHERE r.sp_id = @SpId AND r.""CompanyId"" = @CompanyId 
                    LIMIT 1";

                await using (var infoCmd = new NpgsqlCommand(fetchInfoSql, con))
                {
                    infoCmd.Parameters.AddWithValue("@SpId", spId);
                    infoCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await infoCmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        branchCode = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        reqBranchName = reader.IsDBNull(1) ? "" : reader.GetString(1);
                        branchName = reqBranchName;
                    }
                }
            }

            const string prodNameSql = @"SELECT ""BranchName"", storeid FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId";
            Guid? storeId = null;
            await using (var prodCmd = new NpgsqlCommand(prodNameSql, con))
            {
                prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                await using var pReader = await prodCmd.ExecuteReaderAsync();
                if (await pReader.ReadAsync())
                {
                    productionName = pReader.IsDBNull(0) ? "Store" : pReader.GetString(0);
                    if (!pReader.IsDBNull(1)) storeId = pReader.GetGuid(1);
                }
            }

            // --- VALIDATION PHASE: CHECK STOCK AND REQUESTED LIMITS ---
            bool hasValidationError = false;
            if (string.IsNullOrWhiteSpace(AcceptedBy))
            {
                ModelState.AddModelError(nameof(AcceptedBy), "Accepted By is required.");
                hasValidationError = true;
            }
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
                // Repopulate ProductionQty (store stock) for all items in TransferItems so the table renders correctly on return Page()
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
                TempData.Keep("SecureSpId");
                TempData.Keep("IsProductionRequest");
                
                await GenerateTransferNo(companyId);
                return Page();
            }

            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                string nextDcNo = "1";
                decimal totalQty = TransferItems.Sum(x => x.TransferQty);

                // Check Dispatch Setting
                bool dispatchRequired = true; // Default to true unless explicitly disabled
                string urlPath = IsProductionRequest ? "/StoreStockRequestFromProduction_Store" : "/StoreStockRequestFromBranches_Store";
                const string dispatchSql = @"SELECT ""IsDispatchEnabled"" FROM tbldispatchsetting WHERE ""UrlPath"" = @UrlPath AND ""CompanyId"" = @CompanyId LIMIT 1";
                await using (var dCmd = new NpgsqlCommand(dispatchSql, con, transaction))
                {
                    dCmd.Parameters.AddWithValue("@UrlPath", urlPath);
                    dCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var result = await dCmd.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value && !(bool)result)
                    {
                        dispatchRequired = false;
                    }
                }
                string newStatus = dispatchRequired ? "Transferred" : "Dispatched";

                if (IsProductionRequest)
                {
                    const string nextNoSql = @"SELECT COALESCE(MAX(CAST(REGEXP_REPLACE(dc_no, '[^0-9]', '', 'g') AS INTEGER)), 0) + 1 FROM public.tblstoreproductiontransfer WHERE ""CompanyId"" = @CompanyId";
                    await using (var nextCmd = new NpgsqlCommand(nextNoSql, con, transaction))
                    {
                        nextCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var result = await nextCmd.ExecuteScalarAsync();
                        var nextNum = result?.ToString() ?? "1";
                        nextDcNo = $"DC-{nextNum}";
                    }

                    int transferId = 0;
                    const string headerSql = @"
                        INSERT INTO public.tblstoreproductiontransfer (
                            dc_no, dc_date, productionid, production_name, storeid,
                            prepared_by, remarks, status, ""CompanyId"", ""TenantId""
                        ) VALUES (
                            @DcNo, @DcDate, @ProductionId, @ProductionName, @StoreId,
                            @PreparedBy, @Remarks, @Status, @CompanyId, @TenantId
                        ) RETURNING transfer_id;";

                    await using (var headCmd = new NpgsqlCommand(headerSql, con, transaction))
                    {
                        headCmd.Parameters.AddWithValue("@DcNo", nextDcNo);
                        headCmd.Parameters.AddWithValue("@DcDate", DateTime.Now);
                        headCmd.Parameters.AddWithValue("@ProductionId", targetProductionId.HasValue ? (object)targetProductionId.Value : DBNull.Value);
                        headCmd.Parameters.AddWithValue("@ProductionName", reqBranchName);
                        headCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        headCmd.Parameters.AddWithValue("@PreparedBy", (object)AcceptedBy ?? DBNull.Value);
                        headCmd.Parameters.AddWithValue("@Remarks", DBNull.Value);
                        headCmd.Parameters.AddWithValue("@Status", newStatus);
                        headCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        headCmd.Parameters.AddWithValue("@TenantId", tenantId.Value); 

                        var res = await headCmd.ExecuteScalarAsync();
                        if (res != null) transferId = (int)res;
                    }

                    const string detailSql = @"
                        INSERT INTO public.tbltransstoreproductiontransfer (
                            transfer_id, dc_no, itemid, categoryid, transfer_qty, unit, ""CompanyId""
                        ) VALUES (
                            @TransferId, @DcNo, @ItemId, @CategoryId, @TransferQty, @Unit, @CompanyId
                        );";

                    foreach (var item in TransferItems)
                    {
                        if (item.TransferQty > 0)
                        {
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
                        }
                    }
                }
                else
                {
                    const string nextNoSql = @"SELECT COALESCE(MAX(CAST(dc_no AS INTEGER)), 0) + 1 FROM public.tblstockgoodstransfer WHERE ""CompanyId"" = @CompanyId";
                    await using (var nextCmd = new NpgsqlCommand(nextNoSql, con, transaction))
                    {
                        nextCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var result = await nextCmd.ExecuteScalarAsync();
                        nextDcNo = result?.ToString() ?? "1";
                    }

                    const string headerSql = @"
                        INSERT INTO public.tblstockgoodstransfer (
                            ""CompanyId"", ""TenantId"", 
                            branch, dc_no, dc_date, requestno, totalqty, 
                            status, productionname, sentby, branchcode, storeid
                        ) VALUES (
                            @CompanyId, @TenantId, 
                            @Branch, @DcNo, @DcDate, @RequestNo, @TotalQty, 
                            @Status, @ProductionName, @SentBy, @BranchCode, @StoreId
                        );";

                    await using (var headCmd = new NpgsqlCommand(headerSql, con, transaction))
                    {
                        headCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        headCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        headCmd.Parameters.AddWithValue("@Branch", branchName);
                        headCmd.Parameters.AddWithValue("@DcNo", nextDcNo);
                        headCmd.Parameters.AddWithValue("@DcDate", DateTime.Now);
                        headCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                        headCmd.Parameters.AddWithValue("@TotalQty", totalQty);
                        headCmd.Parameters.AddWithValue("@Status", newStatus);
                        headCmd.Parameters.AddWithValue("@ProductionName", productionName);
                        headCmd.Parameters.AddWithValue("@SentBy", (object)AcceptedBy ?? DBNull.Value);
                        headCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                        headCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        await headCmd.ExecuteNonQueryAsync();
                    }

                    const string detailSql = @"
                        INSERT INTO public.tbltransstockgoodstransfer (
                            ""CompanyId"", ""TenantId"", 
                            dc_no, categoryid, itemid, units, 
                            order_qty, received_qty, requestno, branchcode
                        ) VALUES (
                            @CompanyId, @TenantId, 
                            @DcNo, @CategoryId, @ItemId, @Units, 
                            @OrderQty, @ReceivedQty, @RequestNo, @BranchCode
                        );";

                    foreach (var item in TransferItems)
                    {
                        if (item.TransferQty > 0)
                        {
                            await using (var detCmd = new NpgsqlCommand(detailSql, con, transaction))
                            {
                                detCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                detCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                                detCmd.Parameters.AddWithValue("@DcNo", nextDcNo);
                                detCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                                detCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                detCmd.Parameters.AddWithValue("@Units", (object)item.Unit ?? DBNull.Value);
                                detCmd.Parameters.AddWithValue("@OrderQty", item.RequestedQty);
                                detCmd.Parameters.AddWithValue("@ReceivedQty", item.TransferQty);
                                detCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                                detCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                                await detCmd.ExecuteNonQueryAsync();
                            }
                        }
                    }
                }

                const string updateStockSql = @"
                    UPDATE public.tblstoreqty 
                    SET store_qty = store_qty - @Qty 
                    WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL));";

                string updateRequestQtySql;
                if (IsProductionRequest)
                {
                    updateRequestQtySql = @"
                        UPDATE public.tbltransproductionstockrequest
                        SET ""Received_Qty"" = COALESCE(""Received_Qty"", 0) + @Qty
                        WHERE ""RequestId"" = @RequestNo
                          AND ""ItemId"" = @ItemId 
                          AND ""CompanyId"" = @CompanyId;";
                }
                else
                {
                    updateRequestQtySql = @"
                        UPDATE public.tbltransstockpurchaserequest
                        SET received_qty = COALESCE(received_qty, 0) + @Qty
                        WHERE requestid = @RequestNo
                          AND itemid = @ItemId 
                          AND ""CompanyId"" = @CompanyId;";
                }

                foreach (var item in TransferItems)
                {
                    if (item.TransferQty > 0)
                    {
                        await using (var stockCmd = new NpgsqlCommand(updateStockSql, con, transaction))
                        {
                            stockCmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                            stockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            stockCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            stockCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            await stockCmd.ExecuteNonQueryAsync();
                        }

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

                string updateReqStatusSql;
                if(IsProductionRequest)
                {
                    updateReqStatusSql = @"
                        UPDATE public.tblproductionstockrequest
                        SET ""Status"" = 'Transferred'
                        WHERE ""RequestNo"" = @RequestNo 
                          AND ""CompanyId"" = @CompanyId;";
                }
                else
                {
                    updateReqStatusSql = @"
                        UPDATE public.tblstockpurchaserequest
                        SET status = 'Transferred'
                        WHERE requestno = @RequestNo 
                          AND ""CompanyId"" = @CompanyId;";
                }

                await using (var reqStatusCmd = new NpgsqlCommand(updateReqStatusSql, con, transaction))
                {
                    reqStatusCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                    reqStatusCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await reqStatusCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                _logger.LogInformation("Store Transfer {DC} saved successfully.", nextDcNo);

                 if(!IsProductionRequest)
                    return RedirectToPage("/StoreStockRequestFromBranches_Store");
                 else
                    return RedirectToPage("/StoreStockRequestFromProduction_Store");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving store transfer.");
                return Page();
            }
        }
    }

}
