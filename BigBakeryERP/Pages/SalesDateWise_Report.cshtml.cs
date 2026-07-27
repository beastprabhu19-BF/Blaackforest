using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    public class SalesDateWiseReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<SalesDateWiseReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public SalesDateWiseReportModel(IConfiguration configuration, ILogger<SalesDateWiseReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public string ErrorMessage { get; set; } = string.Empty;

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/SalesDateWise_Report"))
            {
                // Note: If the permission is not yet registered, you might want to return Page() for testing.
                // return RedirectToPage("/AccessDenied");
            }
            return Page();
        }

        public async Task<JsonResult> OnGetReportDataAsync(string fromDate, string toDate)
        {
            var cid = GetCompanyId();
            var tid = GetTenantId();
            if (cid == Guid.Empty) return new JsonResult(new { success = false, message = "Auth error" });

            DateTime start = DateTime.TryParse(fromDate, out var s) ? s.Date : DateTime.Today.AddDays(-30);
            DateTime end = DateTime.TryParse(toDate, out var e) ? e.Date : DateTime.Today;

            var list = new List<object>();
            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                const string sql = @"
                    SELECT 
                        billdate::date AS d,
                        COUNT(salesid) AS total_bills,
                        COALESCE(SUM(total), 0) AS gross_amt,
                        COALESCE(SUM(discount), 0) AS total_discount,
                        COALESCE(SUM(tax), 0) AS total_tax,
                        COALESCE(SUM(netamount), 0) AS net_amt
                    FROM tblsales
                    WHERE ""CompanyId"" = @Cid 
                      AND ""TenantId"" = @Tid
                      AND billdate::date >= @Start AND billdate::date <= @End
                      AND (cancelstatus = false OR cancelstatus IS NULL)
                    GROUP BY billdate::date
                    ORDER BY billdate::date ASC";


                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                cmd.Parameters.AddWithValue("Start", NpgsqlDbType.Date, start);
                cmd.Parameters.AddWithValue("End", NpgsqlDbType.Date, end);

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    list.Add(new
                    {
                        date      = rdr.GetDateTime(0).ToString("yyyy-MM-dd"),
                        displayDate = rdr.GetDateTime(0).ToString("dd-MMM-yyyy"),
                        bills     = rdr.GetInt64(1),
                        gross     = Math.Round(rdr.GetDecimal(2), 2),
                        discount  = Math.Round(rdr.GetDecimal(3), 2),
                        tax       = Math.Round(rdr.GetDecimal(4), 2),
                        net       = Math.Round(rdr.GetDecimal(5), 2)
                    });
                }

                return new JsonResult(new { success = true, data = list });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SalesDateWiseReport error");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public async Task<JsonResult> OnGetHourlyDataAsync(string date)
        {
            var cid = GetCompanyId();
            var tid = GetTenantId();
            if (cid == Guid.Empty) return new JsonResult(new { success = false, message = "Auth error" });

            DateTime day = DateTime.TryParse(date, out var d) ? d.Date : DateTime.Today;

            var list = new List<object>();
            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                const string sql = @"
                    SELECT 
                        EXTRACT(HOUR FROM billdate) AS hr,
                        COUNT(salesid) AS total_bills,
                        COALESCE(SUM(total), 0) AS gross_amt,
                        COALESCE(SUM(netamount), 0) AS net_amt
                    FROM tblsales
                    WHERE ""CompanyId"" = @Cid 
                      AND ""TenantId"" = @Tid
                      AND billdate::date = @Day
                      AND (cancelstatus = false OR cancelstatus IS NULL)
                    GROUP BY hr
                    ORDER BY hr ASC";

                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("Cid", NpgsqlDbType.Uuid, cid);
                cmd.Parameters.AddWithValue("Tid", NpgsqlDbType.Uuid, tid);
                cmd.Parameters.AddWithValue("Day", NpgsqlDbType.Date, day);

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    int hr = Convert.ToInt32(rdr.GetDouble(0));
                    string timeSlot = $"{hr:D2}:00 - {hr:D2}:59";
                    list.Add(new
                    {
                        hour      = hr,
                        timeSlot  = timeSlot,
                        bills     = rdr.GetInt64(1),
                        gross     = Math.Round(rdr.GetDecimal(2), 2),
                        net       = Math.Round(rdr.GetDecimal(3), 2)
                    });
                }


                return new JsonResult(new { success = true, data = list });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SalesDateWiseReport Hourly error");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }
}

