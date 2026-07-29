using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Newtonsoft.Json;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class FinalSettlement_SalesModel : PageModel
    {
        private readonly string _connectionString;
        private readonly ILogger<FinalSettlement_SalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;
        private readonly IEmailService _emailService;

        public FinalSettlement_SalesModel(IConfiguration configuration, ILogger<FinalSettlement_SalesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService, IEmailService emailService)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            _emailService = emailService;
        }

        [BindProperty(SupportsGet = true)]
        public DateTime BusinessDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public Guid? BranchId { get; set; }

        public SettlementSummary Summary { get; set; } = new SettlementSummary();
        public List<DenominationRow> Denominations { get; set; } = new List<DenominationRow>();
        public List<DenominationRow> DenominationsOffice { get; set; } = new List<DenominationRow>();
        public List<DenominationRow> DenominationsClosing { get; set; } = new List<DenominationRow>();
        
        public bool IsSubmitted { get; set; } = false;
        public bool IsDenominationsLocked { get; set; } = false;
        public bool IsStockAdjusted { get; set; } = false;
        public decimal SavedPhysicalCash { get; set; } = 0;
        public decimal SavedCashToOffice { get; set; } = 0;
        public string SavedComments { get; set; } = "";

        public List<PendingOrderInfo> PendingOrders { get; set; } = new List<PendingOrderInfo>();
        public bool HasPendingOrders => PendingOrders.Any();

        public string BranchName { get; set; }
        public string CurrentTenantId { get; set; }

        public bool IsBlockedByTime { get; set; } = false;
        public string BlockedMessage { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return RedirectToPage("/Login");

            // RBAC: Check for view access
            if (!await _permissionService.CanViewAsync(User, "/FinalSettlement_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            bool isAdmin = role == "Admin";
            if (isAdmin && BranchId.HasValue)
            {
                tenantId = BranchId.Value;
            }

            try {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();
                using var altCmd = new NpgsqlCommand("ALTER TABLE public.tblfinalsettlement ADD COLUMN IF NOT EXISTS opening_cash numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS closing_cash numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS cash_to_office numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS card_collection numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS upi_collection numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS expenses_total numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS is_finalized boolean DEFAULT true, ADD COLUMN IF NOT EXISTS denominations_office JSONB, ADD COLUMN IF NOT EXISTS denominations_closing JSONB;", conn);
                await altCmd.ExecuteNonQueryAsync();
            } catch {}

            // Check if day close time has passed
            if (await IsBeforeCloseTime(tenantId.Value, BusinessDate))
            {
                IsBlockedByTime = true;
                string dayCloseTimeStr = await GetDayCloseTimeStr(tenantId.Value);
                if (TimeSpan.TryParse(dayCloseTimeStr, out TimeSpan closeTime))
                {
                    BlockedMessage = $"Today's Final Settlement for {BusinessDate:dd-MMM-yyyy} can only be opened after the configured day close time: {DateTime.Today.Add(closeTime):hh:mm tt}.";
                }
                else
                {
                    BlockedMessage = $"Today's Final Settlement for {BusinessDate:dd-MMM-yyyy} can only be opened after the configured day close time ({dayCloseTimeStr}).";
                }
            }
            else
            {
                await LoadSettlementData(tenantId.Value);
                await CheckExistingSettlement(tenantId.Value);
                await CheckStockAdjustmentStatus(tenantId.Value);
            }
            
            BranchName = User.FindFirst("BranchName")?.Value ?? "Store";
            CurrentTenantId = tenantId.Value.ToString();
            
            if (!IsDenominationsLocked)
            {
                InitializeDenominations();
            }

            return Page();
        }

        private void InitializeDenominations()
        {
            int[] values = { 500, 200, 100, 50, 20, 10, 5, 2, 1 };
            Denominations = values.Select(v => new DenominationRow { Value = v, Count = 0 }).ToList();
            DenominationsOffice = values.Select(v => new DenominationRow { Value = v, Count = 0 }).ToList();
            DenominationsClosing = values.Select(v => new DenominationRow { Value = v, Count = 0 }).ToList();
        }

        private async Task CheckExistingSettlement(Guid tenantId)
        {
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                string sql = @"SELECT physicalcash_actual, denominations, comments, is_finalized, cash_to_office, denominations_office, denominations_closing FROM tblfinalsettlement WHERE settlementdate::date = @date::date AND ""TenantId"" = @tid";
                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            bool isFinalized = reader.IsDBNull(3) || reader.GetBoolean(3);
                            if (isFinalized) {
                                IsSubmitted = true;
                            }
                            IsDenominationsLocked = true;
                            SavedPhysicalCash = reader.GetDecimal(0);
                            
                            string denomsJson = reader.IsDBNull(1) ? "" : reader.GetString(1);
                            if (!string.IsNullOrEmpty(denomsJson))
                                Denominations = JsonConvert.DeserializeObject<List<DenominationRow>>(denomsJson);
                            else
                                InitializeDenominations();

                            string denomsOfficeJson = reader.IsDBNull(5) ? "" : reader.GetString(5);
                            if (!string.IsNullOrEmpty(denomsOfficeJson))
                                DenominationsOffice = JsonConvert.DeserializeObject<List<DenominationRow>>(denomsOfficeJson);
                            else
                            {
                                int[] values = { 500, 200, 100, 50, 20, 10, 5, 2, 1 };
                                DenominationsOffice = values.Select(v => new DenominationRow { Value = v, Count = 0 }).ToList();
                            }

                            string denomsClosingJson = reader.IsDBNull(6) ? "" : reader.GetString(6);
                            if (!string.IsNullOrEmpty(denomsClosingJson))
                                DenominationsClosing = JsonConvert.DeserializeObject<List<DenominationRow>>(denomsClosingJson);
                            else
                            {
                                int[] values = { 500, 200, 100, 50, 20, 10, 5, 2, 1 };
                                DenominationsClosing = values.Select(v => new DenominationRow { Value = v, Count = 0 }).ToList();
                            }

                            SavedComments = reader.IsDBNull(2) ? "" : reader.GetString(2);
                            SavedCashToOffice = reader.IsDBNull(4) ? 0m : reader.GetDecimal(4);
                        }
                    }
                }
            }
        }

        private async Task CheckStockAdjustmentStatus(Guid tenantId)
        {
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                const string sql = @"SELECT COUNT(1) FROM tblstockadjustment WHERE adjustment_date::date = @date AND ""TenantId"" = @tid";
                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    IsStockAdjusted = (long)await cmd.ExecuteScalarAsync() > 0;
                }
            }
        }

        private async Task LoadSettlementData(Guid tenantId)
        {
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();

                var cardModeIds = new List<int>();
                var upiModeIds = new List<int>();
                int cashModeId = 0;
                using (var cmd = new NpgsqlCommand("SELECT paymentid, paymentmode FROM tblpaymentmode", conn))
                {
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        int id = reader.GetInt32(0);
                        string mode = reader.GetString(1).ToLower();
                        if (mode.Contains("cash")) cashModeId = id;
                        else if (mode.Contains("card")) cardModeIds.Add(id);
                        else if (mode.Contains("upi") || mode.Contains("paytm") || mode.Contains("online") || mode.Contains("bank") || mode.Contains("qr")) upiModeIds.Add(id);
                    }
                }
                if (cardModeIds.Count == 0) cardModeIds.Add(-99);
                if (upiModeIds.Count == 0) upiModeIds.Add(-99);

                string cardIdsStr = string.Join(",", cardModeIds);
                string upiIdsStr = string.Join(",", upiModeIds);

                async Task<decimal> FetchSalesAmountAsync(string modeCondition)
                {
                    string sql = $@"
                        SELECT COALESCE(SUM(amount), 0)
                        FROM (
                            SELECT s.total as amount 
                            FROM tblsales s
                            LEFT JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                            WHERE s.""TenantId"" = @bid 
                              AND s.billdate::date = @date 
                              AND s.status = 'Active' 
                              AND ({modeCondition.Replace("ipaymode", "s.ipaymode")})
                              AND (st.salestype IS NULL OR LOWER(st.salestype) NOT IN ('website / app', 'swiggy', 'zomato', 'complimentary', 'staff credit'))
                            
                            UNION ALL
                            
                            SELECT tp.amount 
                            FROM tbltranspayment tp 
                            JOIN tblsales s ON tp.salesid = s.salesid 
                            LEFT JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                            WHERE s.""TenantId"" = @bid 
                              AND s.billdate::date = @date 
                              AND s.status = 'Active' 
                              AND s.ipaymode = 0 
                              AND ({modeCondition.Replace("ipaymode", "tp.paymentmodeid")})
                              AND (st.salestype IS NULL OR LOWER(st.salestype) NOT IN ('website / app', 'swiggy', 'zomato', 'complimentary', 'staff credit'))
                        ) as combined";
                    using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    return (decimal)await cmd.ExecuteScalarAsync();
                }

                async Task<decimal> FetchOrderAmountAsync(string modeCondition)
                {
                    string sql = $@"
                        SELECT COALESCE(SUM(t.amount), 0)
                        FROM public.tblorderpaymenttransaction t
                        JOIN public.tblorder o ON t.orderid = o.orderid
                        WHERE t.""TenantId"" = @bid 
                          AND t.transdate::date = @date 
                          AND o.status != 'Deleted' 
                          AND ({modeCondition.Replace("ipaymode", "t.paymodeid")})";
                    using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    return (decimal)await cmd.ExecuteScalarAsync();
                }

                Summary.RegularSalesCash = await FetchSalesAmountAsync($"ipaymode = {cashModeId}");
                Summary.RegularSalesCard = await FetchSalesAmountAsync($"ipaymode IN ({cardIdsStr})");
                Summary.RegularSalesUpi = await FetchSalesAmountAsync($"ipaymode IN ({upiIdsStr})");

                Summary.OrderFormCash = await FetchOrderAmountAsync($"ipaymode = {cashModeId}");
                Summary.OrderFormCard = await FetchOrderAmountAsync($"ipaymode IN ({cardIdsStr})");
                Summary.OrderFormUpi = await FetchOrderAmountAsync($"ipaymode IN ({upiIdsStr})");

                async Task<decimal> FetchSalesTypeAmountAsync(string typeName)
                {
                    string sql = $@"
                        SELECT COALESCE(SUM(s.total), 0)
                        FROM tblsales s
                        JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                        WHERE s.""TenantId"" = @bid AND s.billdate::date = @date AND s.status = 'Active' 
                        AND LOWER(st.salestype) = @typeName";
                    using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    cmd.Parameters.AddWithValue("typeName", typeName.ToLower());
                    return (decimal)await cmd.ExecuteScalarAsync();
                }

                Summary.OnlineSales = await FetchSalesTypeAmountAsync("Website / App");
                Summary.SwiggySales = await FetchSalesTypeAmountAsync("Swiggy");
                Summary.ZomatoSales = await FetchSalesTypeAmountAsync("Zomato");

                async Task<decimal> FetchStaffCreditSalesAsync()
                {
                    string sql = $@"
                        SELECT COALESCE(SUM(amount), 0)
                        FROM (
                            SELECT s.total as amount 
                            FROM tblsales s
                            LEFT JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                            LEFT JOIN tblpaymentmode pm ON s.ipaymode = pm.paymentid
                            WHERE s.""TenantId"" = @bid 
                              AND s.billdate::date = @date 
                              AND s.status = 'Active' 
                              AND (LOWER(COALESCE(pm.paymentmode, '')) LIKE '%staff%' OR LOWER(COALESCE(st.salestype, '')) LIKE '%staff%')
                            
                            UNION ALL
                            
                            SELECT tp.amount 
                            FROM tbltranspayment tp 
                            JOIN tblsales s ON tp.salesid = s.salesid 
                            LEFT JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                            LEFT JOIN tblpaymentmode pm ON tp.paymentmodeid = pm.paymentid
                            WHERE s.""TenantId"" = @bid 
                              AND s.billdate::date = @date 
                              AND s.status = 'Active' 
                              AND s.ipaymode = 0 
                              AND (LOWER(COALESCE(pm.paymentmode, '')) LIKE '%staff%' OR LOWER(COALESCE(st.salestype, '')) LIKE '%staff%')
                        ) as combined";
                    using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    return (decimal)await cmd.ExecuteScalarAsync();
                }

                async Task<decimal> FetchStaffCreditOrdersAsync()
                {
                    string sql = $@"
                        SELECT COALESCE(SUM(t.amount), 0)
                        FROM public.tblorderpaymenttransaction t
                        JOIN public.tblorder o ON t.orderid = o.orderid
                        LEFT JOIN public.tblpaymentmode pm ON t.paymodeid = pm.paymentid
                        WHERE t.""TenantId"" = @bid 
                          AND t.transdate::date = @date 
                          AND o.status != 'Deleted' 
                          AND LOWER(COALESCE(pm.paymentmode, '')) LIKE '%staff%'";
                    using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    return (decimal)await cmd.ExecuteScalarAsync();
                }

                Summary.StaffCredit = await FetchStaffCreditSalesAsync() + await FetchStaffCreditOrdersAsync();

                // Fetch Yesterday's Closing Cash for Opening Cash
                using (var cmd = new NpgsqlCommand(@"SELECT closing_cash FROM tblfinalsettlement WHERE ""TenantId"" = @tid AND settlementdate < @date ORDER BY settlementdate DESC LIMIT 1", conn))
                {
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    var res = await cmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value && Convert.ToDecimal(res) > 0) 
                        Summary.OpeningCash = Convert.ToDecimal(res);
                    else
                        Summary.OpeningCash = Summary.PettyCash;
                }

                // Fetch Petty Cash setting
                using (var cmd = new NpgsqlCommand(@"SELECT pettycash_amount FROM tblbranchsetting WHERE tenantid = @tid", conn))
                {
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    var res = await cmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value) Summary.PettyCash = Convert.ToDecimal(res);
                }

                // 1. Expenses
                using (var cmd = new NpgsqlCommand(@"SELECT COALESCE(SUM(amount), 0) FROM tblexpenses WHERE ""TenantId"" = @tid AND date::date = @date", conn))
                {
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    Summary.TotalExpense = (decimal)await cmd.ExecuteScalarAsync();
                }

                // 2. Stock Request (tblpurchaserequest)
                string stockReqSql = @"
                    SELECT COALESCE(SUM(tp.order_qty), 0), COALESCE(SUM(tp.order_qty * COALESCE(i.rate, 0)), 0)
                    FROM tblpurchaserequest pr
                    JOIN tbltranspurchaserequest tp ON pr.requestno = tp.requestid AND pr.""TenantId"" = tp.""TenantId""
                    LEFT JOIN tblitems i ON tp.itemid = i.itemid
                    WHERE pr.""TenantId"" = @tid AND pr.requestdate::date = @date AND pr.iscancel = 0";
                using (var cmd = new NpgsqlCommand(stockReqSql, conn))
                {
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Summary.StockRequestQty = reader.GetDecimal(0);
                        Summary.StockRequestAmt = reader.GetDecimal(1);
                    }
                }
                // 3. Goods Received (Linked via dc_no)
                string receivedSql = @"
                    SELECT COALESCE(SUM(CAST(NULLIF(tr.received_qty, '') AS NUMERIC)), 0), 
                           COALESCE(SUM(CAST(NULLIF(tr.received_qty, '') AS NUMERIC) * COALESCE(i.rate, 0)), 0)
                    FROM tblgoodreceived gr
                    JOIN tbltransgoodreceived tr ON gr.dc_no = tr.dc_no AND gr.""TenantId"" = tr.""TenantId""
                    LEFT JOIN tblitems i ON tr.itemid = i.itemid
                    WHERE gr.""TenantId"" = @tid AND gr.recdate::date = @date";
                using (var cmd = new NpgsqlCommand(receivedSql, conn))
                {
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Summary.ReceivedQty = reader.GetDecimal(0);
                        Summary.ReceivedAmt = reader.GetDecimal(1);
                    }
                }

                // 4. Stock Returns (Item units)
                /*
                string returnSql = @"
                    SELECT COALESCE(SUM(tr.amount), 0), COALESCE(SUM(tr.quantity), 0)
                    FROM tblstockreturn sr
                    JOIN tbltransstockreturn tr ON sr.retno = tr.retno AND sr.""TenantId"" = tr.istransfer::text::uuid -- Hacky join if TenantId missing? No, join on retno
                    WHERE sr.""TenantId"" = @tid AND sr.retdate::date = @date AND sr.cancelstatus != 'Deleted'";
                */
                
                // Correction: Join on Company/Tenant as well if possible.
                string returnSqlFixed = @"
                    SELECT COALESCE(SUM(tr.amount), 0), COALESCE(SUM(tr.quantity), 0)
                    FROM tblstockreturn sr
                    JOIN tbltransstockreturn tr ON sr.retno = tr.retno
                    WHERE sr.""TenantId"" = @tid AND sr.retdate::date = @date";

                using (var cmd = new NpgsqlCommand(returnSqlFixed, conn))
                {
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Summary.StockReturnAmt = reader.GetDecimal(0);
                        Summary.StockReturnQty = reader.GetDecimal(1); 
                    }
                }

                // 5. Orders Summary & Pending Unpaid Orders List
                PendingOrders.Clear();
                string pendingOrdersSql = @"
                    SELECT 
                        orderid, 
                        COALESCE(bookno, CAST(orderid AS text)) as bookno,
                        COALESCE(ordercustomername, 'N/A') as ordercustomername, 
                        COALESCE(ordermobileno, '') as ordermobileno, 
                        orderdate, 
                        deliverydate,
                        COALESCE(total, 0) as total, 
                        COALESCE(advance, 0) as advance, 
                        COALESCE(balance, 0) as balance, 
                        COALESCE(status, 'Pending') as status
                    FROM public.tblorder
                    WHERE ""TenantId"" = @tid 
                      AND deliverydate::date = @date
                      AND LOWER(COALESCE(status, '')) NOT IN ('paid', 'cancelled', 'deleted')
                      AND COALESCE(balance, 0) > 0
                    ORDER BY deliverydate ASC, orderid ASC";

                using (var cmdPending = new NpgsqlCommand(pendingOrdersSql, conn))
                {
                    cmdPending.Parameters.AddWithValue("tid", tenantId);
                    cmdPending.Parameters.AddWithValue("date", BusinessDate);
                    using var readerPending = await cmdPending.ExecuteReaderAsync();
                    while (await readerPending.ReadAsync())
                    {
                        PendingOrders.Add(new PendingOrderInfo
                        {
                            OrderId = readerPending.GetInt32(0),
                            BookNo = readerPending.GetString(1),
                            CustomerName = readerPending.GetString(2),
                            MobileNo = readerPending.GetString(3),
                            OrderDate = readerPending.GetDateTime(4),
                            DeliveryDate = readerPending.IsDBNull(5) ? (DateTime?)null : readerPending.GetDateTime(5),
                            TotalAmount = readerPending.GetDecimal(6),
                            AdvancePaid = readerPending.GetDecimal(7),
                            BalanceAmount = readerPending.GetDecimal(8),
                            Status = readerPending.GetString(9)
                        });
                    }
                }

                // Record Audit Log if attender opened Final Settlement page with unpaid orders (once per settlement date per branch)
                if (PendingOrders.Count > 0)
                {
                    try
                    {
                        using var auditTableCmd = new NpgsqlCommand(@"
                            CREATE TABLE IF NOT EXISTS public.tblfinalsettlement_audit (
                                auditid SERIAL PRIMARY KEY,
                                settlementdate DATE NOT NULL,
                                attempted_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                                attempted_by VARCHAR(100),
                                tenantid UUID NOT NULL,
                                companyid UUID NOT NULL,
                                unpaid_count INT,
                                unpaid_total_balance NUMERIC(18,2),
                                orders_snapshot JSONB
                            );
                            DO $$ 
                            BEGIN 
                                IF NOT EXISTS (
                                    SELECT 1 FROM pg_constraint WHERE conname = 'uq_settlement_audit_date_tenant'
                                ) THEN
                                    ALTER TABLE public.tblfinalsettlement_audit ADD CONSTRAINT uq_settlement_audit_date_tenant UNIQUE (settlementdate, tenantid);
                                END IF;
                            EXCEPTION WHEN OTHERS THEN END $$;", conn);
                        await auditTableCmd.ExecuteNonQueryAsync();

                        var ordersList = PendingOrders.Select(p => new
                        {
                            orderNo = string.IsNullOrEmpty(p.BookNo) ? p.OrderId.ToString() : p.BookNo,
                            totalAmount = p.TotalAmount,
                            balanceToBePaid = p.BalanceAmount
                        }).ToList();

                        var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
                        var username = User?.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value 
                                     ?? User?.FindFirst("UserName")?.Value 
                                     ?? User?.Identity?.Name 
                                     ?? "Attender";

                        using var insertAuditCmd = new NpgsqlCommand(@"
                            INSERT INTO public.tblfinalsettlement_audit 
                            (settlementdate, attempted_at, attempted_by, tenantid, companyid, unpaid_count, unpaid_total_balance, orders_snapshot)
                            VALUES (@sdate, CURRENT_TIMESTAMP, @by, @tid, @cid, @ucount, @ubalance, @snapshot::jsonb)
                            ON CONFLICT (settlementdate, tenantid) DO NOTHING;", conn);

                        insertAuditCmd.Parameters.AddWithValue("sdate", BusinessDate);
                        insertAuditCmd.Parameters.AddWithValue("by", username);
                        insertAuditCmd.Parameters.AddWithValue("tid", tenantId);
                        insertAuditCmd.Parameters.AddWithValue("cid", companyId);
                        insertAuditCmd.Parameters.AddWithValue("ucount", PendingOrders.Count);
                        insertAuditCmd.Parameters.AddWithValue("ubalance", PendingOrders.Sum(p => p.BalanceAmount));
                        insertAuditCmd.Parameters.AddWithValue("snapshot", JsonConvert.SerializeObject(ordersList));

                        await insertAuditCmd.ExecuteNonQueryAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error recording settlement audit log");
                    }
                }

                string orderSql = @"
                    SELECT 
                        COUNT(*),
                        COUNT(*) FILTER (WHERE LOWER(COALESCE(status, '')) NOT IN ('paid', 'cancelled', 'deleted') AND COALESCE(balance, 0) > 0),
                        COUNT(*) FILTER (WHERE LOWER(COALESCE(status, '')) = 'paid' OR COALESCE(balance, 0) <= 0),
                        COALESCE(SUM(total) FILTER (WHERE LOWER(COALESCE(status, '')) = 'paid' OR COALESCE(balance, 0) <= 0), 0)
                    FROM tblorder 
                    WHERE ""TenantId"" = @tid AND orderdate::date = @date AND status != 'Deleted'";
                using (var cmd = new NpgsqlCommand(orderSql, conn))
                {
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Summary.TotalOrders = reader.GetInt32(0);
                        Summary.PendingOrderQty = reader.GetInt32(1); 
                        Summary.DeliveredOrdersCount = reader.GetInt32(2);
                        Summary.DeliveredOrdersAmt = reader.GetDecimal(3);
                    }
                }
            }
        }

        public async Task<IActionResult> OnPostSubmitAsync([FromBody] SettlementSubmission submission)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            bool isAdmin = role == "Admin";
            string queryBranchIdStr = Request.Query["BranchId"];
            if (isAdmin && !string.IsNullOrEmpty(queryBranchIdStr) && Guid.TryParse(queryBranchIdStr, out var queryBranchId))
            {
                tenantId = queryBranchId;
            }
            var companyId = _tenantAccessor.Current?.CompanyId;
            if (tenantId == null) return new JsonResult(new { success = false, message = "Session expired" });

            // RBAC: Check for add/edit access
            if (!await _permissionService.CanAddAsync(User, "/FinalSettlement_Sales"))
            {
                return new JsonResult(new { success = false, message = "Access denied for saving settlements." });
            }

            // Check if day close time has passed
            if (await IsBeforeCloseTime(tenantId.Value, submission.Date))
            {
                return new JsonResult(new { success = false, message = "Cannot submit final settlement before the configured day close time." });
            }

            // Check for pending unpaid orders
            await LoadSettlementData(tenantId.Value);
            if (HasPendingOrders)
            {
                return new JsonResult(new { success = false, message = $"Cannot submit final settlement: There are {PendingOrders.Count} unpaid pending order(s) for this date. All pending orders must be settled or paid before saving." });
            }

            if (submission.PhysicalCash <= 0 || submission.ClosingCash <= 0 || submission.CashToOffice <= 0)
            {
                return new JsonResult(new { success = false, message = "Validation Error: All 3 denomination sections (Available Cash, Closing Cash, and Cash to Office) must have entries greater than 0." });
            }

            try
            {
                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();
                    
                    decimal pettyCash = 0;
                    using (var cmdPetty = new NpgsqlCommand(@"SELECT COALESCE(pettycash_amount, 0) FROM tblbranchsetting WHERE tenantid = @tid", conn))
                    {
                        cmdPetty.Parameters.AddWithValue("tid", tenantId.Value);
                        var res = await cmdPetty.ExecuteScalarAsync();
                        if (res != null && res != DBNull.Value)
                        {
                            pettyCash = Convert.ToDecimal(res);
                        }
                    }

                    if (pettyCash > 0)
                    {
                        decimal minAllowed = pettyCash - 500;
                        decimal maxAllowed = pettyCash + 500;
                        if (submission.ClosingCash < minAllowed || submission.ClosingCash > maxAllowed)
                        {
                            return new JsonResult(new { success = false, message = $"Validation Error: Total Closing Cash must be within ±₹500 of the branch's configured Petty Cash amount (₹{pettyCash:N2}). Allowed range: ₹{minAllowed:N2} to ₹{maxAllowed:N2}." });
                        }
                    }
                    
                    // Re-calculate results to ensure accuracy
                    await LoadSettlementData(tenantId.Value);
                    
                    decimal totalCollection = submission.CashToOffice + submission.ClosingCash + Summary.RegularSalesCard + Summary.OrderFormCard + Summary.RegularSalesUpi + Summary.OrderFormUpi + Summary.TotalExpense + Summary.OnlineSales + Summary.SwiggySales + Summary.ZomatoSales;
                    decimal netCollection = totalCollection - Summary.OpeningCash;
                    decimal storeSales = Summary.RegularSalesCash + Summary.RegularSalesCard + Summary.RegularSalesUpi + Summary.OrderFormCash + Summary.OrderFormCard + Summary.OrderFormUpi + Summary.OnlineSales + Summary.SwiggySales + Summary.ZomatoSales;
                    decimal variance = netCollection - storeSales;

                    try {
                        using var altCmd = new NpgsqlCommand("ALTER TABLE public.tblfinalsettlement ADD COLUMN IF NOT EXISTS opening_cash numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS closing_cash numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS cash_to_office numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS card_collection numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS upi_collection numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS expenses_total numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS is_finalized boolean DEFAULT true, ADD COLUMN IF NOT EXISTS denominations_office JSONB, ADD COLUMN IF NOT EXISTS denominations_closing JSONB;", conn);
                        await altCmd.ExecuteNonQueryAsync();
                    } catch {}

                    string insertSql = @"
                        INSERT INTO public.tblfinalsettlement 
                        (settlementdate, onlinetotal, poscash_expected, orderformcash_expected, physicalcash_actual, variance, denominations, ""CompanyId"", ""TenantId"", createdby, comments,
                         opening_cash, closing_cash, cash_to_office, card_collection, upi_collection, expenses_total, is_finalized, denominations_office, denominations_closing)
                        VALUES (@date, @online, @pos, @of, @phys, @var, @denoms::jsonb, @cid, @tid, @user, @comments,
                                @op_cash, @cl_cash, @cto, @card, @upi, @exp, true, @denoms_office::jsonb, @denoms_closing::jsonb)
                        ON CONFLICT (settlementdate, ""TenantId"") DO UPDATE SET
                        onlinetotal = EXCLUDED.onlinetotal,
                        poscash_expected = EXCLUDED.poscash_expected,
                        orderformcash_expected = EXCLUDED.orderformcash_expected,
                        physicalcash_actual = EXCLUDED.physicalcash_actual,
                        variance = EXCLUDED.variance,
                        denominations = EXCLUDED.denominations,
                        denominations_office = EXCLUDED.denominations_office,
                        denominations_closing = EXCLUDED.denominations_closing,
                        comments = EXCLUDED.comments,
                        opening_cash = EXCLUDED.opening_cash,
                        closing_cash = EXCLUDED.closing_cash,
                        cash_to_office = EXCLUDED.cash_to_office,
                        card_collection = EXCLUDED.card_collection,
                        upi_collection = EXCLUDED.upi_collection,
                        expenses_total = EXCLUDED.expenses_total,
                        is_finalized = true,
                        createdat = CURRENT_TIMESTAMP;";

                    using (var cmd = new NpgsqlCommand(insertSql, conn))
                    {
                        cmd.Parameters.AddWithValue("date", submission.Date);
                        cmd.Parameters.AddWithValue("online", Summary.RegularSalesCard + Summary.RegularSalesUpi + Summary.OrderFormCard + Summary.OrderFormUpi);
                        cmd.Parameters.AddWithValue("pos", Summary.RegularSalesCash);
                        cmd.Parameters.AddWithValue("of", Summary.OrderFormCash);
                        cmd.Parameters.AddWithValue("phys", submission.PhysicalCash);
                        cmd.Parameters.AddWithValue("var", variance);
                        cmd.Parameters.AddWithValue("denoms", JsonConvert.SerializeObject(submission.Denominations));
                        cmd.Parameters.AddWithValue("denoms_office", JsonConvert.SerializeObject(submission.DenominationsOffice));
                        cmd.Parameters.AddWithValue("denoms_closing", JsonConvert.SerializeObject(submission.DenominationsClosing));
                        cmd.Parameters.AddWithValue("cid", companyId ?? Guid.Empty);
                        cmd.Parameters.AddWithValue("tid", tenantId.Value);
                        cmd.Parameters.AddWithValue("user", User.FindFirst("UserName")?.Value ?? "System");
                        cmd.Parameters.AddWithValue("comments", submission.Comments ?? (object)DBNull.Value);
                        
                        cmd.Parameters.AddWithValue("op_cash", Summary.OpeningCash);
                        cmd.Parameters.AddWithValue("cl_cash", submission.ClosingCash);
                        cmd.Parameters.AddWithValue("cto", submission.CashToOffice);
                        cmd.Parameters.AddWithValue("card", Summary.RegularSalesCard + Summary.OrderFormCard);
                        cmd.Parameters.AddWithValue("upi", Summary.RegularSalesUpi + Summary.OrderFormUpi);
                        cmd.Parameters.AddWithValue("exp", Summary.TotalExpense);

                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                // Phase 1: Send Denominations + Expenses Email
                try
                {
                    string branchName = User.FindFirst("BranchName")?.Value ?? "Store";
                    string subject = $"Daily Report({submission.Date:dd-MM-yyyy}) - Store: {branchName}";
                    var expenses = await FetchExpensesAsync(tenantId.Value, submission.Date);
                    var deductions = await FetchSalesDeductionsAsync(tenantId.Value, submission.Date);
                    string emailBody = GenerateSettlementEmailHtml(submission, branchName, expenses, deductions, Summary);
                    await _emailService.SendEmailAsync("prabhu@bigdbiz.in", subject, emailBody);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error sending settlement email");
                }

                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving settlement");
                return new JsonResult(new { success = false, message = "Database error: " + ex.Message });
            }
        }

        public async Task<IActionResult> OnPostSaveDenominationsAsync([FromBody] SettlementSubmission submission)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            bool isAdmin = role == "Admin";
            string queryBranchIdStr = Request.Query["BranchId"];
            if (isAdmin && !string.IsNullOrEmpty(queryBranchIdStr) && Guid.TryParse(queryBranchIdStr, out var queryBranchId))
            {
                tenantId = queryBranchId;
            }
            var companyId = _tenantAccessor.Current?.CompanyId;
            if (tenantId == null) return new JsonResult(new { success = false, message = "Session expired" });

            if (submission.PhysicalCash <= 0 || submission.ClosingCash <= 0 || submission.CashToOffice <= 0)
            {
                return new JsonResult(new { success = false, message = "Validation Error: All 3 denomination sections (Available Cash, Closing Cash, and Cash to Office) must have entries greater than 0." });
            }

            // Check for pending unpaid orders
            await LoadSettlementData(tenantId.Value);
            if (HasPendingOrders)
            {
                return new JsonResult(new { success = false, message = $"Cannot save denominations: There are {PendingOrders.Count} unpaid pending order(s) for this date. All pending orders must be settled or paid before saving." });
            }

            try
            {
                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();
                    
                    decimal pettyCash = 0;
                    using (var cmdPetty = new NpgsqlCommand(@"SELECT COALESCE(pettycash_amount, 0) FROM tblbranchsetting WHERE tenantid = @tid", conn))
                    {
                        cmdPetty.Parameters.AddWithValue("tid", tenantId.Value);
                        var res = await cmdPetty.ExecuteScalarAsync();
                        if (res != null && res != DBNull.Value)
                        {
                            pettyCash = Convert.ToDecimal(res);
                        }
                    }

                    if (pettyCash > 0)
                    {
                        decimal minAllowed = pettyCash - 500;
                        decimal maxAllowed = pettyCash + 500;
                        if (submission.ClosingCash < minAllowed || submission.ClosingCash > maxAllowed)
                        {
                            return new JsonResult(new { success = false, message = $"Validation Error: Total Closing Cash must be within ±₹500 of the branch's configured Petty Cash amount (₹{pettyCash:N2}). Allowed range: ₹{minAllowed:N2} to ₹{maxAllowed:N2}." });
                        }
                    }
                    
                    try {
                        using var altCmd = new NpgsqlCommand("ALTER TABLE public.tblfinalsettlement ADD COLUMN IF NOT EXISTS opening_cash numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS closing_cash numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS cash_to_office numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS card_collection numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS upi_collection numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS expenses_total numeric(18,2) DEFAULT 0, ADD COLUMN IF NOT EXISTS is_finalized boolean DEFAULT true, ADD COLUMN IF NOT EXISTS denominations_office JSONB, ADD COLUMN IF NOT EXISTS denominations_closing JSONB;", conn);
                        await altCmd.ExecuteNonQueryAsync();
                    } catch {}

                    string insertSql = @"
                        INSERT INTO public.tblfinalsettlement 
                        (settlementdate, physicalcash_actual, denominations, ""CompanyId"", ""TenantId"", createdby, is_finalized, denominations_office, denominations_closing, closing_cash, cash_to_office)
                        VALUES (@date, @phys, @denoms::jsonb, @cid, @tid, @user, false, @denoms_office::jsonb, @denoms_closing::jsonb, @cl_cash, @cto)
                        ON CONFLICT (settlementdate, ""TenantId"") DO UPDATE SET
                        physicalcash_actual = EXCLUDED.physicalcash_actual,
                        denominations = EXCLUDED.denominations,
                        denominations_office = EXCLUDED.denominations_office,
                        denominations_closing = EXCLUDED.denominations_closing,
                        closing_cash = EXCLUDED.closing_cash,
                        cash_to_office = EXCLUDED.cash_to_office,
                        is_finalized = false;";

                    using (var cmd = new NpgsqlCommand(insertSql, conn))
                    {
                        cmd.Parameters.AddWithValue("date", submission.Date);
                        cmd.Parameters.AddWithValue("phys", submission.PhysicalCash);
                        cmd.Parameters.AddWithValue("denoms", JsonConvert.SerializeObject(submission.Denominations));
                        cmd.Parameters.AddWithValue("denoms_office", JsonConvert.SerializeObject(submission.DenominationsOffice));
                        cmd.Parameters.AddWithValue("denoms_closing", JsonConvert.SerializeObject(submission.DenominationsClosing));
                        cmd.Parameters.AddWithValue("cl_cash", submission.ClosingCash);
                        cmd.Parameters.AddWithValue("cto", submission.CashToOffice);
                        cmd.Parameters.AddWithValue("cid", companyId ?? Guid.Empty);
                        cmd.Parameters.AddWithValue("tid", tenantId.Value);
                        cmd.Parameters.AddWithValue("user", User.Identity?.Name ?? "system");
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving denominations");
                return new JsonResult(new { success = false, message = "Database error: " + ex.Message });
            }
        }

        public class PendingOrderInfo
        {
            public int OrderId { get; set; }
            public string BookNo { get; set; }
            public string CustomerName { get; set; }
            public string MobileNo { get; set; }
            public DateTime OrderDate { get; set; }
            public DateTime? DeliveryDate { get; set; }
            public decimal TotalAmount { get; set; }
            public decimal AdvancePaid { get; set; }
            public decimal BalanceAmount { get; set; }
            public string Status { get; set; }
        }

        public class SettlementSummary
        {
            public decimal RegularSalesCash { get; set; }
            public decimal RegularSalesCard { get; set; }
            public decimal RegularSalesUpi { get; set; }
            public decimal OrderFormCash { get; set; }
            public decimal OrderFormCard { get; set; }
            public decimal OrderFormUpi { get; set; }
            
            // New Metrics
            public decimal TotalExpense { get; set; }
            public decimal OpeningCash { get; set; }
            public decimal PettyCash { get; set; }
            public decimal OnlineSales { get; set; }
            public decimal SwiggySales { get; set; }
            public decimal ZomatoSales { get; set; }
            public decimal StaffCredit { get; set; }
            
            // Old Metrics for display
            public decimal StockRequestQty { get; set; }
            public decimal StockRequestAmt { get; set; }
            public decimal ReceivedQty { get; set; }
            public decimal ReceivedAmt { get; set; }
            public decimal StockReturnQty { get; set; }
            public decimal StockReturnAmt { get; set; }
            public int TotalOrders { get; set; }
            public decimal PendingOrderQty { get; set; }
            public int DeliveredOrdersCount { get; set; }
            public decimal DeliveredOrdersAmt { get; set; }
        }

        public class DenominationRow
        {
            public int Value { get; set; }
            public int Count { get; set; }
        }

        public class SettlementSubmission
        {
            public DateTime Date { get; set; }
            public decimal PhysicalCash { get; set; }
            public decimal CashToOffice { get; set; }
            public decimal ClosingCash { get; set; }
            public List<DenominationRow> Denominations { get; set; }
            public List<DenominationRow> DenominationsOffice { get; set; }
            public List<DenominationRow> DenominationsClosing { get; set; }
            public string Comments { get; set; }
        }

        private async Task<List<(string Name, decimal Amount)>> FetchExpensesAsync(Guid tenantId, DateTime date)
        {
            var list = new List<(string Name, decimal Amount)>();
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();
                const string sql = @"SELECT expense, amount FROM public.tblexpenses WHERE ""TenantId"" = @tid AND date::date = @date ORDER BY expense";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("tid", tenantId);
                cmd.Parameters.AddWithValue("date", date.Date);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    list.Add((reader.GetString(0), reader.GetDecimal(1)));
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching expenses for email"); }
            return list;
        }

        private async Task<List<(string Name, decimal Amount)>> FetchSalesDeductionsAsync(Guid tenantId, DateTime date)
        {
            var list = new List<(string Name, decimal Amount)>();
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();
                const string sql = @"
                    SELECT r.reason, COALESCE(SUM(s.total), 0)
                    FROM public.tblstockreturn s
                    JOIN public.tblreturnreason r ON s.reasonid = r.reasonid
                    WHERE s.""TenantId"" = @tid AND s.retdate::date = @date
                    GROUP BY r.reason
                    ORDER BY r.reason";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("tid", tenantId);
                cmd.Parameters.AddWithValue("date", date.Date);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    list.Add((reader.GetString(0), reader.GetDecimal(1)));
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching sales deductions for email"); }
            return list;
        }

        private string GenerateSettlementEmailHtml(SettlementSubmission submission, string branchName,
            List<(string Name, decimal Amount)> expenses, List<(string Name, decimal Amount)> deductions, SettlementSummary summary)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($@"<div style='font-family: Arial, sans-serif; max-width: 900px;'>
<h2 style='color: #333; margin-bottom: 4px;'>Fwd: Daily Report({submission.Date:dd-MM-yyyy}) - Store: {branchName}</h2>
<hr style='border: 2px solid #3498db; margin-bottom: 16px;'>
<table style='width:100%; border-collapse:collapse;'><tr style='vertical-align:top;'>");

            decimal expTotal = expenses.Sum(e => e.Amount);
            decimal dedTotal = deductions.Sum(d => d.Amount);
            decimal storeSales = summary.RegularSalesCash + summary.RegularSalesCard + summary.RegularSalesUpi + summary.OrderFormCash + summary.OrderFormCard + summary.OrderFormUpi + summary.OnlineSales + summary.SwiggySales + summary.ZomatoSales + summary.StaffCredit;
            decimal totalCollection = submission.CashToOffice + submission.ClosingCash + summary.RegularSalesCard + summary.OrderFormCard + summary.RegularSalesUpi + summary.OrderFormUpi + summary.OnlineSales + summary.SwiggySales + summary.ZomatoSales + expTotal + summary.StaffCredit;
            decimal netCollection = totalCollection - summary.OpeningCash;
            decimal variance = netCollection - storeSales;

            // --- EXPENSES TABLE ---
            sb.Append(@"<td style='padding-right:16px;'>
<table style='border: 2px solid #e74c3c; border-collapse: collapse; min-width: 240px;'>
  <thead><tr style='background-color:#48c9b0; color:white;'>
    <th colspan='2' style='padding:8px; border:1px solid #e74c3c;'>Expenses Table</th>
  </tr></thead><tbody>");
            foreach (var (name, amt) in expenses)
            {
                sb.Append($"<tr><td style='padding:6px; border:1px solid #e74c3c;'>{name}</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{amt:N2}</td></tr>");
            }
            sb.Append($@"</tbody><tfoot>
  <tr style='background-color:#e74c3c; color:white; font-weight:bold;'>
    <td style='padding:8px; border:1px solid #e74c3c;'>Total</td>
    <td style='padding:8px; border:1px solid #e74c3c; text-align:right;'>{expTotal:N2}</td>
  </tr></tfoot></table></td>");

            // --- SALES FLOW TABLE (3-STEP RECONCILIATION) ---
            sb.Append($@"<td style='padding-right:16px;'>
<table style='border: 2px solid #e74c3c; border-collapse: collapse; min-width: 280px;'>
  <thead><tr style='background-color:#48c9b0; color:white;'>
    <th colspan='2' style='padding:8px; border:1px solid #e74c3c;'>3-Step Reconciliation</th>
  </tr></thead><tbody>
    <tr><td colspan='2' style='padding:6px; border:1px solid #e74c3c; background:#e8f4f8; font-weight:bold;'>Step A: Net Collection</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Cash to Office</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{submission.CashToOffice:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>(+) Closing Cash</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{submission.ClosingCash:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Card (POS + Orders)</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{(summary.RegularSalesCard + summary.OrderFormCard):N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>UPI (POS + Orders)</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{(summary.RegularSalesUpi + summary.OrderFormUpi):N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Online Payment</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{(summary.OnlineSales + summary.SwiggySales + summary.ZomatoSales):N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Staff Credit</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.StaffCredit:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Expenses</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{expTotal:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>(-) Opening Cash</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.OpeningCash:N2}</td></tr>
    <tr style='background-color:#3498db; color:white; font-weight:bold;'><td style='padding:6px; border:1px solid #e74c3c;'>Net Collection</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{netCollection:N2}</td></tr>

    <tr><td colspan='2' style='padding:6px; border:1px solid #e74c3c; background:#fcf8e3; font-weight:bold;'>Step B: Store Sales</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Customer Cash</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.RegularSalesCash:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Customer Card</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.RegularSalesCard:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Customer UPI</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.RegularSalesUpi:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Orderform Cash</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.OrderFormCash:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Orderform Card</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.OrderFormCard:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Orderform UPI</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.OrderFormUpi:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Website / App</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.OnlineSales:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Staff Credit</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.StaffCredit:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Swiggy</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.SwiggySales:N2}</td></tr>
    <tr><td style='padding:6px; border:1px solid #e74c3c;'>Zomato</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{summary.ZomatoSales:N2}</td></tr>
    <tr style='background-color:#f1c40f; color:white; font-weight:bold;'><td style='padding:6px; border:1px solid #e74c3c;'>Total Store Sales</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{storeSales:N2}</td></tr>

    <tr><td colspan='2' style='padding:6px; border:1px solid #e74c3c; background:#f9f2f4; font-weight:bold;'>Step C: Reconciliation</td></tr>
    <tr style='background-color:{(variance == 0 ? "#2ecc71" : "#e74c3c")}; color:white; font-weight:bold;'><td style='padding:6px; border:1px solid #e74c3c;'>Variance</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{variance:N2}</td></tr>
  </tbody></table>
  
  <br>
  
<table style='border: 2px solid #e74c3c; border-collapse: collapse; min-width: 240px;'>
  <thead><tr style='background-color:#48c9b0; color:white;'>
    <th colspan='2' style='padding:8px; border:1px solid #e74c3c;'>Sales Deduction Table</th>
  </tr></thead><tbody>");
            foreach (var (name, amt) in deductions)
            {
                sb.Append($"<tr><td style='padding:6px; border:1px solid #e74c3c;'>{name}</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{amt:N2}</td></tr>");
            }
            sb.Append($@"</tbody><tfoot>
  <tr style='background-color:#e74c3c; color:white; font-weight:bold;'>
    <td style='padding:8px; border:1px solid #e74c3c;'>Total</td>
    <td style='padding:8px; border:1px solid #e74c3c; text-align:right;'>{dedTotal:N2}</td>
  </tr></tfoot></table>
</td>");

            string BuildDenomTableHtml(string title, List<DenominationRow> denoms, decimal total)
            {
                var dsb = new System.Text.StringBuilder();
                dsb.Append($@"<table style='border: 2px solid #e74c3c; border-collapse: collapse; min-width: 200px;'>
  <thead><tr style='background-color:#48c9b0; color:white;'>
    <th colspan='3' style='padding:8px; border:1px solid #e74c3c;'>{title}</th>
  </tr></thead><tbody>");
                if (denoms != null)
                {
                    foreach (var d in denoms)
                    {
                        dsb.Append($"<tr><td style='padding:6px; border:1px solid #e74c3c;'>₹ {d.Value}</td><td style='padding:6px; border:1px solid #e74c3c; text-align:center;'>{d.Count}</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{(d.Value * d.Count):N0}</td></tr>");
                    }
                }
                dsb.Append($@"</tbody><tfoot>
  <tr style='background-color:#fce4ec; font-weight:bold;'>
    <td style='padding:8px; border:1px solid #e74c3c;'>Total</td><td style='padding:8px; border:1px solid #e74c3c;'></td>
    <td style='padding:8px; border:1px solid #e74c3c; text-align:right; background-color:#e74c3c; color:white;'>{total:N0}</td>
  </tr></tfoot></table>");
                return dsb.ToString();
            }

            // --- DENOMINATION TABLES ---
            sb.Append("<td><table style='width:100%; border-collapse:collapse;'><tr style='vertical-align:top;'>");
            
            sb.Append("<td style='padding-right:10px;'>");
            sb.Append(BuildDenomTableHtml("Total Available Cash", submission.Denominations, submission.PhysicalCash));
            sb.Append("</td>");

            sb.Append("<td style='padding-right:10px;'>");
            sb.Append(BuildDenomTableHtml("Closing Cash", submission.DenominationsClosing, submission.ClosingCash));
            sb.Append("</td>");

            sb.Append("<td>");
            sb.Append(BuildDenomTableHtml("Cash to Office", submission.DenominationsOffice, submission.CashToOffice));
            sb.Append("</td>");
            
            sb.Append("</tr></table></td>");

            // --- SALES DEDUCTION TABLE ---
            sb.Append(@"<td style='padding-right:16px;'>
<table style='border: 2px solid #e74c3c; border-collapse: collapse; min-width: 240px;'>
  <thead><tr style='background-color:#48c9b0; color:white;'>
    <th colspan='2' style='padding:8px; border:1px solid #e74c3c;'>Sales Deduction Table</th>
  </tr></thead><tbody>");
            foreach (var (name, amt) in deductions)
            {
                sb.Append($"<tr><td style='padding:6px; border:1px solid #e74c3c;'>{name}</td><td style='padding:6px; border:1px solid #e74c3c; text-align:right;'>{amt:N2}</td></tr>");
            }
            sb.Append($@"</tbody><tfoot>
  <tr style='background-color:#e74c3c; color:white; font-weight:bold;'>
    <td style='padding:8px; border:1px solid #e74c3c;'>Total</td>
    <td style='padding:8px; border:1px solid #e74c3c; text-align:right;'>{dedTotal:N2}</td>
  </tr></tfoot></table></td>");

            sb.Append("</tr></table></div>");
            return sb.ToString();
        }

        private async Task<string> GetDayCloseTimeStr(Guid tenantId)
        {
            string dayCloseTimeStr = null;
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                using (var cmd = new NpgsqlCommand("SELECT dayclosetimesetting FROM tblbranchsetting WHERE tenantid = @tid", conn))
                {
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    var res = await cmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value)
                    {
                        dayCloseTimeStr = res.ToString();
                    }
                }
            }
            return dayCloseTimeStr;
        }

        private async Task<bool> IsBeforeCloseTime(Guid tenantId, DateTime businessDate)
        {
            string dayCloseTimeStr = await GetDayCloseTimeStr(tenantId);
            if (!string.IsNullOrEmpty(dayCloseTimeStr) && TimeSpan.TryParse(dayCloseTimeStr, out TimeSpan closeTime))
            {
                var targetCloseDateTime = businessDate.Date.Add(closeTime);
                if (DateTime.Now < targetCloseDateTime)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
