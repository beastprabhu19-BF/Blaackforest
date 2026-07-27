using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    public class IcingStockRow
    {
        public string Category { get; set; }
        public string ItemName { get; set; }
        public decimal Quantity { get; set; }
        public string Unit { get; set; }
    }

    [Authorize]
    public class IcingStockReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IcingStockReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> IcingList { get; set; } = new();
        public bool IsAdmin { get; set; }
        public Guid CurrentIcingId { get; set; }

        public IcingStockReportModel(IConfiguration configuration, ILogger<IcingStockReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty)
            {
                var claim = User.FindFirst("CompanyId");
                if (claim != null && Guid.TryParse(claim.Value, out var id))
                {
                    companyId = id;
                }
            }
            return companyId;
        }

        private Guid GetTenantId()
        {
            var tenantId = _tenantAccessor.Current?.Id ?? Guid.Empty;
            if (tenantId == Guid.Empty)
            {
                var claim = User.FindFirst("TenantId");
                if (claim != null && Guid.TryParse(claim.Value, out var id))
                {
                    tenantId = id;
                }
            }
            return tenantId;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/IcingStock_Report"))
                return RedirectToPage("/AccessDenied");

            IsAdmin = User.IsInRole("Admin") || User.IsInRole("SuperAdmin");
            
            await LoadIcingUnitsAsync();

            return Page();
        }

        private async Task LoadIcingUnitsAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string myIcingSql = @"SELECT icingid FROM public.tblbranchmaster WHERE ""TenantId"" = @Tid LIMIT 1";
                await using (var cmd = new NpgsqlCommand(myIcingSql, con))
                {
                    cmd.Parameters.AddWithValue("@Tid", tenantId);
                    var res = await cmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value) CurrentIcingId = (Guid)res;
                }

                const string sql = @"SELECT icingid, icingname FROM public.tblicing WHERE companyid = @Cid ORDER BY icingname";
                await using var cmdUnits = new NpgsqlCommand(sql, con);
                cmdUnits.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmdUnits.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var id = reader.GetGuid(0);
                    IcingList.Add(new SelectListItem 
                    { 
                        Value = id.ToString(), 
                        Text = reader.GetString(1),
                        Selected = id == CurrentIcingId
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading icing units"); }
        }

        public async Task<JsonResult> OnGetGenerateReportAsync(Guid? icingId)
        {
            var companyId = GetCompanyId();
            var targetIcingId = icingId ?? CurrentIcingId;
            var rows = new List<IcingStockRow>();

            if (targetIcingId == Guid.Empty) return new JsonResult(rows);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT c.category, i.itemname, s.icing_stock, COALESCE(u.""UomName"", i.uom, 'Nos')
                    FROM public.tblicingstock s
                    JOIN public.tblitems i ON s.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE s.icingid = @Iid AND s.""CompanyId"" = @Cid
                    ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Iid", targetIcingId);
                cmd.Parameters.AddWithValue("@Cid", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rows.Add(new IcingStockRow
                    {
                        Category = reader.GetString(0),
                        ItemName = reader.GetString(1),
                        Quantity = reader.GetDecimal(2),
                        Unit = reader.GetString(3)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error generating icing stock report"); }

            return new JsonResult(rows);
        }
    }
}
