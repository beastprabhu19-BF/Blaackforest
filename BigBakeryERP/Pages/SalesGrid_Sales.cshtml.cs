using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using BigBakeryERP.Models;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class SalesGridItem
    {
        public int SalesId { get; set; }
        public string BillNo { get; set; } = string.Empty;
        public string DailyBillNo { get; set; } = string.Empty;
        public string ContactName { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public DateTime BillDate { get; set; }
        public string SalesType { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string CancelStatus { get; set; } = string.Empty;
        public decimal NetAmount { get; set; }
        public decimal DiscAmount { get; set; }
        public decimal TaxAmount { get; set; }
        public string Attender { get; set; } = string.Empty;
        public int IPayMode { get; set; }
        public string PaymentModeName { get; set; } = string.Empty;
    }

    [IgnoreAntiforgeryToken]
    public class SalesGridSalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<SalesGridSalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SalesGridItem> SalesList { get; set; } = new();
        public List<PaymentMode> PaymentModes { get; set; } = new();
        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }
        public string CancelCode { get; set; } = string.Empty;

        [BindProperty(SupportsGet = true)]
        public string? SearchBillNo { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime? FromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime? ToDate { get; set; }

        public SalesGridSalesModel(IConfiguration configuration, ILogger<SalesGridSalesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/SalesGrid_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/SalesGrid_Sales");
            CanEdit = await _permissionService.CanEditAsync(User, "/SalesGrid_Sales");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/SalesGrid_Sales") || await _permissionService.CanEditAsync(User, "/SalesGrid_Sales");

            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId != null)
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = "SELECT cancelcode FROM tblbranchsetting WHERE tenantid = @TenantId";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                var result = await cmd.ExecuteScalarAsync();
                CancelCode = result != null && result != DBNull.Value ? result.ToString() : string.Empty;
            }

            await LoadSalesAsync();
            await LoadPaymentModesAsync();
            return Page();
        }

        public async Task<JsonResult> OnGetGetBillDetailsAsync(int id)
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null)
            {
                return new JsonResult(new { error = "Invalid session" });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string billSql = @"SELECT * FROM ""tblsales"" WHERE ""salesid"" = @BillId AND ""TenantId"" = @TenantId";
                await using var billCmd = new NpgsqlCommand(billSql, con);
                billCmd.Parameters.AddWithValue("@BillId", id);
                billCmd.Parameters.AddWithValue("@TenantId", tenantId);
                
                await using var billReader = await billCmd.ExecuteReaderAsync();
                if (await billReader.ReadAsync())
                {
                    var billData = new
                    {
                        billNo = billReader.IsDBNull(billReader.GetOrdinal("billno")) ? "" : billReader.GetString(billReader.GetOrdinal("billno")),
                        customerName = billReader.IsDBNull(billReader.GetOrdinal("customername")) ? null : billReader.GetString(billReader.GetOrdinal("customername")),
                        billDate = billReader.GetDateTime(billReader.GetOrdinal("billdate")).ToString("dd/MM/yyyy hh:mm tt"),
                        salesType = "Cash to cancel",
                        status = billReader.IsDBNull(billReader.GetOrdinal("status")) ? "Active" : billReader.GetString(billReader.GetOrdinal("status")),
                        cancelStatus = !billReader.IsDBNull(billReader.GetOrdinal("cancelstatus")) && billReader.GetBoolean(billReader.GetOrdinal("cancelstatus")),
                        netAmount = billReader.IsDBNull(billReader.GetOrdinal("netamount")) ? 0 : billReader.GetDecimal(billReader.GetOrdinal("netamount")),
                        discount = billReader.IsDBNull(billReader.GetOrdinal("discount")) ? 0 : billReader.GetDecimal(billReader.GetOrdinal("discount")),
                        tax = billReader.IsDBNull(billReader.GetOrdinal("tax")) ? 0 : billReader.GetDecimal(billReader.GetOrdinal("tax")),
                        total = billReader.IsDBNull(billReader.GetOrdinal("total")) ? 0 : billReader.GetDecimal(billReader.GetOrdinal("total")),
                        isSplit = !billReader.IsDBNull(billReader.GetOrdinal("issplit")) && billReader.GetBoolean(billReader.GetOrdinal("issplit")),
                        paymentBreakdown = new List<object>()
                    };

                    billReader.Close(); // Close the first reader to execute another query

                    if (billData.isSplit)
                    {
                        const string splitSql = @"
                            SELECT pm.""paymentmode"", tp.""amount""
                            FROM ""tbltranspayment"" tp
                            JOIN ""tblpaymentmode"" pm ON tp.""paymentmodeid"" = pm.""paymentid""
                            WHERE tp.""salesid"" = @BillId";
                        
                        await using var splitCmd = new NpgsqlCommand(splitSql, con);
                        splitCmd.Parameters.AddWithValue("@BillId", id);
                        await using var splitReader = await splitCmd.ExecuteReaderAsync();
                        while (await splitReader.ReadAsync())
                        {
                            billData.paymentBreakdown.Add(new
                            {
                                mode = splitReader.GetString(0),
                                amount = splitReader.GetDecimal(1)
                            });
                        }
                    }
                    
                    return new JsonResult(billData);
                }
                
                return new JsonResult(new { error = "Bill not found" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading bill details");
                return new JsonResult(new { error = "Error loading bill details" });
            }
        }

        public async Task<JsonResult> OnGetGetBillItemsAsync(int id)
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null)
            {
                return new JsonResult(new { error = "Invalid session" });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string itemsSql = @"SELECT ts.*, i.itemname FROM ""tbltranssales"" ts 
                                         JOIN ""tblitems"" i ON ts.itemid = i.itemid 
                                         WHERE ts.salesid = @BillId";
                await using var itemsCmd = new NpgsqlCommand(itemsSql, con);
                itemsCmd.Parameters.AddWithValue("@BillId", id);
                
                var items = new List<object>();
                await using var itemsReader = await itemsCmd.ExecuteReaderAsync();
                while (await itemsReader.ReadAsync())
                {
                    items.Add(new
                    {
                        itemName = itemsReader.GetString(itemsReader.GetOrdinal("itemname")),
                        quantity = itemsReader.GetDecimal(itemsReader.GetOrdinal("quantity")),
                        unitPrice = itemsReader.GetDecimal(itemsReader.GetOrdinal("unitprice")),
                        tax = itemsReader.IsDBNull(itemsReader.GetOrdinal("tax")) ? 0 : itemsReader.GetDecimal(itemsReader.GetOrdinal("tax")),
                        amount = itemsReader.GetDecimal(itemsReader.GetOrdinal("amount"))
                    });
                }
                
                return new JsonResult(new { items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading bill items");
                return new JsonResult(new { error = "Error loading bill items" });
            }
        }

        public IActionResult OnPostPrint(int id)
        {
            return RedirectToPage("/PrintPreview", new { BillId = id, print = true });
        }

        public IActionResult OnPostPreview(int id)
        {
            return RedirectToPage("/PrintPreview", new { BillId = id });
        }

        public IActionResult OnPostKotPrint(int id)
        {
            return RedirectToPage("/PrintKOT_Temp", new { salesId = id });
        }


        public async Task<IActionResult> OnPostCancelAsync(int id)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/SalesGrid_Sales") && !await _permissionService.CanEditAsync(User, "/SalesGrid_Sales"))
            {
                return Forbid();
            }

            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null)
            {
                return BadRequest("Invalid session");
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Check current status
                const string checkSql = @"SELECT status FROM tblsales WHERE salesid = @SalesId AND ""CompanyId"" = @CompanyId AND ""TenantId"" = @TenantId";
                string status = string.Empty;
                await using (var checkCmd = new NpgsqlCommand(checkSql, con))
                {
                    checkCmd.Parameters.AddWithValue("@SalesId", id);
                    checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    checkCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    var result = await checkCmd.ExecuteScalarAsync();
                    status = result?.ToString() ?? string.Empty;
                }

                if (status == "Cancelled")
                {
                    TempData["ErrorMessage"] = "Bill is already cancelled.";
                    return RedirectToPage();
                }

                // 2. Load items to restore stock
                var itemsToRestore = new List<(int ItemId, decimal Quantity)>();
                const string selectItemsSql = @"SELECT itemid, quantity FROM tbltranssales WHERE salesid = @SalesId";
                await using (var selectItemsCmd = new NpgsqlCommand(selectItemsSql, con))
                {
                    selectItemsCmd.Parameters.AddWithValue("@SalesId", id);
                    await using var itemsReader = await selectItemsCmd.ExecuteReaderAsync();
                    while (await itemsReader.ReadAsync())
                    {
                        itemsToRestore.Add((itemsReader.GetInt32(0), itemsReader.GetDecimal(1)));
                    }
                }

                // 3. Start database transaction
                await using var trans = await con.BeginTransactionAsync();
                try
                {
                    // Update bill status
                    const string sql = @"UPDATE tblsales 
                                         SET ""status"" = 'Cancelled', 
                                             cancelstatus = true,
                                             canceltime = @CancelTime
                                         WHERE ""salesid"" = @SalesId 
                                           AND ""CompanyId"" = @CompanyId 
                                           AND ""TenantId"" = @TenantId";

                    await using (var cmd = new NpgsqlCommand(sql, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@SalesId", id);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        cmd.Parameters.AddWithValue("@TenantId", tenantId);
                        cmd.Parameters.AddWithValue("@CancelTime", DateTime.Now);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // Restore stock for each item (safely handles both VARCHAR and NUMERIC tblstock.quantity)
                    const string updateStockSql = @"
                        UPDATE public.tblstock 
                        SET quantity = CAST(CAST(COALESCE(NULLIF(quantity, ''), '0') AS NUMERIC) + @Qty AS VARCHAR)
                        WHERE itemid = @ItemId AND ""TenantId"" = @TenantId";

                    foreach (var item in itemsToRestore)
                    {
                        await using var updateStockCmd = new NpgsqlCommand(updateStockSql, con, trans);
                        updateStockCmd.Parameters.AddWithValue("@Qty", item.Quantity);
                        updateStockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        updateStockCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        await updateStockCmd.ExecuteNonQueryAsync();
                    }

                    await trans.CommitAsync();
                }
                catch (Exception txEx)
                {
                    await trans.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cancelling sales");
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostUpdatePaymentModeAsync(int salesId, int paymentModeId)
        {
            if (!await _permissionService.CanEditAsync(User, "/SalesGrid_Sales"))
            {
                return Forbid();
            }

            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;
            var isMultiPaymentStr = Request.Form["isMultiPayment"].ToString();
            var isMultiPayment = isMultiPaymentStr.Contains("true");
            var splitDataJson = Request.Form["splitDataJson"].ToString();

            _logger.LogInformation("Updating payment mode for SalesId: {SalesId}. IsMulti: {IsMulti}, SplitData: {SplitData}", salesId, isMultiPayment, splitDataJson);

            if (companyId == Guid.Empty || tenantId == null)
            {
                return BadRequest("Invalid session");
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var trans = await con.BeginTransactionAsync();

                try
                {
                    if (isMultiPayment && !string.IsNullOrEmpty(splitDataJson))
                    {
                        var splits = System.Text.Json.JsonSerializer.Deserialize<List<PaymentSplitDto>>(splitDataJson);
                        if (splits != null && splits.Count > 0)
                        {
                            // 1. Update tblsales: ipaymode = 0, issplit = true
                            const string updateSalesSql = @"UPDATE tblsales SET ""ipaymode"" = 0, ""issplit"" = true WHERE ""salesid"" = @SalesId";
                            await using var cmdUpdate = new NpgsqlCommand(updateSalesSql, con, trans);
                            cmdUpdate.Parameters.AddWithValue("@SalesId", salesId);
                            await cmdUpdate.ExecuteNonQueryAsync();

                            // 2. Delete existing splits
                            const string deleteSplitsSql = @"DELETE FROM tbltranspayment WHERE ""salesid"" = @SalesId";
                            await using var cmdDelete = new NpgsqlCommand(deleteSplitsSql, con, trans);
                            cmdDelete.Parameters.AddWithValue("@SalesId", salesId);
                            await cmdDelete.ExecuteNonQueryAsync();

                            // 3. Insert new splits
                            const string insertSplitSql = @"
                                INSERT INTO tbltranspayment (""salesid"", ""paymentmodeid"", ""amount"", ""CompanyId"", ""TenantId"") 
                                VALUES (@SalesId, @PaymentModeId, @Amount, @CompanyId, @TenantId)";
                            
                            foreach (var split in splits)
                            {
                                await using var cmdInsert = new NpgsqlCommand(insertSplitSql, con, trans);
                                cmdInsert.Parameters.AddWithValue("@SalesId", salesId);
                                cmdInsert.Parameters.AddWithValue("@PaymentModeId", split.PaymentModeId);
                                cmdInsert.Parameters.AddWithValue("@Amount", split.Amount);
                                cmdInsert.Parameters.AddWithValue("@CompanyId", companyId);
                                cmdInsert.Parameters.AddWithValue("@TenantId", tenantId);
                                await cmdInsert.ExecuteNonQueryAsync();
                            }
                        }
                    }
                    else
                    {
                        // Single payment mode
                        const string sql = @"UPDATE tblsales SET ""ipaymode"" = @PaymentModeId, ""issplit"" = false WHERE ""salesid"" = @SalesId";
                        await using var cmd = new NpgsqlCommand(sql, con, trans);
                        cmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId);
                        cmd.Parameters.AddWithValue("@SalesId", salesId);
                        await cmd.ExecuteNonQueryAsync();

                        // Clear any existing splits
                        const string deleteSplitsSql = @"DELETE FROM tbltranspayment WHERE ""salesid"" = @SalesId";
                        await using var cmdDelete = new NpgsqlCommand(deleteSplitsSql, con, trans);
                        cmdDelete.Parameters.AddWithValue("@SalesId", salesId);
                        await cmdDelete.ExecuteNonQueryAsync();
                    }

                    await trans.CommitAsync();
                }
                catch (Exception ex)
                {
                    await trans.RollbackAsync();
                    _logger.LogError(ex, "Error updating payment mode in transaction");
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating payment mode");
            }

            return RedirectToPage();
        }

        public class PaymentSplitDto
        {
            public int PaymentModeId { get; set; }
            public decimal Amount { get; set; }
        }

        private async Task LoadPaymentModesAsync()
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT paymentid, paymentmode FROM tblpaymentmode ORDER BY paymentmode;";
                await using var cmd = new NpgsqlCommand(sql, con);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    PaymentModes.Add(new PaymentMode
                    {
                        PaymentId = reader.GetInt32(0),
                        PaymentModeName = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading payment modes");
            }
        }

        private async Task LoadSalesAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null)
            {
                _logger.LogWarning("Cannot load sales: CompanyId or TenantId is missing");
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        s.""salesid"",
                        s.""billno"",
                        s.""billno"" as dailybillno,
                        COALESCE(s.""customername"", '') as contactname,
                        COALESCE(s.""total"", 0) as totalamount,
                        s.""billdate"",
                        COALESCE(st.""salestype"", 'Direct') as salestype,
                        COALESCE(s.""status"", 'Active') as status,
                        COALESCE(s.""cancelstatus"", false) as cancelstatus,
                        COALESCE(s.""netamount"", 0) as netamount,
                        COALESCE(s.""discount"", 0) as discamount,
                        COALESCE(s.""tax"", 0) as taxamount,
                        COALESCE(a.""name"", s.""ordertakenby"", '') as attender,
                        COALESCE(s.""ipaymode"", 0) as ipaymode,
                        CASE 
                            WHEN s.""ipaymode"" = 0 AND s.""issplit"" = true THEN 'Multi Payment'
                            ELSE COALESCE(pm.""paymentmode"", 'N/A')
                        END as paymentmodename
                    FROM tblsales s
                    LEFT JOIN tblsalestypemaster st ON s.""salestypeid"" = st.""salestypeid""
                    LEFT JOIN tblattender a ON s.""attid"" = a.""attid""
                    LEFT JOIN tblpaymentmode pm ON s.""ipaymode"" = pm.""paymentid""
                    WHERE s.""CompanyId"" = @CompanyId 
                      AND s.""TenantId"" = @TenantId";

                // Add filters
                if (!string.IsNullOrWhiteSpace(SearchBillNo))
                {
                    sql += " AND s.\"billno\" ILIKE @SearchBillNo";
                }

                if (FromDate.HasValue)
                {
                    sql += " AND s.\"billdate\" >= @FromDate";
                }

                if (ToDate.HasValue)
                {
                    sql += " AND s.\"billdate\" <= @ToDate";
                }

                sql += " ORDER BY s.\"billdate\" DESC, s.\"billno\" DESC LIMIT 5";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);

                if (!string.IsNullOrWhiteSpace(SearchBillNo))
                {
                    cmd.Parameters.AddWithValue("@SearchBillNo", $"%{SearchBillNo}%");
                }

                if (FromDate.HasValue)
                {
                    cmd.Parameters.AddWithValue("@FromDate", FromDate.Value);
                }

                if (ToDate.HasValue)
                {
                    cmd.Parameters.AddWithValue("@ToDate", ToDate.Value.AddDays(1).AddSeconds(-1));
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    SalesList.Add(new SalesGridItem
                    {
                        SalesId = reader.GetInt32(0),
                        BillNo = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        DailyBillNo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        ContactName = reader.GetString(3),
                        TotalAmount = reader.GetDecimal(4),
                        BillDate = reader.GetDateTime(5),
                        SalesType = reader.GetString(6),
                        Status = reader.GetString(7),
                        CancelStatus = reader.GetBoolean(8) ? "Yes" : "No",
                        NetAmount = reader.GetDecimal(9),
                        DiscAmount = reader.GetDecimal(10),
                        TaxAmount = reader.GetDecimal(11),
                        Attender = reader.GetString(12),
                        IPayMode = reader.GetInt32(13),
                        PaymentModeName = reader.GetString(14)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading sales");
            }
        }
    }
}
