using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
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
    public class Dashboard_PurchaseModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<Dashboard_PurchaseModel> _logger;

        public Dashboard_PurchaseModel(IConfiguration configuration, IPermissionService permissionService, ITenantAccessor tenantAccessor, ILogger<Dashboard_PurchaseModel> logger)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
            _tenantAccessor = tenantAccessor;
            _logger = logger;
        }

        public bool CanView { get; set; }
        public string FromDate { get; set; }
        public string ToDate { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/Dashboard_Purchase");
            if (!CanView)
            {
                // Fallback check if user has access to Purchase Store
                if (!await _permissionService.CanViewAsync(User, "/Purchase_Store"))
                {
                    return RedirectToPage("/AccessDenied");
                }
            }

            // Default dates: This Month
            var now = DateTime.Now;
            FromDate = new DateTime(now.Year, now.Month, 1).ToString("yyyy-MM-dd");
            ToDate = now.ToString("yyyy-MM-dd");

            return Page();
        }

        public async Task<JsonResult> OnGetDashboardDataAsync(string fromDate, string toDate, int? supplierId)
        {
            try
            {
                var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
                var tenantId = _tenantAccessor.Current?.Id ?? Guid.Empty;

                _logger.LogInformation($"Dashboard_Purchase: Fetching data for Company={companyId}, From={fromDate}, To={toDate}, Supplier={supplierId}");

                if (companyId == Guid.Empty)
                    return new JsonResult(new { success = false, message = "Invalid Session: CompanyId is empty" });

                // Dates
                DateTime dtFrom = DateTime.TryParse(fromDate, out var d1) ? d1 : DateTime.Now.AddDays(-30);
                DateTime dtTo = DateTime.TryParse(toDate, out var d2) ? d2.AddDays(1).AddSeconds(-1) : DateTime.Now;

                // Execute Tasks
                var kpisTask = FetchKPIs(companyId, tenantId, dtFrom, dtTo, supplierId);
                var trendTask = FetchPurchaseTrend(companyId, dtFrom, dtTo, supplierId);
                var catTask = FetchCategoryPurchase(companyId, dtFrom, dtTo, supplierId);
                var poTask = FetchPendingOrders(companyId, tenantId, supplierId);
                var stockTask = FetchLowStock(companyId, tenantId);
                var supTask = FetchSupplierPerformance(companyId, dtFrom, dtTo);
                var grnTask = FetchRecentGRNs(companyId, tenantId);

                await Task.WhenAll(kpisTask, trendTask, catTask, poTask, stockTask, supTask, grnTask);

                var data = new
                {
                    KPIs = await kpisTask,
                    Trend = await trendTask,
                    CategorySales = await catTask,
                    PendingOrderList = await poTask,
                    LowStockList = await stockTask,
                    SupplierPerformance = await supTask,
                    RecentGRNs = await grnTask
                };

                return new JsonResult(new { success = true, data });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard_Purchase: Error fetching data");
                return new JsonResult(new { success = false, message = "Server Error: " + ex.Message });
            }
        }

        private async Task<object> FetchKPIs(Guid companyId, Guid tenantId, DateTime from, DateTime to, int? supplierId)
        {
            var kpi = new
            {
                TotalPurchase = 0.0,
                InvoiceCount = 0,
                Discount = 0.0,
                PendingPO_Count = 0,
                PendingPO_Value = 0.0,
                Returns_Count = 0,
                Returns_Value = 0.0,
                Expenses = 0.0,
                ActiveSuppliers = 0,
                CreditOutstanding = 0.0
            };

            try 
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string supplierFilter = supplierId.HasValue && supplierId > 0 ? "AND \"SupplierId\" = @SupplierId" : "";
                
                // 1. Total Purchase Value
                try {
                    string sqlPurchase = $@"
                        SELECT COUNT(*), COALESCE(SUM(""Total""::numeric), 0), COALESCE(SUM(""DiscountAmount""::numeric), 0)
                        FROM ""tblkitchenpurchase_prodcntrl""
                        WHERE ""CompanyId"" = @CompanyId 
                        AND ""BillDate"" >= @From AND ""BillDate"" <= @To
                        {supplierFilter}";

                    using (var cmd = new NpgsqlCommand(sqlPurchase, con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        cmd.Parameters.AddWithValue("@From", from);
                        cmd.Parameters.AddWithValue("@To", to);
                        if (supplierId.HasValue && supplierId > 0) cmd.Parameters.AddWithValue("@SupplierId", supplierId.Value);

                        using (var rdr = await cmd.ExecuteReaderAsync())
                        {
                            if (await rdr.ReadAsync())
                            {
                                var total = Convert.ToDouble(rdr.GetValue(1));
                                var count = Convert.ToInt32(rdr.GetValue(0));
                                var disc = Convert.ToDouble(rdr.GetValue(2));
                                
                                kpi = new { TotalPurchase = total, InvoiceCount = count, Discount = disc, kpi.PendingPO_Count, kpi.PendingPO_Value, kpi.Returns_Count, kpi.Returns_Value, kpi.Expenses, kpi.ActiveSuppliers, kpi.CreditOutstanding };
                            }
                        }
                    }
                } catch(Exception ex) { _logger.LogError(ex, "KPI: Error in Total Purchase"); }

                // 2. Pending POs
                try {
                    string filterPO = supplierId.HasValue && supplierId > 0 ? "AND \"SupplierId\" = @SupplierId" : "";
                    string sqlPendingPO = $@"
                        SELECT COUNT(*), COALESCE(SUM(""Total""::numeric), 0)
                        FROM ""tblkitchenpurchaseorder""
                        WHERE ""CompanyId"" = @CompanyId 
                        AND ""Status"" = 'Pending'
                        {filterPO}";

                    using (var cmd = new NpgsqlCommand(sqlPendingPO, con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        if (supplierId.HasValue && supplierId > 0) cmd.Parameters.AddWithValue("@SupplierId", supplierId.Value);

                        using (var rdr = await cmd.ExecuteReaderAsync())
                        {
                            if (await rdr.ReadAsync())
                            {
                                var count = Convert.ToInt32(rdr.GetValue(0));
                                var val = Convert.ToDouble(rdr.GetValue(1));
                                kpi = new { kpi.TotalPurchase, kpi.InvoiceCount, kpi.Discount, PendingPO_Count = count, PendingPO_Value = val, kpi.Returns_Count, kpi.Returns_Value, kpi.Expenses, kpi.ActiveSuppliers, kpi.CreditOutstanding };
                            }
                        }
                    }
                } catch(Exception ex) { _logger.LogError(ex, "KPI: Error in Pending PO"); }

                // 3. Returns
                try {
                    string sqlReturns = $@"
                        SELECT COUNT(*), COALESCE(SUM(total::numeric), 0)
                        FROM ""tblstockreturn""
                        WHERE ""CompanyId"" = @CompanyId 
                        AND retdate >= @From AND retdate <= @To";

                    using (var cmd = new NpgsqlCommand(sqlReturns, con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        cmd.Parameters.AddWithValue("@From", from);
                        cmd.Parameters.AddWithValue("@To", to);
                        using (var rdr = await cmd.ExecuteReaderAsync())
                        {
                            if (await rdr.ReadAsync())
                            {
                                 var count = Convert.ToInt32(rdr.GetValue(0));
                                 var val = Convert.ToDouble(rdr.GetValue(1));
                                 kpi = new { kpi.TotalPurchase, kpi.InvoiceCount, kpi.Discount, kpi.PendingPO_Count, kpi.PendingPO_Value, Returns_Count = count, Returns_Value = val, kpi.Expenses, kpi.ActiveSuppliers, kpi.CreditOutstanding };
                            }
                        }
                    }
                } catch(Exception ex) { _logger.LogError(ex, "KPI: Error in Returns"); }

                // 4. Credit Outstanding
                try {
                    string sqlCredit = $@"
                        SELECT COALESCE(SUM(""Total""::numeric - COALESCE(""PaidAmount""::numeric, 0)), 0)
                        FROM ""tblkitchenpurchase_prodcntrl""
                        WHERE ""CompanyId"" = @CompanyId
                          AND (COALESCE(""Total""::numeric, 0) - COALESCE(""PaidAmount""::numeric, 0)) > 0
                          AND ""Paymode"" = (SELECT paymentid FROM ""tblpaymentmode"" WHERE paymentmode='Credit' AND ""CompanyId""=@CompanyId LIMIT 1)
                          {supplierFilter}";

                    using (var cmd = new NpgsqlCommand(sqlCredit, con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        if (supplierId.HasValue && supplierId > 0) cmd.Parameters.AddWithValue("@SupplierId", supplierId.Value);

                        var res = await cmd.ExecuteScalarAsync();
                        if (res != null && res != DBNull.Value)
                        {
                            var val = Convert.ToDouble(res);
                            kpi = new { kpi.TotalPurchase, kpi.InvoiceCount, kpi.Discount, kpi.PendingPO_Count, kpi.PendingPO_Value, kpi.Returns_Count, kpi.Returns_Value, kpi.Expenses, kpi.ActiveSuppliers, CreditOutstanding = val };
                        }
                    }
                } catch(Exception ex) { _logger.LogError(ex, "KPI: Error in Credit Outstanding"); }
            } 
            catch(Exception ex) 
            {
               _logger.LogError(ex, "Dashboard_Purchase: Fatal Error calculating KPIs");
            }
            return kpi;
        }

        private async Task<object> FetchPurchaseTrend(Guid companyId, DateTime from, DateTime to, int? supplierId)
        {
            var labels = new List<string>();
            var values = new List<double>();
            
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string filters = "WHERE \"CompanyId\" = @CompanyId AND \"BillDate\" >= @From AND \"BillDate\" <= @To";
                if (supplierId.HasValue && supplierId > 0) filters += " AND \"SupplierId\" = @SupplierId";

                string sql = $@"
                    SELECT to_char(""BillDate"", 'YYYY-MM-DD') as DateStr, SUM(""Total""::numeric) as Total
                    FROM ""tblkitchenpurchase_prodcntrl""
                    {filters}
                    GROUP BY DateStr
                    ORDER BY DateStr";

                using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@From", from);
                    cmd.Parameters.AddWithValue("@To", to);
                    if (supplierId.HasValue && supplierId > 0) cmd.Parameters.AddWithValue("@SupplierId", supplierId.Value);

                    using (var rdr = await cmd.ExecuteReaderAsync())
                    {
                        while (await rdr.ReadAsync())
                        {
                            labels.Add(rdr.GetString(0));
                            values.Add(Convert.ToDouble(rdr.GetValue(1)));
                        }
                    }
                }
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Dashboard_Purchase: Error fetching Trend");
            }
            return new { labels, values };
        }

        private async Task<object> FetchCategoryPurchase(Guid companyId, DateTime from, DateTime to, int? supplierId)
        {
            var labels = new List<string>();
            var values = new List<double>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string filterHeader = supplierId.HasValue && supplierId > 0 ? "AND h.\"SupplierId\" = @SupplierId" : "";

                // Quote all tables and columns to be safe with case-sensitivity
                string sql = $@"
                    SELECT c.""IngreCategory"", SUM(t.""Amount"") as Total
                    FROM ""tbltranskitchenpurchase_prodcntrl"" t
                    JOIN ""tblkitchenpurchase_prodcntrl"" h ON t.""PurchaseId"" = h.""purchaseId""
                    JOIN ""tblingridents"" i ON t.""IngredientId"" = i.""IngridID""
                    JOIN ""tblingridentscategory"" c ON i.""IngCatID"" = c.""IngCatID""
                    WHERE h.""CompanyId"" = @CompanyId 
                    AND h.""BillDate"" >= @From AND h.""BillDate"" <= @To
                    {filterHeader}
                    GROUP BY c.""IngreCategory""
                    ORDER BY Total DESC";

                using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@From", from);
                    cmd.Parameters.AddWithValue("@To", to);
                    if (supplierId.HasValue && supplierId > 0) cmd.Parameters.AddWithValue("@SupplierId", supplierId.Value);

                    using (var rdr = await cmd.ExecuteReaderAsync())
                    {
                        while (await rdr.ReadAsync())
                        {
                            labels.Add(rdr.GetString(0));
                            values.Add(Convert.ToDouble(rdr.GetValue(1)));
                        }
                    }
                }
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Dashboard_Purchase: Error fetching Category Sales");
                // Return empty but log so we know why
            }
            return new { labels, values };
        }

        private async Task<List<object>> FetchPendingOrders(Guid companyId, Guid tenantId, int? supplierId)
        {
            var list = new List<object>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string filterPO = supplierId.HasValue && supplierId > 0 ? "AND \"SupplierId\" = @SupplierId" : "";
                string sql = $@"
                    SELECT ""OrderNo"", to_char(""OrderDate"", 'DD-MM-YYYY'), 
                           (SELECT companyname FROM ""tblcontactmaster"" WHERE contactid = h.""SupplierId""),
                           ""Total"", ""Status""
                    FROM ""tblkitchenpurchaseorder"" h
                    WHERE ""CompanyId"" = @CompanyId 
                    AND ""Status"" = 'Pending'
                    {filterPO}
                    ORDER BY ""OrderDate"" DESC
                    LIMIT 10";

                using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    if (supplierId.HasValue && supplierId > 0) cmd.Parameters.AddWithValue("@SupplierId", supplierId.Value);

                    using (var rdr = await cmd.ExecuteReaderAsync())
                    {
                        while (await rdr.ReadAsync())
                        {
                            list.Add(new
                            {
                                OrderNo = rdr.GetInt32(0),
                                Date = rdr.GetString(1),
                                Supplier = rdr.IsDBNull(2) ? "Unknown" : rdr.GetString(2),
                                Amount = Convert.ToDouble(rdr.GetValue(3)),
                                Status = rdr.GetString(4)
                            });
                        }
                    }
                }
            } catch(Exception ex) { _logger.LogError(ex, "Dashboard_Purchase: Error fetching Pending POs"); }
            return list;
        }

        private async Task<List<object>> FetchLowStock(Guid companyId, Guid tenantId)
        {
            var list = new List<object>();
            try {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sqlStore = @"SELECT storeid FROM ""tblbranchmaster"" WHERE ""TenantId"" = @TenantId";
                Guid? storeId = null;
                using (var sCmd = new NpgsqlCommand(sqlStore, con))
                {
                    sCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    var res = await sCmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value) storeId = (Guid)res;
                }

                if (!storeId.HasValue) return list;

                string sql = @"
                    SELECT i.""IngredientName"", i.""StoreMinQty"", COALESCE(s.store_qty, 0) as CurrentQty, i.""Units""
                    FROM ""tblingridents"" i
                    LEFT JOIN ""tblstoreqty"" s ON i.""IngridID"" = s.itemid AND s.storeid = @StoreId
                    WHERE i.""CompanyId"" = @CompanyId 
                    AND i.""StoreMinQty"" > 0
                    AND COALESCE(s.store_qty, 0) <= i.""StoreMinQty""
                    ORDER BY CurrentQty ASC
                    LIMIT 10";

                using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@StoreId", storeId.Value);
                    using (var rdr = await cmd.ExecuteReaderAsync())
                    {
                        while (await rdr.ReadAsync())
                        {
                            list.Add(new
                            {
                                Item = rdr.GetString(0),
                                Min = Convert.ToDouble(rdr.GetValue(1)),
                                Current = Convert.ToDouble(rdr.GetValue(2)),
                                Unit = rdr.IsDBNull(3) ? "" : rdr.GetString(3)
                            });
                        }
                    }
                }
            } catch(Exception ex) { _logger.LogError(ex, "Dashboard_Purchase: Error fetching Low Stock"); }
            return list;
        }

         private async Task<List<object>> FetchSupplierPerformance(Guid companyId, DateTime from, DateTime to)
        {
             var list = new List<object>();
             try {
                 using var con = new NpgsqlConnection(_conn);
                 await con.OpenAsync();

                 string sql = @"
                    SELECT c.companyname, COUNT(h.""purchaseId"") as InvCount, SUM(h.""Total""::numeric) as TotalVal
                    FROM ""tblkitchenpurchase_prodcntrl"" h
                    JOIN ""tblcontactmaster"" c ON h.""SupplierId"" = c.contactid
                    WHERE h.""CompanyId"" = @CompanyId
                      AND h.""BillDate"" >= @From AND h.""BillDate"" <= @To
                    GROUP BY c.companyname
                    ORDER BY TotalVal DESC
                    LIMIT 5";

                 using(var cmd = new NpgsqlCommand(sql, con))
                 {
                     cmd.Parameters.AddWithValue("@CompanyId", companyId);
                     cmd.Parameters.AddWithValue("@From", from);
                     cmd.Parameters.AddWithValue("@To", to);
                     
                     using (var rdr = await cmd.ExecuteReaderAsync())
                     {
                         while (await rdr.ReadAsync())
                         {
                             list.Add(new
                             {
                                 Supplier = rdr.GetString(0),
                                 Invoices = rdr.GetInt64(1),
                                 Value = Convert.ToDouble(rdr.GetValue(2))
                             });
                         }
                     }
                 }
             } catch(Exception ex) { _logger.LogError(ex, "Dashboard_Purchase: Error fetching Supplier Perf"); }
             return list;
        }

        private async Task<List<object>> FetchRecentGRNs(Guid companyId, Guid tenantId)
        {
             var list = new List<object>();
             try{
                 using var con = new NpgsqlConnection(_conn);
                 await con.OpenAsync();

                 string sql = @"
                    SELECT h.""BillNo"", to_char(h.""BillDate"", 'DD-MM-YYYY'), c.companyname, h.""Total""
                    FROM ""tblkitchenpurchase_prodcntrl"" h
                    LEFT JOIN ""tblcontactmaster"" c ON h.""SupplierId"" = c.contactid
                    WHERE h.""CompanyId"" = @CompanyId
                    ORDER BY h.""EntryDate"" DESC
                    LIMIT 10";

                 using(var cmd = new NpgsqlCommand(sql, con))
                 {
                     cmd.Parameters.AddWithValue("@CompanyId", companyId);
                     
                     using (var rdr = await cmd.ExecuteReaderAsync())
                     {
                         while (await rdr.ReadAsync())
                         {
                             list.Add(new
                             {
                                 BillNo = rdr.IsDBNull(0) ? "" : rdr.GetValue(0).ToString(),
                                 Date = rdr.GetString(1),
                                 Supplier = rdr.IsDBNull(2) ? "Unknown" : rdr.GetString(2),
                                 Amount = Convert.ToDouble(rdr.GetValue(3))
                             });
                         }
                     }
                 }
             } catch(Exception ex) { _logger.LogError(ex, "Dashboard_Purchase: Error fetching Recent GRN"); }
             return list;
        }

         public async Task<JsonResult> OnGetSuppliersAsync()
        {
             var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
             if (companyId == Guid.Empty) return new JsonResult(new List<object>());

             using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();
             
             string sql = @"SELECT contactid, companyname FROM ""tblcontactmaster"" WHERE ""CompanyId"" = @cid AND contacttypeid = 2 ORDER BY companyname";

             using var cmd = new NpgsqlCommand(sql, con);
             cmd.Parameters.AddWithValue("@cid", companyId);
             
             var list = new List<object>();
             using var rdr = await cmd.ExecuteReaderAsync();
             while (await rdr.ReadAsync())
             {
                 list.Add(new { id = rdr.GetInt32(0), name = rdr.GetString(1) });
             }
             return new JsonResult(list);
        }
    }
}
