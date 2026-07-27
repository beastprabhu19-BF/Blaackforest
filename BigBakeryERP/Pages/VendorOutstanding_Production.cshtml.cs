using System;
using System.Collections.Generic;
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
    public class VendorOutstandingProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<VendorOutstandingProductionModel> _logger;
        private readonly IPermissionService _permissionService;

        public VendorOutstandingProductionModel(IConfiguration configuration, ITenantAccessor tenantAccessor, ILogger<VendorOutstandingProductionModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _tenantAccessor = tenantAccessor;
            _logger = logger;
            _permissionService = permissionService;
        }

        public List<VendorAgeingRow> AgeingList { get; set; } = new();
        public decimal GrandTotalOutstanding { get; set; }
        public bool CanView { get; set; }

        [BindProperty(Name = "vendorId", SupportsGet = true)]
        public int SelectedVendor { get; set; }

        public List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> Vendors { get; set; } = new();

        public class VendorAgeingRow
        {
            public int VendorId { get; set; }
            public string VendorName { get; set; }
            public int OpenBills { get; set; }
            public decimal TotalOutstanding { get; set; }
            public int OldestDays { get; set; }
            public decimal Bucket0_15 { get; set; }
            public decimal Bucket16_30 { get; set; }
            public decimal Bucket31_60 { get; set; }
            public decimal BucketOver60 { get; set; }
        }

        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out Guid companyid))
                return companyid;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/VendorOutstanding_Production");
            if (!CanView)
            {
                if (!await _permissionService.CanViewAsync(User, "/VendorReceivables_Production"))
                {
                    return RedirectToPage("/AccessDenied");
                }
            }

            await LoadVendors();
            await LoadAgeingData();
            return Page();
        }

        private async Task LoadVendors()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT contactid, companyname FROM tblcontactmaster WHERE ""CompanyId"" = @CompanyId AND contacttypeid = 3 AND isactive='Y' ORDER BY companyname";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var rdr = await cmd.ExecuteReaderAsync();
                
                Vendors.Add(new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem { Value = "0", Text = "-- All Vendors --" });
                while (await rdr.ReadAsync())
                {
                    Vendors.Add(new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem 
                    { 
                        Value = rdr.GetInt32(0).ToString(), 
                        Text = rdr.GetString(1) 
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading vendors in VendorOutstanding");
            }
        }

        private async Task LoadAgeingData()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT 
                        vendorid,
                        vendor,
                        COUNT(salesid) as OpenCount,
                        SUM(balanceamount) as TotalOut,
                        COALESCE(MAX(EXTRACT(DAY FROM NOW() - billdate)), 0) as MaxDays,
                        
                        SUM(CASE WHEN (EXTRACT(DAY FROM NOW() - billdate)) BETWEEN 0 AND 15 
                                 THEN balanceamount ELSE 0 END) as b0_15,

                        SUM(CASE WHEN (EXTRACT(DAY FROM NOW() - billdate)) BETWEEN 16 AND 30 
                                 THEN balanceamount ELSE 0 END) as b16_30,

                        SUM(CASE WHEN (EXTRACT(DAY FROM NOW() - billdate)) BETWEEN 31 AND 60 
                                 THEN balanceamount ELSE 0 END) as b31_60,

                        SUM(CASE WHEN (EXTRACT(DAY FROM NOW() - billdate)) > 60 
                                 THEN balanceamount ELSE 0 END) as b60_plus

                    FROM tblvendorsales
                    WHERE ""CompanyId"" = @CompanyId
                      AND paymode = 'Credit'
                      AND balanceamount > 0";

                if (SelectedVendor > 0)
                {
                    sql += " AND vendorid = @vid";
                }

                sql += @"
                    GROUP BY vendorid, vendor
                    ORDER BY TotalOut DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                if (SelectedVendor > 0)
                {
                    cmd.Parameters.AddWithValue("@vid", SelectedVendor);
                }

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    var row = new VendorAgeingRow
                    {
                        VendorId = rdr.GetInt32(0),
                        VendorName = rdr.IsDBNull(1) ? "Unknown" : rdr.GetString(1),
                        OpenBills = Convert.ToInt32(rdr.GetInt64(2)),
                        TotalOutstanding = rdr.GetDecimal(3),
                        OldestDays = Convert.ToInt32(rdr.GetDouble(4)),
                        Bucket0_15 = rdr.GetDecimal(5),
                        Bucket16_30 = rdr.GetDecimal(6),
                        Bucket31_60 = rdr.GetDecimal(7),
                        BucketOver60 = rdr.GetDecimal(8)
                    };
                    AgeingList.Add(row);
                    GrandTotalOutstanding += row.TotalOutstanding;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading vendor ageing data");
            }
        }
    }
}
