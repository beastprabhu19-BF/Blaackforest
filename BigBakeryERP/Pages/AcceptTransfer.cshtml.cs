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
    public class TransferItemModel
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

    public class AcceptTransferModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<AcceptTransferModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty]
        public string? TransferNo { get; set; }

        [BindProperty]
        public DateTime TransferDate { get; set; } = DateTime.Now;

        [BindProperty]
        public string? AcceptedBy { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? RequestNo { get; set; }

        [BindProperty(SupportsGet = true)]
        public long PId { get; set; }

        public string? ProdBranch { get; set; }

        [BindProperty]
        public List<TransferItemModel> TransferItems { get; set; } = new();

        public AcceptTransferModel(IConfiguration configuration, ILogger<AcceptTransferModel> logger, ITenantAccessor tenantAccessor)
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

            if (TempData["SecurePId"] != null && long.TryParse(TempData["SecurePId"].ToString(), out long tempPid))
            {
                PId = tempPid;
            }

            TempData.Keep("SecureRequestNo");
            TempData.Keep("SecurePId");

            if (string.IsNullOrEmpty(RequestNo) || PId == 0)
            {
                return RedirectToPage("/Dashboard_Production"); // Fallback if no context
            }

            var companyId = GetCompanyId();
            await GenerateTransferNo(companyId);

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // 2. GET TENANT ID and PRODUCTION ID using P_ID
            Guid targetTenantId = Guid.Empty;
            Guid? productionId = null;
            const string getTenantSql = @"SELECT ""TenantId"", productionid, prodbranch FROM public.tblpurchaserequest WHERE p_id = @PId";

            await using (var tCmd = new NpgsqlCommand(getTenantSql, con))
            {
                tCmd.Parameters.AddWithValue("@PId", PId);
                await using var tReader = await tCmd.ExecuteReaderAsync();
                if (await tReader.ReadAsync())
                {
                    targetTenantId = tReader.GetGuid(0);
                    if (!tReader.IsDBNull(1))
                    {
                        productionId = tReader.GetGuid(1);
                    }
                    ProdBranch = tReader.IsDBNull(2) ? "P" : tReader.GetString(2);
                }
            }

            // 3. LOAD ITEMS
            const string sql = @"
                SELECT 
                    t.itemid,
                    t.categoryid,
                    c.category,
                    i.itemname,
                    CASE WHEN @ProdBranch = 'I' THEN COALESCE(iq.icing_stock, 0) ELSE COALESCE(pq.prod_qty, 0) END as production_qty,
                    t.order_qty,      
                    t.received_qty,   
                    COALESCE(i.uom, 'Nos') as unit,
                    COALESCE(i.mrpprice, 0) as rate
                FROM public.tbltranspurchaserequest t
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON i.categoryid = c.categoryid
                LEFT JOIN public.tblproductionqty pq ON t.itemid = pq.itemid AND @ProdBranch != 'I'
                    AND (pq.productionid = @ProductionId OR (@ProductionId IS NULL AND pq.productionid IS NULL))
                LEFT JOIN public.tblicingstock iq ON t.itemid = iq.itemid AND @ProdBranch = 'I'
                    AND (iq.icingid = @ProductionId OR (@ProductionId IS NULL AND iq.icingid IS NULL))
                WHERE t.requestid = @RequestNo 
                  AND t.""CompanyId"" = @CompanyId
                  AND t.""TenantId"" = @TargetTenantId";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@RequestNo", RequestNo);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@TargetTenantId", targetTenantId);
            cmd.Parameters.AddWithValue("@ProductionId", (object?)productionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ProdBranch", ProdBranch ?? "P");

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var originalOrderQty = reader.GetDecimal(5);
                var alreadyReceivedQty = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6);
                var remainingQty = originalOrderQty - alreadyReceivedQty;
                if (remainingQty < 0) remainingQty = 0;

                if (remainingQty > 0)
                {
                    TransferItems.Add(new TransferItemModel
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
                const string sql = @"SELECT COALESCE(MAX(CAST(dc_no AS INTEGER)), 0) + 1 FROM public.tblgoodstransfer WHERE ""CompanyId"" = @CompanyId";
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
            ModelState.Remove(nameof(AcceptedBy));

            if (companyId == Guid.Empty || tenantId == null)
            {
                return RedirectToPage("/StockRequestFromBranches_Production");
            }

            // Ensure RequestNo is present (from hidden input)
            if (string.IsNullOrEmpty(RequestNo))
            {
                // Fallback if bound property is empty, try TempData or log error
                if (TempData["SecureRequestNo"] != null) RequestNo = TempData["SecureRequestNo"].ToString();
                else
                {
                    _logger.LogError("RequestNo missing in OnPostAsync");
                    return RedirectToPage("/StockRequestFromBranches_Production");
                }
            }

            // Parse P_ID if needed (though we mainly use RequestNo string for inserts now)
            long requestId = PId;
            if (requestId == 0 && TempData["SecurePId"] != null)
            {
                long.TryParse(TempData["SecurePId"].ToString(), out requestId);
                PId = requestId;
            }

            // If requestId is 0 here, the fetch below might fail if there are duplicates. 
            // Assuming the flow is correct and P_ID is available.

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // --- STEP 1: GET TARGET TENANT ID (Branch that made the request) ---
            Guid targetTenantId = Guid.Empty;
            const string getTenantSql = @"SELECT ""TenantId"" FROM public.tblpurchaserequest WHERE p_id = @RequestId";
            
            await using (var tCmd = new NpgsqlCommand(getTenantSql, con))
            {
                tCmd.Parameters.AddWithValue("@RequestId", requestId);
                var result = await tCmd.ExecuteScalarAsync();
                if (result != null) targetTenantId = (Guid)result;
            }

            if (targetTenantId == Guid.Empty)
            {
                _logger.LogError("Could not find target TenantId for RequestId {RequestId}", requestId);
                return RedirectToPage("/StockRequestFromBranches_Production");
            }

            // --- STEP 2: FETCH INFO (FIXED) ---
            string branchName = "";
            string branchCode = "";
            string productionName = "Production";

            // FIX: 
            // 1. Get Branch CODE from r.branch (tblpurchaserequest)
            // 2. Get Branch NAME from b.BranchName (tblbranchmaster)
            // 3. Get ProdBranch to determine TransferBy (I or P)
            const string fetchInfoSql = @"
                SELECT r.branch, b.""BranchName"", r.prodbranch, r.productionid
                FROM public.tblpurchaserequest r
                LEFT JOIN public.tblbranchmaster b ON r.""TenantId"" = b.""TenantId""
                WHERE r.p_id = @RequestId AND r.""CompanyId"" = @CompanyId 
                LIMIT 1";

            string transferBy = "P"; // Default to P
            Guid? productionId = null;

            await using (var infoCmd = new NpgsqlCommand(fetchInfoSql, con))
            {
                infoCmd.Parameters.AddWithValue("@RequestId", requestId);
                infoCmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await infoCmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    // Column 0 (r.branch) -> BranchCode
                    branchCode = reader.IsDBNull(0) ? "" : reader.GetString(0);

                    // Column 1 (b.BranchName) -> BranchName
                    branchName = reader.IsDBNull(1) ? "" : reader.GetString(1);

                    // Column 2 (r.prodbranch) -> Determine TransferBy
                    string prodBranch = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    if (prodBranch == "I") transferBy = "I"; 
                    else transferBy = "P";

                    // Column 3 -> Request ProductionId
                    if (!reader.IsDBNull(3)) productionId = reader.GetGuid(3);
                }
            }

            const string prodNameSql = @"SELECT ""BranchName"" FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId";
            await using (var prodCmd = new NpgsqlCommand(prodNameSql, con))
            {
                prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                await using var pReader = await prodCmd.ExecuteReaderAsync();
                if (await pReader.ReadAsync())
                {
                    productionName = pReader.IsDBNull(0) ? "Production" : pReader.GetString(0);
                }
            }

            // --- VALIDATION PHASE: CHECK STOCK AND REQUESTED LIMITS ---
            bool hasValidationError = false;
            foreach (var item in TransferItems)
            {
                if (item.TransferQty > 0)
                {
                    decimal availableStock = 0;
                    string checkStockSql = transferBy == "I" ? @"
                        SELECT COALESCE(icing_stock, 0) 
                        FROM public.tblicingstock 
                        WHERE itemid = @ItemId 
                          AND ""CompanyId"" = @CompanyId 
                          AND (icingid = @ProductionId OR (icingid IS NULL AND @ProductionId IS NULL))" : @"
                        SELECT COALESCE(prod_qty, 0) 
                        FROM public.tblproductionqty 
                        WHERE itemid = @ItemId 
                          AND ""CompanyId"" = @CompanyId 
                          AND (productionid = @ProductionId OR (productionid IS NULL AND @ProductionId IS NULL))";

                    await using (var stockCheckCmd = new NpgsqlCommand(checkStockSql, con))
                    {
                        stockCheckCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        stockCheckCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        stockCheckCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                        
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
                        ModelState.AddModelError("", $"Transfer quantity for '{item.ItemName}' ({item.TransferQty}) cannot exceed available Production Stock ({availableStock}).");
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
                // Repopulate ProductionQty for all items in TransferItems so the table renders correctly on return Page()
                foreach (var item in TransferItems)
                {
                    string getStockSql = transferBy == "I" ? @"
                        SELECT COALESCE(icing_stock, 0) 
                        FROM public.tblicingstock 
                        WHERE itemid = @ItemId 
                          AND ""CompanyId"" = @CompanyId 
                          AND (icingid = @ProductionId OR (icingid IS NULL AND @ProductionId IS NULL))" : @"
                        SELECT COALESCE(prod_qty, 0) 
                        FROM public.tblproductionqty 
                        WHERE itemid = @ItemId 
                          AND ""CompanyId"" = @CompanyId 
                          AND (productionid = @ProductionId OR (productionid IS NULL AND @ProductionId IS NULL))";

                    await using (var stockCmd = new NpgsqlCommand(getStockSql, con))
                    {
                        stockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        stockCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        stockCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                        
                        var res = await stockCmd.ExecuteScalarAsync();
                        item.ProductionQty = res != null ? Convert.ToDecimal(res) : 0;
                    }
                }

                TempData.Keep("SecureRequestNo");
                TempData.Keep("SecurePId");
                
                await GenerateTransferNo(companyId);
                return Page();
            }

            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                string nextDcNo = "1";
                const string nextNoSql = @"SELECT COALESCE(MAX(CAST(dc_no AS INTEGER)), 0) + 1 FROM public.tblgoodstransfer WHERE ""CompanyId"" = @CompanyId";
                await using (var nextCmd = new NpgsqlCommand(nextNoSql, con, transaction))
                {
                    nextCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var result = await nextCmd.ExecuteScalarAsync();
                    nextDcNo = result?.ToString() ?? "1";
                }

                // --- Check Dispatch Requirement ---
                string status = "Transferred";
                bool dispatchedVal = false;
                string checkPath = transferBy == "I" ? "/StockRequestFromBranches_Icing" : "/StockRequestFromBranches_Production";
                const string sqlCheckDispatch = @"SELECT ""IsDispatchEnabled"" FROM tbldispatchsetting WHERE ""CompanyId"" = @cid AND ""UrlPath"" = @path AND ""IsActive"" = TRUE";
                using (var cmdCheckD = new NpgsqlCommand(sqlCheckDispatch, con, transaction))
                {
                    cmdCheckD.Parameters.AddWithValue("@cid", companyId);
                    cmdCheckD.Parameters.AddWithValue("@path", checkPath);
                    var isRequired = await cmdCheckD.ExecuteScalarAsync();
                    if (isRequired != null && !(bool)isRequired)
                    {
                        status = "Dispatched";
                        dispatchedVal = true;
                    }
                }

                decimal totalQty = TransferItems.Sum(x => x.TransferQty);

                // 4. INSERT HEADER (tblgoodstransfer)
                // Mapping: branch -> BranchName, branchcode -> BranchCode
                const string headerSql = @"
                    INSERT INTO public.tblgoodstransfer (
                        ""CompanyId"", ""TenantId"", 
                        branch, dc_no, dc_date, requestno, totalqty, 
                        status, productionname, sentby, branchcode,
                        dispatched, transferby, productionid
                    ) VALUES (
                        @CompanyId, @TenantId, 
                        @Branch, @DcNo, @DcDate, @RequestNo, @TotalQty, 
                        @Status, @ProductionName, @SentBy, @BranchCode,
                        @Dispatched, @TransferBy, @ProductionId
                    );";

                long transferId; // Only needed if we were inserting into legacy tables requiring ID
                await using (var headCmd = new NpgsqlCommand(headerSql, con, transaction))
                {
                    headCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    headCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);

                    headCmd.Parameters.AddWithValue("@Branch", branchName); // Name

                    headCmd.Parameters.AddWithValue("@DcNo", nextDcNo);
                    headCmd.Parameters.AddWithValue("@DcDate", DateTime.Now);
                    headCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                    headCmd.Parameters.AddWithValue("@TotalQty", totalQty);
                    headCmd.Parameters.AddWithValue("@Status", status);
                    headCmd.Parameters.AddWithValue("@ProductionName", productionName);
                    headCmd.Parameters.AddWithValue("@SentBy", (object)AcceptedBy ?? DBNull.Value);

                    headCmd.Parameters.AddWithValue("@BranchCode", branchCode); // Code
                    headCmd.Parameters.AddWithValue("@Dispatched", dispatchedVal);
                    headCmd.Parameters.AddWithValue("@TransferBy", transferBy);
                    headCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value); // Added productionid

                    await headCmd.ExecuteNonQueryAsync();
                }

                // 5. INSERT DETAILS
                const string detailSql = @"
                    INSERT INTO public.tbltransgoodstransfer (
                        ""CompanyId"", ""TenantId"", 
                        dc_no, categoryid, itemid, units, 
                        order_qty, received_qty, requestno, branchcode
                    ) VALUES (
                        @CompanyId, @TenantId, 
                        @DcNo, @CategoryId, @ItemId, @Units, 
                        @OrderQty, @ReceivedQty, @RequestNo, @BranchCode
                    );";

                string updateStockSql = transferBy == "I" ? @"
                    UPDATE public.tblicingstock 
                    SET icing_stock = icing_stock - @Qty 
                    WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId AND (icingid = @ProductionId OR (icingid IS NULL AND @ProductionId IS NULL));" : @"
                    UPDATE public.tblproductionqty 
                    SET prod_qty = prod_qty - @Qty 
                    WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId AND (productionid = @ProductionId OR (productionid IS NULL AND @ProductionId IS NULL));";

                const string updateRequestQtySql = @"
                    UPDATE public.tbltranspurchaserequest
                    SET received_qty = COALESCE(received_qty, 0) + @Qty
                    WHERE requestid = @RequestNo
                      AND itemid = @ItemId 
                      AND ""CompanyId"" = @CompanyId
                      AND ""TenantId"" = @TenantId;";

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

                        await using (var stockCmd = new NpgsqlCommand(updateStockSql, con, transaction))
                        {
                            stockCmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                            stockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            stockCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            stockCmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                            await stockCmd.ExecuteNonQueryAsync();
                        }

                        await using (var reqUpdateCmd = new NpgsqlCommand(updateRequestQtySql, con, transaction))
                        {
                            reqUpdateCmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                            reqUpdateCmd.Parameters.AddWithValue("@RequestNo", RequestNo);
                            reqUpdateCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            reqUpdateCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            reqUpdateCmd.Parameters.AddWithValue("@TenantId", targetTenantId);
                            await reqUpdateCmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                await transaction.CommitAsync();
                _logger.LogInformation("Transfer {DC} saved successfully.", nextDcNo);

                return RedirectToPage(transferBy == "I" ? "/StockRequestFromBranches_Icing" : "/StockRequestFromBranches_Production");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving goods transfer.");
                return Page();
            }
        }
    }
}