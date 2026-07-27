using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class SupplierOutstandingPurchaseModel : PageModel
    {
        private readonly string _conn;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<SupplierOutstandingPurchaseModel> _logger;
        private readonly IPermissionService _permissionService;

        public SupplierOutstandingPurchaseModel(IConfiguration configuration, ITenantAccessor tenantAccessor, ILogger<SupplierOutstandingPurchaseModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _tenantAccessor = tenantAccessor;
            _logger = logger;
            _permissionService = permissionService;
        }

        public List<SupplierAgeingItem> AgeingList { get; set; } = new();
        public double GrandTotalOutstanding { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/SupplierOutstanding_Purchase"))
            {
                return RedirectToPage("/AccessDenied");
            }
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty)
            {
                // Fallback for dev/testing if needed, or just return empty
                var claim = User.FindFirst("CompanyId");
                if (claim != null) Guid.TryParse(claim.Value, out companyId);
            }

            if (companyId == Guid.Empty) return Page();

            AgeingList = new List<SupplierAgeingItem>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                _logger.LogInformation($"Fetching Ageing for CompanyId: {companyId}");

                string sql = @"
                    SELECT 
                        c.companyname,
                        COUNT(h.""purchaseId"") as OpenCount,
                        SUM(COALESCE(h.""Total""::numeric, 0) - COALESCE(h.""PaidAmount""::numeric, 0)) as TotalOut,
                        COALESCE(MAX(EXTRACT(DAY FROM NOW() - h.""BillDate"")), 0) as MaxDays,
                        
                        SUM(CASE WHEN (EXTRACT(DAY FROM NOW() - h.""BillDate"")) BETWEEN 0 AND 15 
                                 THEN (COALESCE(h.""Total""::numeric, 0) - COALESCE(h.""PaidAmount""::numeric, 0)) ELSE 0 END) as b0_15,

                        SUM(CASE WHEN (EXTRACT(DAY FROM NOW() - h.""BillDate"")) BETWEEN 16 AND 30 
                                 THEN (COALESCE(h.""Total""::numeric, 0) - COALESCE(h.""PaidAmount""::numeric, 0)) ELSE 0 END) as b16_30,

                        SUM(CASE WHEN (EXTRACT(DAY FROM NOW() - h.""BillDate"")) BETWEEN 31 AND 60 
                                 THEN (COALESCE(h.""Total""::numeric, 0) - COALESCE(h.""PaidAmount""::numeric, 0)) ELSE 0 END) as b31_60,

                        SUM(CASE WHEN (EXTRACT(DAY FROM NOW() - h.""BillDate"")) > 60 
                                 THEN (COALESCE(h.""Total""::numeric, 0) - COALESCE(h.""PaidAmount""::numeric, 0)) ELSE 0 END) as b60_plus

                    FROM tblkitchenpurchase_prodcntrl h
                    LEFT JOIN tblcontactmaster c ON h.""SupplierId"" = c.contactid
                    WHERE h.""CompanyId"" = @CompanyId
                      AND h.""Paymode"" = (SELECT paymentid FROM tblpaymentmode WHERE paymentmode='Credit' AND ""CompanyId""=@CompanyId LIMIT 1)
                      AND (COALESCE(h.""Total""::numeric, 0) - COALESCE(h.""PaidAmount""::numeric, 0)) > 0
                    GROUP BY c.companyname
                    ORDER BY TotalOut DESC";

                // Use EXTRACT(DAY) for PostgreSQL interval days difference.

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var rdr = await cmd.ExecuteReaderAsync();
                
                if (!rdr.HasRows) 
                {
                     _logger.LogWarning("SupplierAgeing: No rows returned for query.");
                }

                while (await rdr.ReadAsync())
                {
                    // Safe numeric reading
                    double GetDbl(int ord) => rdr.IsDBNull(ord) ? 0 : Convert.ToDouble(rdr.GetValue(ord));
                    long GetLong(int ord) => rdr.IsDBNull(ord) ? 0 : Convert.ToInt64(rdr.GetValue(ord));
                    int GetInt(int ord) => rdr.IsDBNull(ord) ? 0 : Convert.ToInt32(rdr.GetValue(ord));

                    var item = new SupplierAgeingItem
                    {
                        SupplierName = rdr.IsDBNull(0) ? "Unknown" : rdr.GetString(0),
                        OpenBills = (int)GetLong(1),
                        TotalOutstanding = GetDbl(2),
                        OldestBillDays = (int)GetDbl(3), // Result of EXTRACT is double
                        Bucket_0_15 = GetDbl(4),
                        Bucket_16_30 = GetDbl(5),
                        Bucket_31_60 = GetDbl(6),
                        Bucket_Above_60 = GetDbl(7)
                    };
                    AgeingList.Add(item);
                    GrandTotalOutstanding += item.TotalOutstanding;
                }
                _logger.LogInformation($"SupplierAgeing: Loaded {AgeingList.Count} rows. Total: {GrandTotalOutstanding}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Supplier Ageing");
            }
            return Page();
        }
    }

    public class SupplierAgeingItem
    {
        public string SupplierName { get; set; }
        public int OpenBills { get; set; }
        public double TotalOutstanding { get; set; }
        public int OldestBillDays { get; set; }
        
        public double Bucket_0_15 { get; set; }
        public double Bucket_16_30 { get; set; }
        public double Bucket_31_60 { get; set; }
        public double Bucket_Above_60 { get; set; }
    }
}
