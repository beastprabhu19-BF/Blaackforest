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
    public class TransferItemSalesModel
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public decimal StockQty { get; set; }
        public decimal RequestedQty { get; set; }
        public decimal TransferQty { get; set; }
        public string Unit { get; set; }
        public decimal Rate { get; set; }
    }

    public class AcceptTransferSalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<AcceptTransferSalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty] public string? TransferNo { get; set; }
        [BindProperty] public DateTime TransferDate { get; set; } = DateTime.Now;
        [BindProperty] public string? AcceptedBy { get; set; }
        [BindProperty(SupportsGet = true)] public string? RequestNo { get; set; }
        [BindProperty(SupportsGet = true)] public int RequestId { get; set; }
        [BindProperty] public List<TransferItemSalesModel> TransferItems { get; set; } = new();

        public AcceptTransferSalesModel(IConfiguration configuration, ILogger<AcceptTransferSalesModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (TempData["SecureRequestNo"] != null) RequestNo = TempData["SecureRequestNo"].ToString();
            if (TempData["SecurePId"] != null && int.TryParse(TempData["SecurePId"].ToString(), out int tempId)) RequestId = tempId;

            TempData.Keep("SecureRequestNo");
            TempData.Keep("SecurePId");

            if (string.IsNullOrEmpty(RequestNo) || RequestId == 0) return RedirectToPage("/StockRequestFromBranches_Sales");

            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;
            await GenerateTransferNo(companyId);

            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        ts.itemid, ts.categoryid, 
                        COALESCE(c.category, c2.category, 'Unknown') as category, 
                        COALESCE(i.itemname, 'Unknown Item') as itemname, 
                        ts.request_qty, 
                        COALESCE(u.""UomName"", i.uom, 'Nos') as unit, 
                        COALESCE(i.mrpprice, 0) as rate,
                        COALESCE(NULLIF(s.quantity::text, '')::numeric, 0) as stock
                    FROM public.tbltransbranchtobranchrequest ts
                    LEFT JOIN public.tblitems i ON ts.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON ts.categoryid = c.categoryid AND c.""CompanyId"" = ts.""CompanyId""
                    LEFT JOIN public.tblcategory c2 ON i.categoryid = c2.categoryid AND c2.""CompanyId"" = ts.""CompanyId""
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = ts.""CompanyId""
                    LEFT JOIN public.tblstock s ON ts.itemid = s.itemid AND s.""TenantId"" = @TenantId
                    WHERE ts.requestid = @RequestId AND ts.""CompanyId"" = @Cid";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@RequestId", RequestId);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId ?? Guid.Empty);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    TransferItems.Add(new TransferItemSalesModel {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        RequestedQty = reader.GetDecimal(4),
                        Unit = reader.GetString(5),
                        Rate = reader.GetDecimal(6),
                        StockQty = reader.GetDecimal(7)
                    });
                }
            } catch (Exception ex) { _logger.LogError(ex, "Error loading sales transfer items"); }

            return Page();
        }

        private async Task GenerateTransferNo(Guid companyId)
        {
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT COALESCE(MAX(CAST(NULLIF(regexp_replace(dc_no, '\D', '', 'g'), '') AS INTEGER)), 0) + 1 FROM public.tblbranchtobranchtransfer WHERE ""CompanyId"" = @Cid";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                var result = await cmd.ExecuteScalarAsync();
                TransferNo = result?.ToString() ?? "1";
            } catch { TransferNo = "1"; }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            // Clear binder errors for manually set/regenerated fields
            ModelState.Remove(nameof(RequestNo));
            ModelState.Remove(nameof(TransferNo));
            ModelState.Remove(nameof(AcceptedBy));

            if (companyId == Guid.Empty || tenantId == null) return RedirectToPage("/StockRequestFromBranches_Sales");

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // --- VALIDATION PHASE: CHECK STOCK AND REQUESTED LIMITS ---
            bool hasValidationError = false;
            foreach (var item in TransferItems)
            {
                if (item.TransferQty > 0)
                {
                    decimal availableStock = 0;
                    const string checkStockSql = @"
                        SELECT COALESCE(NULLIF(quantity::text, '')::numeric, 0) 
                        FROM public.tblstock 
                        WHERE itemid = @ItemId 
                          AND ""TenantId"" = @TenantId 
                          AND ""CompanyId"" = @CompanyId";

                    await using (var stockCheckCmd = new NpgsqlCommand(checkStockSql, con))
                    {
                        stockCheckCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        stockCheckCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        stockCheckCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        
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
                        ModelState.AddModelError("", $"Transfer quantity for '{item.ItemName}' ({item.TransferQty}) cannot exceed available Branch Stock ({availableStock}).");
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
                // Repopulate StockQty for all items
                foreach (var item in TransferItems)
                {
                    const string getStockSql = @"
                        SELECT COALESCE(NULLIF(quantity::text, '')::numeric, 0) 
                        FROM public.tblstock 
                        WHERE itemid = @ItemId 
                          AND ""TenantId"" = @TenantId 
                          AND ""CompanyId"" = @CompanyId";

                    await using (var stockCmd = new NpgsqlCommand(getStockSql, con))
                    {
                        stockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        stockCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        stockCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        
                        var res = await stockCmd.ExecuteScalarAsync();
                        item.StockQty = res != null ? Convert.ToDecimal(res) : 0;
                    }
                }

                TempData.Keep("SecureRequestNo");
                TempData.Keep("SecurePId");
                
                await GenerateTransferNo(companyId);
                return Page();
            }

            Guid fromTenantId = Guid.Empty;
            string branchName = "";
            string branchCode = "";
            const string infoSql = @"
                SELECT r.from_tenantid, b.""BranchName"", b.""TenantId""
                FROM public.tblbranchtobranchrequest r
                JOIN public.tblbranchmaster b ON r.from_tenantid = b.""TenantId""
                WHERE r.requestid = @Id LIMIT 1";
            
            await using (var infoCmd = new NpgsqlCommand(infoSql, con)) {
                infoCmd.Parameters.AddWithValue("@Id", RequestId);
                await using var reader = await infoCmd.ExecuteReaderAsync();
                if (await reader.ReadAsync()) {
                    fromTenantId = reader.GetGuid(0);
                    branchName = reader.GetString(1);
                    branchCode = reader.GetGuid(2).ToString();
                }
            }

            await using var transaction = await con.BeginTransactionAsync();
            try {
                // --- Re-calculate TransferNo inside transaction to prevent duplicates ---
                string finalTransferNo = TransferNo;
                const string nextNoSql = @"SELECT COALESCE(MAX(CAST(NULLIF(regexp_replace(dc_no, '\D', '', 'g'), '') AS INTEGER)), 0) + 1 FROM public.tblbranchtobranchtransfer WHERE ""CompanyId"" = @Cid";
                await using (var cmdNo = new NpgsqlCommand(nextNoSql, con, transaction))
                {
                    cmdNo.Parameters.AddWithValue("@Cid", companyId);
                    var res = await cmdNo.ExecuteScalarAsync();
                    finalTransferNo = res?.ToString() ?? "1";
                }

                // --- Check Dispatch Requirement ---
                string status = "Transferred";
                bool dispatched = false;
                const string sqlCheckDispatch = @"SELECT ""IsDispatchEnabled"" FROM tbldispatchsetting WHERE ""CompanyId"" = @Cid AND ""UrlPath"" = @path AND ""IsActive"" = TRUE";
                using (var cmdCheckD = new NpgsqlCommand(sqlCheckDispatch, con, transaction))
                {
                    cmdCheckD.Parameters.AddWithValue("@Cid", companyId);
                    cmdCheckD.Parameters.AddWithValue("@path", "/StockRequestFromBranches_Sales"); // The origin page logic
                    var isRequired = await cmdCheckD.ExecuteScalarAsync();
                    if (isRequired != null && !(bool)isRequired)
                    {
                        status = "Dispatched";
                        dispatched = true;
                    }
                }

                decimal totalQty = TransferItems.Sum(x => x.TransferQty);
                const string headerSql = @"
                    INSERT INTO public.tblbranchtobranchtransfer (
                        ""CompanyId"", ""TenantId"", branch, dc_no, dc_date, requestno, totalqty, 
                        status, productionname, sentby, branchcode, dispatched, transferby, target_tenantid
                    ) VALUES (
                        @Cid, @Tid, @Branch, @DcNo, @DcDate, @ReqNo, @TotalQty, 
                        @Status, 'Sales', @SentBy, @BranchCode, @Dispatched, 'S', @TargetTid
                    )";

                await using (var headCmd = new NpgsqlCommand(headerSql, con, transaction)) {
                    headCmd.Parameters.AddWithValue("@Cid", companyId);
                    headCmd.Parameters.AddWithValue("@Tid", tenantId);
                    headCmd.Parameters.AddWithValue("@Branch", branchName);
                    headCmd.Parameters.AddWithValue("@DcNo", finalTransferNo);
                    headCmd.Parameters.AddWithValue("@DcDate", DateTime.Now);
                    headCmd.Parameters.AddWithValue("@ReqNo", RequestNo);
                    headCmd.Parameters.AddWithValue("@TotalQty", totalQty);
                    headCmd.Parameters.AddWithValue("@Status", status);
                    headCmd.Parameters.AddWithValue("@SentBy", (object)AcceptedBy ?? DBNull.Value);
                    headCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                    headCmd.Parameters.AddWithValue("@Dispatched", dispatched);
                    headCmd.Parameters.AddWithValue("@TargetTid", fromTenantId);
                    await headCmd.ExecuteNonQueryAsync();
                }

                foreach (var item in TransferItems) {
                    if (item.TransferQty > 0) {
                        const string detailSql = @"
                            INSERT INTO public.tbltransbranchtobranchtransfer (
                                ""CompanyId"", ""TenantId"", dc_no, categoryid, itemid, units, 
                                order_qty, received_qty, requestno, branchcode
                            ) VALUES (@Cid, @Tid, @DcNo, @CatId, @ItemId, @Units, @OrdQty, @RecvQty, @ReqNo, @BCode)";
                        
                        await using (var detCmd = new NpgsqlCommand(detailSql, con, transaction)) {
                            detCmd.Parameters.AddWithValue("@Cid", companyId);
                            detCmd.Parameters.AddWithValue("@Tid", tenantId);
                            detCmd.Parameters.AddWithValue("@DcNo", finalTransferNo);
                            detCmd.Parameters.AddWithValue("@CatId", item.CategoryId);
                            detCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            detCmd.Parameters.AddWithValue("@Units", (object)item.Unit ?? DBNull.Value);
                            detCmd.Parameters.AddWithValue("@OrdQty", item.RequestedQty);
                            detCmd.Parameters.AddWithValue("@RecvQty", item.TransferQty);
                            detCmd.Parameters.AddWithValue("@ReqNo", RequestNo);
                            detCmd.Parameters.AddWithValue("@BCode", branchCode);
                            await detCmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                const string updateReqSql = @"UPDATE public.tblbranchtobranchrequest SET status = 'Received' WHERE requestid = @Id";
                await using (var upCmd = new NpgsqlCommand(updateReqSql, con, transaction)) {
                    upCmd.Parameters.AddWithValue("@Id", RequestId);
                    await upCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                return RedirectToPage("/StockRequestFromBranches_Sales");
            } catch (Exception ex) {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving branch to branch transfer");
                return Page();
            }
        }
    }
}
