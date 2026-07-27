using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class StockAdjustmentReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockAdjustmentReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public StockAdjustmentReportModel(IConfiguration configuration, ILogger<StockAdjustmentReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<AdjustmentSummary> Adjustments { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Today.AddDays(-7);

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Today;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockAdjustment_Report"))
                return RedirectToPage("/AccessDenied");

            await LoadSummariesAsync();
            return Page();
        }

        private async Task LoadSummariesAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT sa.adjustmentid, sa.adjustment_date, sa.adjustment_by, sa.remarks, 
                           (SELECT COUNT(*) FROM tbltransstockadjustment WHERE adjustmentid = sa.adjustmentid) as itemcount,
                           b.""BranchName""
                    FROM public.tblstockadjustment sa
                    JOIN public.tblbranchmaster b ON sa.""TenantId"" = b.""TenantId""
                    WHERE sa.""TenantId"" = @Tid AND sa.adjustment_date::date >= @From AND sa.adjustment_date::date <= @To
                    ORDER BY sa.adjustment_date DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Tid", tenantId);
                cmd.Parameters.AddWithValue("@From", FromDate);
                cmd.Parameters.AddWithValue("@To", ToDate);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Adjustments.Add(new AdjustmentSummary
                    {
                        AdjustmentId = reader.GetInt32(0),
                        AdjustmentDate = reader.GetDateTime(1),
                        EnteredBy = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        Remarks = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        ItemCount = reader.GetInt32(4),
                        BranchName = reader.GetString(5)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading adjustment summaries"); }
        }

        public async Task<JsonResult> OnGetDetailsAsync(int id)
        {
            var details = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT c.category, i.itemname, ts.system_qty, ts.physical_qty, ts.variance, 
                           COALESCE(u.""UomName"", i.uom, 'Nos')
                    FROM public.tbltransstockadjustment ts
                    JOIN public.tblitems i ON ts.itemid = i.itemid
                    JOIN public.tblcategory c ON ts.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE ts.adjustmentid = @Id
                    ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Id", id);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new
                    {
                        category = reader.GetString(0),
                        itemName = reader.GetString(1),
                        systemQty = reader.GetDecimal(2),
                        physicalQty = reader.GetDecimal(3),
                        variance = reader.GetDecimal(4),
                        unit = reader.GetString(5)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading adjustment details"); }
            return new JsonResult(details);
        }

        public class AdjustmentSummary
        {
            public int AdjustmentId { get; set; }
            public DateTime AdjustmentDate { get; set; }
            public string EnteredBy { get; set; }
            public string Remarks { get; set; }
            public int ItemCount { get; set; }
            public string BranchName { get; set; }
        }
    }
}
