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
    public class VendorReceivablesProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorReceivablesProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public VendorReceivablesProductionModel(IConfiguration configuration, ILogger<VendorReceivablesProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public bool CanView { get; set; }

        [BindProperty(SupportsGet = true)]
        public int SelectedVendor { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SearchTerm { get; set; }

        [BindProperty(SupportsGet = true)]
        public bool ShowHistory { get; set; } = false;

        public List<SelectListItem> Vendors { get; set; } = new();
        public List<ReceivableInvoiceRow> Invoices { get; set; } = new();

        public class ReceivableInvoiceRow
        {
            public int SalesId { get; set; }
            public int VendorId { get; set; }
            public string BillNo { get; set; }
            public DateTime BillDate { get; set; }
            public string VendorName { get; set; }
            public decimal TotalAmount { get; set; }
            public decimal AmountReceived { get; set; }
            public decimal PendingAmount { get; set; }
            public string Status { get; set; }
            public int AgeingDays { get; set; }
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
            CanView = await _permissionService.CanViewAsync(User, "/VendorReceivables_Production");
            if (!CanView)
            {
                // Fallback: If they can view Vendor Billing List, they might need this too
                if (!await _permissionService.CanViewAsync(User, "/VendorBillingList_Production"))
                {
                    return RedirectToPage("/AccessDenied");
                }
            }

            await EnsureDatabaseSchema();
            await LoadVendors();
            await LoadInvoices();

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

        private async Task LoadInvoices()
        {
            var companyId = GetCompanyId();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string sql = @"
                SELECT 
                    salesid, billno, billdate, vendor, total, paidamount, balanceamount, status,
                    EXTRACT(DAY FROM NOW() - billdate) as Ageing, vendorid
                FROM tblvendorsales
                WHERE ""CompanyId"" = @CompanyId
                  AND paymode = 'Credit'";

            if (!ShowHistory)
            {
                sql += " AND balanceamount > 0";
            }
            else
            {
                sql += " AND balanceamount = 0";
            }

            if (SelectedVendor > 0)
            {
                sql += " AND vendorid = @VendorId";
            }

            if (!string.IsNullOrEmpty(SearchTerm))
            {
                sql += " AND (billno ILIKE @Search OR vendor ILIKE @Search)";
            }

            sql += " ORDER BY billdate ASC, salesid ASC";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            if (SelectedVendor > 0) cmd.Parameters.AddWithValue("@VendorId", SelectedVendor);
            if (!string.IsNullOrEmpty(SearchTerm)) cmd.Parameters.AddWithValue("@Search", $"%{SearchTerm}%");

            await using var rdr = await cmd.ExecuteReaderAsync();
            while (await rdr.ReadAsync())
            {
                decimal total = rdr.GetDecimal(4);
                decimal paid = rdr.GetDecimal(5);
                decimal balance = rdr.GetDecimal(6);
                string status = rdr.IsDBNull(7) ? "" : rdr.GetString(7);

                // Determine Status based on balance
                if (balance == 0) status = "Fully Settled";
                else if (paid > 0) status = "Partially Received";
                else status = "Open";

                Invoices.Add(new ReceivableInvoiceRow
                {
                    SalesId = rdr.GetInt32(0),
                    VendorId = rdr.GetInt32(9),
                    BillNo = rdr.IsDBNull(1) ? "" : rdr.GetString(1),
                    BillDate = rdr.GetDateTime(2),
                    VendorName = rdr.IsDBNull(3) ? "" : rdr.GetString(3),
                    TotalAmount = total,
                    AmountReceived = paid,
                    PendingAmount = balance,
                    Status = status,
                    AgeingDays = Convert.ToInt32(rdr.GetDouble(8))
                });
            }
        }

        private async Task EnsureDatabaseSchema()
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                // Create Payment Tables
                const string sql = @"
                    CREATE TABLE IF NOT EXISTS tblvendorpayment_receival (
                        paymentid SERIAL PRIMARY KEY,
                        paymentdate DATE NOT NULL,
                        vendorid INT NOT NULL,
                        paymodeid INT,
                        amount NUMERIC(18,2) DEFAULT 0,
                        refno VARCHAR(100),
                        remarks TEXT,
                        ""CompanyId"" UUID,
                        ""CreatedBy"" VARCHAR(100),
                        ""CreatedDate"" TIMESTAMP DEFAULT NOW()
                    );

                    CREATE TABLE IF NOT EXISTS tblvendorpayment_receival_details (
                        id SERIAL PRIMARY KEY,
                        paymentid INT NOT NULL,
                        salesid INT NOT NULL,
                        receivedamount NUMERIC(18,2) DEFAULT 0,
                        CONSTRAINT fk_vendor_payment FOREIGN KEY(paymentid) REFERENCES tblvendorpayment_receival(paymentid)
                    );
                ";
                await using var cmd = new NpgsqlCommand(sql, con);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error ensuring database schema for VendorReceivables");
            }
        }
    }
}
