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

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DashboardProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DashboardProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public DashboardProductionModel(IConfiguration configuration, ILogger<DashboardProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> Branches { get; set; } = new List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem>();

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/Dashboard_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }
            await LoadBranchesAsync();
            return Page();
        }

        private async Task LoadBranchesAsync()
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Branches.Add(new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem 
                    { 
                        Value = reader.GetGuid(0).ToString(), 
                        Text = reader.GetString(1) 
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading branches"); }
        }

        public async Task<JsonResult> OnGetBranchesAsync()
        {
            var list = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    list.Add(new { id = reader.GetGuid(0), name = reader.GetString(1) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching branches AJAX"); }
            return new JsonResult(list);
        }

        public async Task<JsonResult> OnGetDashboardDataAsync(DateTime fromDate, DateTime toDate, Guid? branchId)
        {
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Company not found" });

                var kpis = await FetchKPIs(companyId, fromDate, toDate, branchId);
                var requests = await FetchRequestQueue(companyId, fromDate, toDate, branchId);
                var planning = await FetchProductionPlanning(companyId, fromDate, toDate, branchId);
                var ingredients = await FetchIngredientShortages(companyId, planning);
                var dispatch = await FetchDispatchReadiness(companyId, fromDate, toDate);

                return new JsonResult(new
                {
                    success = true,
                    data = new
                    {
                        kpis,
                        requests,
                        planning,
                        ingredients,
                        dispatch
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching dashboard data");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        private async Task<object> FetchKPIs(Guid companyId, DateTime from, DateTime to, Guid? branchId)
        {
            var kpi = new { TotalRequests = 0, TotalQty = 0m, Waiting = 0, InProgress = 0, CompletedToday = 0m, ReadyDispatch = 0, Shortages = 0 };
            
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string branchFilter = branchId.HasValue ? @" AND ""TenantId"" = @BranchId" : "";

                // 1. Requests Summary
                string sqlReq = $@"
                    SELECT 
                        COUNT(*) as TotalRequests,
                        SUM(COALESCE(CAST(totalqty AS NUMERIC), 0)) as TotalQty,
                        COUNT(*) FILTER (WHERE status = 'Pending' AND isaccepted = 0) as Waiting,
                        COUNT(*) FILTER (WHERE status = 'Pending' AND isaccepted = 1) as InProgress
                    FROM public.tblpurchaserequest
                    WHERE ""CompanyId"" = @CompanyId 
                    AND requestdate::date >= @From AND requestdate::date <= @To
                    AND prodbranch = 'P' {branchFilter}";

                await using (var cmd = new NpgsqlCommand(sqlReq, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@From", @from.Date);
                    cmd.Parameters.AddWithValue("@To", to.Date);
                    if (branchId.HasValue) cmd.Parameters.AddWithValue("@BranchId", branchId.Value);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        kpi = new {
                            TotalRequests = reader.IsDBNull(0) ? 0 : (int)reader.GetInt64(0),
                            TotalQty = reader.IsDBNull(1) ? 0m : reader.GetDecimal(1),
                            Waiting = reader.IsDBNull(2) ? 0 : (int)reader.GetInt64(2),
                            InProgress = reader.IsDBNull(3) ? 0 : (int)reader.GetInt64(3),
                            CompletedToday = 0m, // Filled below
                            ReadyDispatch = 0,   // Filled below
                            Shortages = 0        // Filled below
                        };
                    }
                }

                // 2. Completed Today (from Production Stock Entry)
                string sqlComp = @"
                    SELECT SUM(t.qty)
                    FROM public.tbltransfinishitemmaterials t
                    JOIN public.tblfinishitemmaterials m ON t.finishno = m.finishno
                    WHERE m.""CompanyId"" = @CompanyId AND m.finishdate::date = CURRENT_DATE";
                
                await using (var cmd = new NpgsqlCommand(sqlComp, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var res = await cmd.ExecuteScalarAsync();
                    decimal completed = res != null && res != DBNull.Value ? Convert.ToDecimal(res) : 0m;
                    
                    // Update kpi with completed
                    kpi = new { kpi.TotalRequests, kpi.TotalQty, kpi.Waiting, kpi.InProgress, CompletedToday = completed, kpi.ReadyDispatch, kpi.Shortages };
                }

                // 3. Ready for Dispatch (Undispatched Transfers)
                string sqlDispatch = @"
                    SELECT COUNT(*)
                    FROM public.tblgoodstransfer
                    WHERE ""CompanyId"" = @CompanyId AND dispatched = false AND dc_date::date = CURRENT_DATE";
                
                await using (var cmd = new NpgsqlCommand(sqlDispatch, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var res = await cmd.ExecuteScalarAsync();
                    int ready = res != null && res != DBNull.Value ? (int)Convert.ToInt64(res) : 0;
                    
                    kpi = new { kpi.TotalRequests, kpi.TotalQty, kpi.Waiting, kpi.InProgress, kpi.CompletedToday, ReadyDispatch = ready, kpi.Shortages };
                }

            } catch(Exception ex) { _logger.LogError(ex, "Error in FetchKPIs"); }
            
            return kpi;
        }

        private async Task<List<object>> FetchRequestQueue(Guid companyId, DateTime from, DateTime to, Guid? branchId)
        {
            var list = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string branchFilter = branchId.HasValue ? @" AND r.""TenantId"" = @BranchId" : "";

                string sql = $@"
                    SELECT 
                        r.requestno, 
                        b.""BranchName"", 
                        r.requestentrytime, 
                        r.requestdate, 
                        r.totalqty, 
                        r.status, 
                        r.isaccepted,
                        r.p_id
                    FROM public.tblpurchaserequest r
                    LEFT JOIN public.tblbranchmaster b ON r.""TenantId"" = b.""TenantId""
                    WHERE r.""CompanyId"" = @CompanyId 
                    AND r.requestdate::date >= @From AND r.requestdate::date <= @To
                    AND r.prodbranch = 'P' {branchFilter}
                    ORDER BY r.p_id DESC LIMIT 50";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@From", @from.Date);
                cmd.Parameters.AddWithValue("@To", to.Date);
                if (branchId.HasValue) cmd.Parameters.AddWithValue("@BranchId", branchId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    list.Add(new
                    {
                        RequestNo = reader.GetString(0),
                        Branch = reader.IsDBNull(1) ? "Unknown" : reader.GetString(1),
                        Time = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        Date = reader.GetDateTime(3).ToString("dd-MM-yyyy"),
                        Qty = reader.IsDBNull(4) ? "0" : reader.GetString(4),
                        Status = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        IsAccepted = reader.GetInt32(6) == 1,
                        PId = reader.GetInt64(7)
                    });
                }
            } catch(Exception ex) { _logger.LogError(ex, "Error in FetchRequestQueue"); }
            return list;
        }

        private async Task<List<object>> FetchProductionPlanning(Guid companyId, DateTime from, DateTime to, Guid? branchId)
        {
            var list = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string branchFilter = branchId.HasValue ? @" AND r.""TenantId"" = @BranchId" : "";

                string sql = $@"
                    SELECT 
                        i.""itemid"",
                        i.""itemname"",
                        SUM(t.order_qty) as RequiredQty,
                        SUM(t.received_qty) as ProducedQty
                    FROM public.tbltranspurchaserequest t
                    JOIN public.tblpurchaserequest r ON t.requestid = r.requestno AND t.""CompanyId"" = r.""CompanyId"" AND t.""TenantId"" = r.""TenantId""
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    WHERE t.""CompanyId"" = @CompanyId 
                    AND r.requestdate::date >= @From AND r.requestdate::date <= @To
                    AND r.prodbranch = 'P' {branchFilter}
                    GROUP BY i.""itemid"", i.""itemname""
                    HAVING SUM(t.order_qty) > SUM(t.received_qty)
                    ORDER BY RequiredQty DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@From", @from.Date);
                cmd.Parameters.AddWithValue("@To", to.Date);
                if (branchId.HasValue) cmd.Parameters.AddWithValue("@BranchId", branchId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var req = reader.GetDecimal(2);
                    var prod = reader.GetDecimal(3);
                    list.Add(new
                    {
                        ItemId = reader.GetInt32(0),
                        ItemName = reader.GetString(1),
                        Required = req,
                        Produced = prod,
                        Balance = req - prod
                    });
                }
            } catch(Exception ex) { _logger.LogError(ex, "Error in FetchProductionPlanning"); }
            return list;
        }

        private async Task<List<object>> FetchIngredientShortages(Guid companyId, List<object> planning)
        {
            var shortages = new List<object>();
            if (planning == null || !planning.Any()) return shortages;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Get Recipes for all items in planning
                // This is a complex calculation: For each item in planning, get its recipe, 
                // calculate total required ingredients, compare with current stock.
                
                var itemIds = planning.Select(p => (int)((dynamic)p).ItemId).ToList();
                if (!itemIds.Any()) return shortages;

                // Simple implementation: check ingredients for the items to be produced
                string sql = @"
                    SELECT 
                        trs.semiitemid as IngredientId,
                        ing.""IngredientName"",
                        SUM((trs.recqty / rs.totalqty) * @ReqQty) as Needed,
                        COALESCE(s.quantity, 0) as Available,
                        ing.""Units""
                    FROM public.tbltransrecipesetting trs
                    JOIN public.tblrecipesetting rs ON trs.recipesettingid = rs.recipesettingid
                    JOIN public.tblingridents ing ON trs.semiitemid = ing.""IngridID""
                    LEFT JOIN public.tblproductionstoreqty s ON ing.""IngridID"" = s.itemid AND s.""CompanyId"" = @CompanyId
                    WHERE rs.itemid = @ItemId AND rs.""CompanyId"" = @CompanyId
                    GROUP BY trs.semiitemid, ing.""IngredientName"", s.quantity, ing.""Units""";

                // For simplicity in a single query dashboard, we might want to aggregate all requirements first
                // Let's just do a simplified check for the top items
                foreach (var p in planning.Take(10))
                {
                    var item = (dynamic)p;
                    await using (var cmd = new NpgsqlCommand(sql, con))
                    {
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        cmd.Parameters.AddWithValue("@ReqQty", item.Balance);

                        await using var reader = await cmd.ExecuteReaderAsync();
                        while (await reader.ReadAsync())
                        {
                            var needed = reader.GetDecimal(2);
                            var avail = reader.GetDecimal(3);
                            if (needed > avail)
                            {
                                shortages.Add(new
                                {
                                    TargetItem = item.ItemName,
                                    Ingredient = reader.GetString(1),
                                    Needed = needed,
                                    Available = avail,
                                    Shortage = needed - avail,
                                    Unit = reader.IsDBNull(4) ? "" : reader.GetString(4)
                                });
                            }
                        }
                    }
                }
            } catch(Exception ex) { _logger.LogError(ex, "Error in FetchIngredientShortages"); }
            return shortages;
        }

        private async Task<List<object>> FetchDispatchReadiness(Guid companyId, DateTime from, DateTime to)
        {
            var list = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT 
                        dc_no, 
                        branch, 
                        dc_date, 
                        totalqty, 
                        status, 
                        dispatched
                    FROM public.tblgoodstransfer
                    WHERE ""CompanyId"" = @CompanyId 
                    AND dc_date::date >= @From AND dc_date::date <= @To
                    ORDER BY dc_no DESC LIMIT 20";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@From", @from.Date);
                cmd.Parameters.AddWithValue("@To", to.Date);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    list.Add(new
                    {
                        DCNo = reader.GetString(0),
                        Branch = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        Date = reader.GetDateTime(2).ToString("dd-MM-yyyy HH:mm"),
                        Qty = reader.GetDecimal(3),
                        Status = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        IsDispatched = reader.GetBoolean(5)
                    });
                }
            } catch(Exception ex) { _logger.LogError(ex, "Error in FetchDispatchReadiness"); }
            return list;
        }
    }
}
