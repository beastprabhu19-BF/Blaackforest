
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DashboardModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DashboardModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public DashboardModel(IConfiguration configuration, ILogger<DashboardModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        public void OnGet() { }

        // ─── helpers ─────────────────────────────────────────────────────────────
        private Guid GetCompanyId()
        {
            // First try ITenantAccessor (set by middleware from URL path)
            var fromAccessor = _tenantAccessor.Current?.CompanyId;
            if (fromAccessor.HasValue && fromAccessor.Value != Guid.Empty)
                return fromAccessor.Value;
            // Fallback to claim
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out var id)) return id;
            return Guid.Empty;
        }

        private Guid GetTenantId()
        {
            // First try ITenantAccessor (set by middleware from URL path)
            var fromAccessor = _tenantAccessor.Current?.Id;
            if (fromAccessor.HasValue && fromAccessor.Value != Guid.Empty)
                return fromAccessor.Value;
            // Fallback to claim
            var claim = User.FindFirst("TenantId");
            if (claim != null && Guid.TryParse(claim.Value, out var id)) return id;
            return Guid.Empty;
        }

        private static DateTime ParseDate(string? dateStr)
        {
            if (!string.IsNullOrWhiteSpace(dateStr) &&
                DateTime.TryParseExact(dateStr, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d.Date;
            return DateTime.Now.Date;
        }

        // ─── 1. KPI ──────────────────────────────────────────────────────────────
        // Schema from SalesSummary_Report:
        //   tblsales: salesid, billno, billdate, customername, cancelstatus (bool, unquoted),
        //             "TenantId", "CompanyId", ipaymode (FK), discount, tax, netamount, total
        //   tblpaymentmode: paymentid, paymentmode (text)
        //   tblorder: orderid, ordercustomername, orderno, total, status, deliverydate, orderdate, "TenantId"
        //   tblpurchaserequest: requestno, status, "CompanyId", "TenantId"
        //   tblstock: itemid, quantity (varchar!), "TenantId"
        //   tblitems: itemid, itemname, uom, "CompanyId"
        public async Task<JsonResult> OnGetKpiAsync(string? date)
        {
            var cid = GetCompanyId();
            var tid = GetTenantId();
            if (cid == Guid.Empty)
                return new JsonResult(new { success = false, message = "Auth error", cid, tid });

            var day = ParseDate(date);
            decimal todaySales = 0, cashCollected = 0, onlinePayments = 0, staffCredit = 0, complimentary = 0;
            int billsToday = 0, pendingOrders = 0, lowStockCount = 0;


            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                // Sales KPIs
                var sqlSales = @"
                    SELECT
                        COUNT(*) FILTER (WHERE s.cancelstatus = false OR s.cancelstatus IS NULL) AS bills,
                        COALESCE(SUM(s.total) FILTER (WHERE s.cancelstatus = false OR s.cancelstatus IS NULL), 0) AS total,
                        COALESCE(SUM(s.total) FILTER (
                            WHERE (s.cancelstatus = false OR s.cancelstatus IS NULL)
                              AND LOWER(COALESCE(pm.paymentmode, '')) = 'cash'
                        ), 0) AS cash,
                        COALESCE(SUM(s.total) FILTER (
                            WHERE (s.cancelstatus = false OR s.cancelstatus IS NULL)
                              AND LOWER(COALESCE(pm.paymentmode, '')) IN ('upi','card','online','credit','net banking','credit sale')
                        ), 0) AS online,
                        COALESCE(SUM(s.total) FILTER (
                            WHERE (s.cancelstatus = false OR s.cancelstatus IS NULL)
                              AND (LOWER(COALESCE(pm.paymentmode, '')) LIKE '%staff%credit%' OR LOWER(COALESCE(stm.salestype, '')) LIKE '%staff%credit%')
                        ), 0) AS staff_credit,
                        COALESCE(SUM(s.total) FILTER (
                            WHERE (s.cancelstatus = false OR s.cancelstatus IS NULL)
                              AND (LOWER(COALESCE(pm.paymentmode, '')) LIKE '%complimentary%' OR LOWER(COALESCE(stm.salestype, '')) LIKE '%complimentary%')
                        ), 0) AS complimentary
                    FROM tblsales s
                    LEFT JOIN tblpaymentmode pm ON s.ipaymode = pm.paymentid
                    LEFT JOIN tblsalestypemaster stm ON s.salestypeid = stm.salestypeid
                    WHERE s.billdate::date = @Day
                      AND s.""CompanyId"" = @Cid
                      AND s.""TenantId"" = @Tid";


                await using (var cmd = new NpgsqlCommand(sqlSales, conn))
                {
                    cmd.Parameters.AddWithValue("Day", NpgsqlDbType.Date, day);
                    cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                    cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        billsToday     = rdr.IsDBNull(0) ? 0 : Convert.ToInt32(rdr.GetValue(0));
                        todaySales     = rdr.IsDBNull(1) ? 0m : rdr.GetDecimal(1);
                        cashCollected  = rdr.IsDBNull(2) ? 0m : rdr.GetDecimal(2);
                        onlinePayments = rdr.IsDBNull(3) ? 0m : rdr.GetDecimal(3);
                        staffCredit    = rdr.IsDBNull(4) ? 0m : rdr.GetDecimal(4);
                        complimentary  = rdr.IsDBNull(5) ? 0m : rdr.GetDecimal(5);
                    }
                }


                // Pending orders (overall)
                var sqlOrders = @"
                    SELECT COUNT(*) FROM tblorder
                    WHERE ""TenantId"" = @Tid
                      AND LOWER(COALESCE(status, 'pending')) NOT IN ('delivered','cancelled','canceled','complete','completed')";
                await using (var cmd = new NpgsqlCommand(sqlOrders, conn))
                {
                    cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                    var res = await cmd.ExecuteScalarAsync();
                    pendingOrders = res == null || res == DBNull.Value ? 0 : Convert.ToInt32(res);
                }

                // Today's Orders Stats
                int ordersToday = 0;
                decimal orderValueToday = 0;
                decimal advanceReceivedToday = 0;
                var sqlTodayOrders = @"
                    SELECT 
                        COUNT(orderid),
                        COALESCE(SUM(total), 0),
                        COALESCE(SUM(advance), 0)
                    FROM tblorder
                    WHERE orderdate::date = @Day
                      AND ""CompanyId"" = @Cid
                      AND ""TenantId"" = @Tid
                      AND LOWER(COALESCE(status, '')) != 'cancelled'";

                await using (var cmd = new NpgsqlCommand(sqlTodayOrders, conn))
                {
                    cmd.Parameters.AddWithValue("Day", NpgsqlDbType.Date, day);
                    cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                    cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        ordersToday = rdr.GetInt32(0);
                        orderValueToday = rdr.GetDecimal(1);
                        advanceReceivedToday = rdr.GetDecimal(2);
                    }
                }


                // Low stock
                var sqlLow = @"
                    SELECT COUNT(*)
                    FROM tblstock s
                    JOIN tblitems i ON s.itemid = i.itemid
                    WHERE s.""TenantId"" = @Tid AND i.""CompanyId"" = @Cid
                      AND COALESCE(CAST(NULLIF(TRIM(s.quantity), '') AS NUMERIC), 0) < COALESCE(i.minqty, 0)";
                await using (var cmd = new NpgsqlCommand(sqlLow, conn))
                {
                    cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                    cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                    var res = await cmd.ExecuteScalarAsync();
                    lowStockCount = res == null || res == DBNull.Value ? 0 : Convert.ToInt32(res);
                }

                return new JsonResult(new
                {
                    success = true,
                    todaySales     = Math.Round(todaySales, 2),
                    billsToday,
                    cashCollected  = Math.Round(cashCollected, 2),
                    onlinePayments = Math.Round(onlinePayments, 2),
                    pendingOrders,
                    lowStockCount,
                    ordersToday,
                    orderValueToday = Math.Round(orderValueToday, 2),
                    advanceReceivedToday = Math.Round(advanceReceivedToday, 2),
                    staffCredit = Math.Round(staffCredit, 2),
                    complimentary = Math.Round(complimentary, 2),
                    debug = new { cid, tid }
                });


            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard KPI error");
                return new JsonResult(new { success = false, message = ex.Message, cid, tid });
            }
        }

        public async Task<JsonResult> OnGetHourlySalesAsync(string? date)
        {
            var cid = GetCompanyId();
            var tid = GetTenantId();
            if (cid == Guid.Empty) return new JsonResult(new { success = false, message = "Auth error", cid, tid });

            var day = ParseDate(date);
            var hourlyRevenue = new decimal[24];
            decimal totalDiscount = 0, totalTax = 0, avgBill = 0;
            int billCount = 0;
            decimal totalRev = 0;

            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                var sql = @"
                    SELECT
                        EXTRACT(HOUR FROM billdate)::int AS hr,
                        COALESCE(SUM(netamount), 0)  AS rev,
                        COALESCE(SUM(COALESCE(discount, 0)), 0) AS disc,
                        COALESCE(SUM(COALESCE(tax, 0)), 0) AS tax,
                        COUNT(*) AS cnt
                    FROM tblsales
                    WHERE billdate::date = @Day
                      AND ""CompanyId"" = @Cid
                      AND ""TenantId"" = @Tid
                      AND (cancelstatus = false OR cancelstatus IS NULL)
                    GROUP BY hr
                    ORDER BY hr";

                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("Day", NpgsqlDbType.Date, day);
                cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    int hr  = rdr.GetInt32(0);
                    decimal rev = rdr.GetDecimal(1);
                    if (hr >= 0 && hr < 24) hourlyRevenue[hr] = Math.Round(rev, 2);
                    totalRev      += rev;
                    totalDiscount += rdr.GetDecimal(2);
                    totalTax      += rdr.GetDecimal(3);
                    billCount     += Convert.ToInt32(rdr.GetValue(4));
                }

                avgBill = billCount > 0 ? Math.Round(totalRev / billCount, 2) : 0;
                var labels = new string[24];
                for (int i = 0; i < 24; i++) labels[i] = i.ToString("D2") + ":00";

                return new JsonResult(new
                {
                    success       = true,
                    labels,
                    revenue       = hourlyRevenue,
                    totalDiscount = Math.Round(totalDiscount, 2),
                    totalTax      = Math.Round(totalTax, 2),
                    avgBill,
                    debug = new { cid, tid }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard HourlySales error");
                return new JsonResult(new { success = false, message = ex.Message, cid, tid });
            }
        }

        public async Task<JsonResult> OnGetPendingOrdersAsync(string? date, string? salesType)
        {
            var tid = GetTenantId();
            var cid = GetCompanyId();
            var orders = new List<object>();

            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                var sql = @"
                    SELECT
                        o.orderid,
                        COALESCE(o.orderno::text, o.orderid::text)           AS orderno,
                        COALESCE(o.ordercustomername, 'Walk-in')              AS customer,
                        COALESCE(o.total, 0)                                  AS amount,
                        COALESCE(os.deliverstatus, o.status, 'Pending')       AS status,
                        COALESCE(o.deliverydate::text, '')                    AS deliverytime,
                        o.orderdate
                    FROM tblorder o
                    LEFT JOIN tblordersummary os ON o.orderid = os.orderid
                    WHERE o.""TenantId"" = @Tid
                      AND LOWER(COALESCE(os.deliverstatus, o.status, 'pending'))
                          NOT IN ('delivered','cancelled','canceled','complete','completed')
                    ORDER BY o.orderdate DESC
                    LIMIT 50";

                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    string status  = rdr.IsDBNull(4) ? "Pending" : rdr.GetString(4);
                    decimal amt    = rdr.IsDBNull(3) ? 0m : rdr.GetDecimal(3);
                    DateTime ordDt = rdr.IsDBNull(6) ? DateTime.Now : rdr.GetDateTime(6);
                    bool delayed   = (DateTime.Now - ordDt).TotalHours > 2 &&
                                     !status.Equals("Delivered", StringComparison.OrdinalIgnoreCase);
                    orders.Add(new
                    {
                        orderNo      = rdr.IsDBNull(1) ? "" : rdr.GetString(1),
                        customer     = rdr.IsDBNull(2) ? "Walk-in" : rdr.GetString(2),
                        salesType    = "Cake Order",
                        amount       = Math.Round(amt, 2),
                        status,
                        deliveryTime = rdr.IsDBNull(5) ? "" : rdr.GetString(5),
                        isDelayed    = delayed,
                        isHighValue  = amt >= 1000
                    });
                }
                return new JsonResult(new { success = true, orders, debug = new { cid, tid } });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard PendingOrders error");
                return new JsonResult(new { success = false, message = ex.Message, tid });
            }
        }

        public async Task<JsonResult> OnGetLowStockAsync()
        {
            var cid = GetCompanyId();
            var tid = GetTenantId();
            if (cid == Guid.Empty) return new JsonResult(new { success = false, message = "Auth error", cid, tid });

            var items = new List<object>();
            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                var sql = @"
                    SELECT
                        i.itemname,
                        COALESCE(CAST(NULLIF(TRIM(s.quantity), '') AS NUMERIC), 0) AS available,
                        COALESCE(u.""UomName"", i.uom, 'Nos') AS uom,
                        COALESCE(i.minqty, 0) AS buffer
                    FROM tblstock s
                    JOIN tblitems i ON s.itemid = i.itemid
                    LEFT JOIN tbluom u ON i.uom = CAST(u.""UnitId"" AS text)
                    WHERE s.""TenantId"" = @Tid
                      AND i.""CompanyId"" = @Cid
                      AND COALESCE(CAST(NULLIF(TRIM(s.quantity), '') AS NUMERIC), 0) < COALESCE(i.minqty, 0)
                    ORDER BY available ASC
                    LIMIT 30";

                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    decimal avail      = rdr.IsDBNull(1) ? 0m : rdr.GetDecimal(1);
                    decimal buffer     = rdr.IsDBNull(3) ? 0m : rdr.GetDecimal(3);
                    string statusLabel = avail <= 1 ? "Critical" : "Low";
                    items.Add(new
                    {
                        itemName  = rdr.IsDBNull(0) ? "Unknown" : rdr.GetString(0),
                        available = Math.Round(avail, 2),
                        minLevel  = buffer,
                        uom       = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                        status    = statusLabel
                    });
                }
                return new JsonResult(new { success = true, items, debug = new { cid, tid } });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard LowStock error");
                return new JsonResult(new { success = false, message = ex.Message, cid, tid });
            }
        }

        public async Task<JsonResult> OnGetStaffPerfAsync(string? date, string? source)
        {
            var cid = GetCompanyId();
            var tid = GetTenantId();
            if (cid == Guid.Empty) return new JsonResult(new { success = false, message = "Auth error", cid, tid });

            var day = ParseDate(date);
            var staff = new List<object>();
            string perfSource = (source ?? "sales").ToLower();

            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                string sql;
                if (perfSource == "orderform")
                {
                    sql = @"
                        SELECT
                            a.name AS cashier,
                            COUNT(o.orderid) AS bills,
                            COALESCE(SUM(o.total), 0) AS salesamt
                        FROM tblattender a
                        JOIN public.tblattenderbranchmapping m ON a.attid = m.""AttId""
                        LEFT JOIN tblorder o ON a.attid = o.ordertakenbyid 
                            AND o.orderdate::date = @Day
                            AND LOWER(COALESCE(o.status, '')) NOT IN ('cancelled', 'canceled')
                        WHERE m.""TenantId"" = @Tid
                        GROUP BY a.name
                        ORDER BY salesamt DESC";
                }
                else
                {
                    sql = @"
                        SELECT
                            a.name AS cashier,
                            COUNT(s.salesid) AS bills,
                            COALESCE(SUM(s.netamount), 0) AS salesamt
                        FROM tblattender a
                        JOIN public.tblattenderbranchmapping m ON a.attid = m.""AttId""
                        LEFT JOIN tblsales s ON a.attid = s.attid 
                            AND s.billdate::date = @Day
                            AND (s.cancelstatus = false OR s.cancelstatus IS NULL)
                        WHERE m.""TenantId"" = @Tid
                        GROUP BY a.name
                        ORDER BY salesamt DESC";
                }

                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("Day", NpgsqlDbType.Date, day);
                cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    staff.Add(new
                    {
                        cashier     = rdr.IsDBNull(0) ? "Unknown" : rdr.GetString(0),
                        bills       = rdr.IsDBNull(1) ? 0 : Convert.ToInt32(rdr.GetValue(1)),
                        salesAmount = rdr.IsDBNull(2) ? 0m : Math.Round(rdr.GetDecimal(2), 2)
                    });
                }
                return new JsonResult(new { success = true, staff, debug = new { cid, tid, perfSource } });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard StaffPerf error");
                return new JsonResult(new { success = false, message = ex.Message, cid, tid });
            }
        }

        public async Task<JsonResult> OnGetPaymentSplitAsync(string? date)
        {
            var cid = GetCompanyId();
            var tid = GetTenantId();
            if (cid == Guid.Empty) return new JsonResult(new { success = false, message = "Auth error", cid, tid });

            var day = ParseDate(date);
            decimal cash = 0, upi = 0, card = 0, credit = 0, total = 0;

            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                var sql = @"
                    SELECT
                        LOWER(COALESCE(pm.paymentmode, 'cash')) AS mode,
                        COALESCE(SUM(s.netamount), 0) AS amt
                    FROM tblsales s
                    LEFT JOIN tblpaymentmode pm ON s.ipaymode = pm.paymentid
                    WHERE s.billdate::date = @Day
                      AND s.""CompanyId"" = @Cid
                      AND s.""TenantId"" = @Tid
                      AND (s.cancelstatus = false OR s.cancelstatus IS NULL)
                    GROUP BY LOWER(COALESCE(pm.paymentmode, 'cash'))";

                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("Day", NpgsqlDbType.Date, day);
                cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    string mode = rdr.IsDBNull(0) ? "cash" : rdr.GetString(0);
                    decimal amt = rdr.IsDBNull(1) ? 0m : rdr.GetDecimal(1);
                    total += amt;
                    if (mode == "cash")                            cash   += amt;
                    else if (mode == "upi")                        upi    += amt;
                    else if (mode is "card" or "debit card" or "credit card") card += amt;
                    else if (mode is "credit" or "credit sale")    credit += amt;
                    else                                           cash   += amt; // fallback
                }

                decimal Pct(decimal v) => total > 0 ? Math.Round(v / total * 100, 1) : 0;
                return new JsonResult(new
                {
                    success    = true,
                    cash       = Math.Round(cash, 2),
                    upi        = Math.Round(upi, 2),
                    card       = Math.Round(card, 2),
                    credit     = Math.Round(credit, 2),
                    cashPct    = Pct(cash),
                    upiPct     = Pct(upi),
                    cardPct    = Pct(card),
                    creditPct  = Pct(credit),
                    total      = Math.Round(total, 2),
                    debug = new { cid, tid }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard PaymentSplit error");
                return new JsonResult(new { success = false, message = ex.Message, cid, tid });
            }
        }

        public async Task<JsonResult> OnGetNotificationsAsync()
        {
            var cid = GetCompanyId();
            var tid = GetTenantId();
            if (cid == Guid.Empty) return new JsonResult(new { success = false, message = "Auth error", cid, tid });

            var notes = new List<object>();
            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                // Long-waiting orders
                var sqlLong = @"
                    SELECT COUNT(*) FROM tblorder
                    WHERE ""TenantId"" = @Tid
                      AND LOWER(COALESCE(status,'pending')) = 'pending'
                      AND orderdate < NOW() - INTERVAL '2 hours'";
                await using (var cmd = new NpgsqlCommand(sqlLong, conn))
                {
                    cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                    int cnt = Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0);
                    if (cnt > 0)
                        notes.Add(new { type = "warning", icon = "fa-clock-o", message = $"{cnt} order(s) waiting more than 2 hours." });
                }

                // Pending stock requests
                var sqlStock = @"
                    SELECT COUNT(*) FROM tblpurchaserequest
                    WHERE ""CompanyId"" = @Cid AND ""TenantId"" = @Tid
                      AND LOWER(COALESCE(status,'')) = 'pending'";
                await using (var cmd = new NpgsqlCommand(sqlStock, conn))
                {
                    cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                    cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                    int cnt = Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0);
                    if (cnt > 0)
                        notes.Add(new { type = "info", icon = "fa-cube", message = $"{cnt} stock request(s) pending approval." });
                }

                // Low stock items
                var sqlLow = @"
                    SELECT COUNT(*)
                    FROM tblstock s
                    JOIN tblitems i ON s.itemid = i.itemid
                    WHERE s.""TenantId"" = @Tid
                      AND i.""CompanyId"" = @Cid
                      AND COALESCE(CAST(NULLIF(TRIM(s.quantity), '') AS NUMERIC), 0) < COALESCE(i.minqty, 0)";
                await using (var cmd = new NpgsqlCommand(sqlLow, conn))
                {
                    cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                    cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                    int cnt = Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0);
                    if (cnt > 0)
                        notes.Add(new { type = "danger", icon = "fa-exclamation-triangle", message = $"{cnt} item(s) below minimum stock level." });
                }
                return new JsonResult(new { success = true, notifications = notes, debug = new { cid, tid } });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard Notifications error");
                return new JsonResult(new { success = false, message = ex.Message, cid, tid });
            }
        }
    }
}
