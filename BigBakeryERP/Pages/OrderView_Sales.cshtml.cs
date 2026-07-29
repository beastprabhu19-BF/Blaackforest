using System;
using System.Collections.Generic;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using BigBakeryERP.Services;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    public class OrderViewModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OrderViewModel> _logger;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }

        public List<OrderView> OrderList { get; set; }
        public List<PaymentModeDto> PaymentModes { get; set; } = new List<PaymentModeDto>();

        public OrderViewModel(IConfiguration configuration, ILogger<OrderViewModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            OrderList = new List<OrderView>();
        }

        public class PaymentModeDto
        {
            public int PaymentId { get; set; }
            public string PaymentModeName { get; set; }
        }

        public async Task<IActionResult> OnGet()
        {
            if (!await _permissionService.CanViewAsync(User, "/OrderView_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/OrderView_Sales");
            CanEdit = await _permissionService.CanEditAsync(User, "/OrderView_Sales");

            Guid tenantId = Guid.Empty;

            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid))
            {
                tenantId = claimGuid;
                _logger.LogInformation("OrderViewModel.OnGet - TenantId from claim: {TenantId}", tenantId);
            }
            else
            {
                _logger.LogWarning("OrderViewModel.OnGet - TenantId could not be resolved from user claim.");
            }

            LoadOrders(tenantId);
            await LoadPaymentModesAsync();

            // Clear any potential leftover TempData from payment flows
            if (TempData["OrderId"] != null) TempData.Remove("OrderId");
            if (TempData["IsPaymentMode"] != null) TempData.Remove("IsPaymentMode");

            return Page();
        }

        #region Balance Payment Handler (Redirects to Order Form in Payment Mode)
        public async Task<IActionResult> OnPostPayment(int orderId)
        {
            if (!await _permissionService.CanEditAsync(User, "/OrderView_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            TempData["OrderId"] = orderId;
            TempData["IsPaymentMode"] = true;
            return RedirectToPage("/OrderForm_Sales");
        }
        #endregion

        private void LoadOrders(Guid tenantId)
        {
            OrderList = new List<OrderView>();

            _logger.LogInformation("LoadOrders called for TenantId: {TenantId}", tenantId);

            if (tenantId == Guid.Empty)
            {
                _logger.LogWarning("Warning: TenantId is empty. Aborting LoadOrders.");
                return;
            }

            using (var conn = new NpgsqlConnection(_conn))
            {
                try
                {
                    conn.Open();
                    string query = @"
                        SELECT 
                            o.orderid, o.bookno, o.ordercustomername, o.ordermobileno, o.orderno,
                            o.total, o.balancetobepaid, o.deliverydate, o.orderdate, o.refundamount, o.status,
                            COALESCE(os.deliverstatus, 'Pending') as deliverstatus,
                            o.ipaymode, pm.paymentmode as paymentmodename,
                            COALESCE((SELECT COUNT(DISTINCT DATE_TRUNC('minute', tx.transdate)) FROM public.tblorderpaymenttransaction tx WHERE tx.orderid = o.orderid), 0) as paymentcount
                        FROM tblorder o
                        LEFT JOIN tblordersummary os ON o.orderid = os.orderid
                        LEFT JOIN tblpaymentmode pm ON o.ipaymode = pm.paymentid
                        WHERE o.""TenantId"" = @tenantid
                          AND (
                              (COALESCE(os.deliverstatus, 'Pending') = 'Cancelled' AND o.deliverydate >= CURRENT_DATE - INTERVAL '1 day' AND o.deliverydate <= CURRENT_DATE + INTERVAL '1 day')
                              OR
                              (COALESCE(os.deliverstatus, 'Pending') != 'Cancelled' AND (COALESCE(os.deliverstatus, 'Pending') != 'Delivered' OR o.balancetobepaid > 0 OR o.deliverydate >= CURRENT_DATE - INTERVAL '1 day'))
                          )
                        ORDER BY o.deliverydate ASC;";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@tenantid", NpgsqlDbType.Uuid).Value = tenantId;

                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var total = reader["total"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["total"]);
                                var balance = reader["balancetobepaid"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["balancetobepaid"]);

                                OrderList.Add(new OrderView
                                {
                                    OrderId = reader["orderid"] == DBNull.Value ? 0 : Convert.ToInt32(reader["orderid"]),
                                    BookNo = reader["bookno"]?.ToString(),
                                    CustomerName = reader["ordercustomername"]?.ToString(),
                                    Mobile = reader["ordermobileno"]?.ToString(),
                                    OrderNo = reader["orderno"]?.ToString(),
                                    TotalAmount = total,
                                    Balance = balance,
                                    PaidAmount = total - balance,
                                    DeliveryDate = reader["deliverydate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["deliverydate"]),
                                    OrderDate = reader["orderdate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["orderdate"]),
                                    RefundAmount = reader["refundamount"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["refundamount"]),
                                    DeliveryStatus = reader["deliverstatus"]?.ToString(),
                                    IPayMode = reader["ipaymode"] == DBNull.Value ? 0 : Convert.ToInt32(reader["ipaymode"]),
                                    PaymentModeName = reader["paymentmodename"]?.ToString() ?? (reader["ipaymode"] != DBNull.Value && Convert.ToInt32(reader["ipaymode"]) == 0 ? "Multi Payment" : "N/A"),
                                    EditStatus = "N",
                                    PaymentCount = reader["paymentcount"] == DBNull.Value ? 0 : Convert.ToInt32(reader["paymentcount"])
                                });
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading orders for TenantId {TenantId}", tenantId);
                }
            }
        }

        private async Task LoadPaymentModesAsync()
        {
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = "SELECT paymentid, paymentmode FROM tblpaymentmode WHERE \"CompanyId\" = @CompanyId ORDER BY paymentmode";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    PaymentModes.Add(new PaymentModeDto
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

        private Guid GetCompanyId()
        {
            var claimVal = User.FindFirst("CompanyId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid))
            {
                return claimGuid;
            }
            return Guid.Empty;
        }

        public async Task<JsonResult> OnGetGetOrderDetailsAsync(int id)
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT ipaymode, bookno, total, issplit FROM tblorder WHERE orderid = @OrderId";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@OrderId", id);

                int iPayMode = 0;
                string bookNo = "";
                decimal total = 0;
                bool isSplit = false;

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    iPayMode = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                    bookNo = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    total = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2);
                    isSplit = reader.IsDBNull(3) ? false : reader.GetBoolean(3);
                }
                else
                {
                    return new JsonResult(new { error = "Order not found" });
                }
                await reader.CloseAsync();

                var breakdown = new List<object>();
                if (isSplit)
                {
                    const string splitSql = @"SELECT pm.paymentmode, tp.amount 
                                             FROM tbltranspayment tp 
                                             JOIN tblpaymentmode pm ON tp.paymentmodeid = pm.paymentid 
                                             WHERE tp.orderid = @OrderId";
                    await using var splitCmd = new NpgsqlCommand(splitSql, con);
                    splitCmd.Parameters.AddWithValue("@OrderId", id);
                    await using var splitReader = await splitCmd.ExecuteReaderAsync();
                    while (await splitReader.ReadAsync())
                    {
                        breakdown.Add(new { mode = splitReader.GetString(0), amount = splitReader.GetDecimal(1) });
                    }
                }

                return new JsonResult(new
                {
                    ipaymode = iPayMode,
                    bookno = bookNo,
                    total = total,
                    isSplit = isSplit,
                    paymentBreakdown = breakdown
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading order details");
                return new JsonResult(new { error = "Error loading order details" });
            }
        }

        #region Edit Payment Mode Handler (Updates Payment Mode & Split Breakdown)
        public async Task<IActionResult> OnPostUpdateOrderPaymentModeAsync(int orderId, int paymentModeId, bool isMultiPayment, string splitDataJson)
        {
            if (!await _permissionService.CanEditAsync(User, "/OrderView_Sales"))
            {
                return Forbid();
            }

            _logger.LogInformation("Updating order payment mode for OrderId: {OrderId}. Multi: {IsMulti}", orderId, isMultiPayment);

            try
            {
                var companyId = GetCompanyId();
                var claimVal = User.FindFirst("TenantId")?.Value;
                Guid.TryParse(claimVal, out var tenantId);

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var trans = await con.BeginTransactionAsync();

                try
                {
                    // 1. Update Main Order Table
                    const string sql = @"UPDATE tblorder SET ""ipaymode"" = @PaymentModeId, ""issplit"" = @IsSplit WHERE ""orderid"" = @OrderId";
                    await using (var cmd = new NpgsqlCommand(sql, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@PaymentModeId", isMultiPayment ? 0 : paymentModeId);
                        cmd.Parameters.AddWithValue("@IsSplit", isMultiPayment);
                        cmd.Parameters.AddWithValue("@OrderId", orderId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // 2. Clear Existing Splits
                    const string delSql = "DELETE FROM tbltranspayment WHERE orderid = @OrderId";
                    await using (var delCmd = new NpgsqlCommand(delSql, con, trans))
                    {
                        delCmd.Parameters.AddWithValue("@OrderId", orderId);
                        await delCmd.ExecuteNonQueryAsync();
                    }

                    // 3. Insert New Splits if Multi
                    if (isMultiPayment && !string.IsNullOrEmpty(splitDataJson))
                    {
                        var splits = System.Text.Json.JsonSerializer.Deserialize<List<PaymentSplitDto>>(splitDataJson);
                        if (splits != null)
                        {
                            foreach (var s in splits)
                            {
                                const string insSql = @"INSERT INTO tbltranspayment (orderid, paymentmodeid, amount, ""CompanyId"", ""TenantId"") 
                                                       VALUES (@OrderId, @ModeId, @Amount, @CompanyId, @TenantId)";
                                await using var insCmd = new NpgsqlCommand(insSql, con, trans);
                                insCmd.Parameters.AddWithValue("@OrderId", orderId);
                                insCmd.Parameters.AddWithValue("@ModeId", s.PaymentModeId);
                                insCmd.Parameters.AddWithValue("@Amount", s.Amount);
                                insCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                insCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                await insCmd.ExecuteNonQueryAsync();
                            }
                        }
                    }

                    // 4. Update initial transaction records in tblorderpaymenttransaction for report consistency
                    if (!isMultiPayment)
                    {
                        const string updateTxSql = @"UPDATE public.tblorderpaymenttransaction SET paymodeid = @PaymentModeId WHERE orderid = @OrderId AND paytype IN ('Adv', 'Full')";
                        await using var updateTxCmd = new NpgsqlCommand(updateTxSql, con, trans);
                        updateTxCmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId);
                        updateTxCmd.Parameters.AddWithValue("@OrderId", orderId);
                        await updateTxCmd.ExecuteNonQueryAsync();
                    }
                    else if (!string.IsNullOrEmpty(splitDataJson))
                    {
                        // Clear previous initial payment transaction entries for this order
                        const string delTxSql = @"DELETE FROM public.tblorderpaymenttransaction WHERE orderid = @OrderId AND paytype IN ('Adv', 'Full')";
                        await using var delTxCmd = new NpgsqlCommand(delTxSql, con, trans);
                        delTxCmd.Parameters.AddWithValue("@OrderId", orderId);
                        await delTxCmd.ExecuteNonQueryAsync();

                        string bookNo = "";
                        DateTime orderDate = DateTime.Now;
                        const string selOrdSql = @"SELECT bookno, orderdate FROM tblorder WHERE orderid = @OrderId";
                        await using var selOrdCmd = new NpgsqlCommand(selOrdSql, con, trans);
                        selOrdCmd.Parameters.AddWithValue("@OrderId", orderId);
                        await using var rd = await selOrdCmd.ExecuteReaderAsync();
                        if (await rd.ReadAsync())
                        {
                            bookNo = rd.IsDBNull(0) ? "" : rd.GetString(0);
                            orderDate = rd.IsDBNull(1) ? DateTime.Now : rd.GetDateTime(1);
                        }
                        await rd.CloseAsync();

                        var splits = System.Text.Json.JsonSerializer.Deserialize<List<PaymentSplitDto>>(splitDataJson);
                        if (splits != null)
                        {
                            foreach (var s in splits)
                            {
                                const string insTxSql = @"
                                    INSERT INTO public.tblorderpaymenttransaction 
                                    (orderid, billno, billdate, paytype, amount, paymodeid, transdate, createdby, ""CompanyId"", ""TenantId"")
                                    VALUES (@OrderId, @BillNo, @BillDate, 'Adv', @Amount, @Pid, @TransDate, @User, @Cid, @Tid)";
                                await using var insTxCmd = new NpgsqlCommand(insTxSql, con, trans);
                                insTxCmd.Parameters.AddWithValue("@OrderId", orderId);
                                insTxCmd.Parameters.AddWithValue("@BillNo", (object?)bookNo ?? DBNull.Value);
                                insTxCmd.Parameters.AddWithValue("@BillDate", orderDate);
                                insTxCmd.Parameters.AddWithValue("@Amount", s.Amount);
                                insTxCmd.Parameters.AddWithValue("@Pid", s.PaymentModeId);
                                insTxCmd.Parameters.AddWithValue("@TransDate", DateTime.Now);
                                insTxCmd.Parameters.AddWithValue("@User", User.Identity?.Name ?? "system");
                                insTxCmd.Parameters.AddWithValue("@Cid", companyId);
                                insTxCmd.Parameters.AddWithValue("@Tid", tenantId);
                                await insTxCmd.ExecuteNonQueryAsync();
                            }
                        }
                    }

                    await trans.CommitAsync();
                }
                catch
                {
                    await trans.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating order payment mode");
            }

            return RedirectToPage();
        }
        #endregion

        public async Task<IActionResult> OnPostDeleteAsync(int orderId)
        {
            if (!await _permissionService.CanEditAsync(User, "/OrderView_Sales"))
            {
                return Forbid();
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var trans = await con.BeginTransactionAsync();

                try
                {
                    // 1. Update tblorder
                    const string sqlOrder = @"UPDATE tblorder SET iscancel = 1, status = 'Cancelled' WHERE orderid = @OrderId";
                    await using (var cmd = new NpgsqlCommand(sqlOrder, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@OrderId", orderId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // 2. Update tblordersummary
                    const string sqlSummary = @"UPDATE tblordersummary SET iscancel = 1, deliverstatus = 'Cancelled' WHERE orderid = @OrderId";
                    await using (var cmd = new NpgsqlCommand(sqlSummary, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@OrderId", orderId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    await trans.CommitAsync();
                    _logger.LogInformation("Order {OrderId} cancelled successfully", orderId);
                }
                catch (Exception ex)
                {
                    await trans.RollbackAsync();
                    _logger.LogError(ex, "Error cancelling order {OrderId} inside transaction", orderId);
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cancelling order {OrderId}", orderId);
            }

            return RedirectToPage();
        }

        public class PaymentSplitDto
        {
            public int PaymentModeId { get; set; }
            public decimal Amount { get; set; }
        }
    }

    public class OrderView
    {
        public int OrderId { get; set; }
        public string BookNo { get; set; }
        public string CustomerName { get; set; }
        public string Mobile { get; set; }
        public string OrderNo { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal Balance { get; set; }
        public DateTime DeliveryDate { get; set; }
        public DateTime OrderDate { get; set; }
        public decimal RefundAmount { get; set; }
        public string DeliveryStatus { get; set; }
        public string EditStatus { get; set; } = "";
        public decimal PaidAmount { get; set; } = 0;
        public int IPayMode { get; set; }
        public string PaymentModeName { get; set; }
        public int PaymentCount { get; set; }
    }
}