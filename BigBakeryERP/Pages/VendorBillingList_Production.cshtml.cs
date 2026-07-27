using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class VendorBillingListProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorBillingListProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public VendorBillingListProductionModel(IConfiguration configuration, ILogger<VendorBillingListProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public bool CanAdd { get; set; }
        public bool CanDelete { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Today.AddDays(-7);

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public int SelectedVendor { get; set; }

        public List<SelectListItem> Vendors { get; set; } = new();
        public List<VendorBillRow> Bills { get; set; } = new();

        public class VendorBillRow
        {
            public int SalesId { get; set; }
            public int VendorId { get; set; }
            public string BillNo { get; set; }
            public DateTime BillDate { get; set; }
            public string VendorName { get; set; }
            public decimal TotalAmount { get; set; }
            public string PayMode { get; set; }
            public string Status { get; set; }
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
                return companyId;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/VendorBillingList_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/VendorBilling_Production");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/VendorBilling_Production");

            await EnsureDatabaseSchema();
            await LoadVendors();
            await LoadBills();

            return Page();
        }

        private async Task LoadVendors()
        {
            var companyId = GetCompanyId();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"SELECT contactid, companyname FROM tblcontactmaster WHERE ""CompanyId"" = @CompanyId AND contacttypeid = 3 AND isactive='Y' ORDER BY companyname";
            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            await using var rdr = await cmd.ExecuteReaderAsync();
            Vendors.Add(new SelectListItem { Value = "0", Text = "All Vendors" });
            while (await rdr.ReadAsync())
            {
                Vendors.Add(new SelectListItem { Value = rdr.GetInt32(0).ToString(), Text = rdr.GetString(1) });
            }
        }

        private async Task LoadBills()
        {
            var companyId = GetCompanyId();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string sql = @"
                SELECT salesid, billno, billdate, vendor, total, paymode, status, vendorid
                FROM tblvendorsales
                WHERE ""CompanyId"" = @CompanyId
                  AND billdate::date BETWEEN @FromDate AND @ToDate";

            if (SelectedVendor > 0)
            {
                sql += " AND vendorid = @VendorId";
            }

            sql += " ORDER BY billdate DESC, salesid DESC";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
            cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);
            if (SelectedVendor > 0) cmd.Parameters.AddWithValue("@VendorId", SelectedVendor);

            await using var rdr = await cmd.ExecuteReaderAsync();
            while (await rdr.ReadAsync())
            {
                Bills.Add(new VendorBillRow
                {
                    SalesId = rdr.GetInt32(0),
                    BillNo = rdr.IsDBNull(1) ? "" : rdr.GetString(1),
                    BillDate = rdr.GetDateTime(2),
                    VendorName = rdr.IsDBNull(3) ? "" : rdr.GetString(3),
                    TotalAmount = rdr.GetDecimal(4),
                    PayMode = rdr.IsDBNull(5) ? "" : rdr.GetString(5),
                    Status = rdr.IsDBNull(6) ? "" : rdr.GetString(6),
                    VendorId = rdr.IsDBNull(7) ? 0 : rdr.GetInt32(7)
                });
            }
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/VendorBilling_Production"))
            {
                return new JsonResult(new { success = false, message = "Access Denied" });
            }

            var companyId = GetCompanyId();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var trans = await con.BeginTransactionAsync();

            try
            {
                // Delete children first
                const string sqlDelItems = @"DELETE FROM tbltransvendorsales WHERE salesid = @Id AND ""CompanyId"" = @CompanyId";
                await using (var cmd = new NpgsqlCommand(sqlDelItems, con, trans))
                {
                    cmd.Parameters.AddWithValue("@Id", id);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await cmd.ExecuteNonQueryAsync();
                }

                // Delete header
                const string sqlDelHead = @"DELETE FROM tblvendorsales WHERE salesid = @Id AND ""CompanyId"" = @CompanyId";
                await using (var cmd = new NpgsqlCommand(sqlDelHead, con, trans))
                {
                    cmd.Parameters.AddWithValue("@Id", id);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await cmd.ExecuteNonQueryAsync();
                }

                await trans.CommitAsync();
                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
        private async Task EnsureDatabaseSchema()
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                // Add missing columns to tblvendorsales if they don't exist
                const string sql = @"
                    ALTER TABLE tblvendorsales ADD COLUMN IF NOT EXISTS paymode VARCHAR(50);
                    ALTER TABLE tblvendorsales ADD COLUMN IF NOT EXISTS payid INT;
                    ALTER TABLE tblvendorsales ADD COLUMN IF NOT EXISTS paidamount DECIMAL(18,2) DEFAULT 0;
                    ALTER TABLE tblvendorsales ADD COLUMN IF NOT EXISTS balanceamount DECIMAL(18,2) DEFAULT 0;
                ";
                await using var cmd = new NpgsqlCommand(sql, con);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error ensuring database schema for VendorBillingList");
            }
        }
    }
}
