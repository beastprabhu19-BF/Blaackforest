using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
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
using NpgsqlTypes;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class VendorPaymentEntryProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorPaymentEntryProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public VendorPaymentEntryProductionModel(IConfiguration configuration, ILogger<VendorPaymentEntryProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public bool CanAdd { get; set; }
        public List<SelectListItem> Vendors { get; set; } = new();
        public List<SelectListItem> PaymentModes { get; set; } = new();

        [BindProperty(Name = "vendorId", SupportsGet = true)]
        public int VendorId { get; set; }

        [BindProperty(Name = "salesId", SupportsGet = true)]
        public int SalesId { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
                return companyId;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/VendorReceivables_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/VendorReceivables_Production");

            await EnsureDatabaseSchema();
            await LoadVendors();
            await LoadPaymentModes();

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
            while (await rdr.ReadAsync())
            {
                Vendors.Add(new SelectListItem { Value = rdr.GetInt32(0).ToString(), Text = rdr.GetString(1) });
            }
        }

        private async Task LoadPaymentModes()
        {
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"SELECT paymentid, paymentmode FROM tblpaymentmode ORDER BY paymentmode";
            await using var cmd = new NpgsqlCommand(sql, con);
            await using var rdr = await cmd.ExecuteReaderAsync();
            while (await rdr.ReadAsync())
            {
                PaymentModes.Add(new SelectListItem { Value = rdr.GetInt32(0).ToString(), Text = rdr.GetString(1) });
            }
        }

        public async Task<JsonResult> OnGetPendingBillsAsync(int vendorId)
        {
            var list = new List<object>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || vendorId == 0) return new JsonResult(list);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT salesid, billno, to_char(billdate, 'YYYY-MM-DD'), total, COALESCE(paidamount, 0), balanceamount
                    FROM tblvendorsales
                    WHERE ""CompanyId"" = @cid 
                      AND vendorid = @vid
                      AND paymode = 'Credit'
                      AND balanceamount > 0
                    ORDER BY billdate ASC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);
                cmd.Parameters.AddWithValue("@vid", vendorId);

                await using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    list.Add(new
                    {
                        salesId = rdr.GetInt32(0),
                        billNo = rdr.IsDBNull(1) ? "" : rdr.GetString(1),
                        billDate = rdr.GetString(2),
                        total = rdr.GetDecimal(3),
                        paid = rdr.GetDecimal(4),
                        pending = rdr.GetDecimal(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching pending bills for vendor {VendorId}", vendorId);
            }
            return new JsonResult(list);
        }

        public async Task<JsonResult> OnPostSavePaymentAsync([FromBody] VendorPaymentRequest model)
        {
            if (!await _permissionService.CanAddAsync(User, "/VendorReceivables_Production"))
            {
                return new JsonResult(new { success = false, message = "Access Denied" });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Invalid Session" });

            if (model == null || model.Bills == null || !model.Bills.Any())
                return new JsonResult(new { success = false, message = "No bills selected" });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var trans = await con.BeginTransactionAsync();

            try
            {
                decimal totalPaid = model.Bills.Sum(x => x.PayAmount);

                const string sqlHead = @"
                    INSERT INTO tblvendorpayment_receival (paymentdate, vendorid, paymodeid, amount, refno, remarks, ""CompanyId"", ""CreatedBy"")
                    VALUES (@dt, @vid, @mode, @amt, @ref, @rem, @cid, @user)
                    RETURNING paymentid";

                int paymentId = 0;
                await using (var cmd = new NpgsqlCommand(sqlHead, con, trans))
                {
                    cmd.Parameters.AddWithValue("@dt", NpgsqlDbType.Date, DateTime.Parse(model.PaymentDate));
                    cmd.Parameters.AddWithValue("@vid", model.VendorId);
                    cmd.Parameters.AddWithValue("@mode", model.PayModeId);
                    cmd.Parameters.AddWithValue("@amt", totalPaid);
                    cmd.Parameters.AddWithValue("@ref", (object)model.RefNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@rem", (object)model.Remarks ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    cmd.Parameters.AddWithValue("@user", User.Identity.Name ?? "System");
                    paymentId = (int)await cmd.ExecuteScalarAsync();
                }

                foreach (var bill in model.Bills)
                {
                    if (bill.PayAmount <= 0) continue;

                    const string sqlDet = @"INSERT INTO tblvendorpayment_receival_details (paymentid, salesid, receivedamount) VALUES (@pid, @sid, @amt)";
                    await using (var cmd = new NpgsqlCommand(sqlDet, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@pid", paymentId);
                        cmd.Parameters.AddWithValue("@sid", bill.SalesId);
                        cmd.Parameters.AddWithValue("@amt", bill.PayAmount);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    const string sqlUpd = @"
                        UPDATE tblvendorsales
                        SET paidamount = COALESCE(paidamount, 0) + @amt,
                            balanceamount = balanceamount - @amt,
                            status = CASE 
                                WHEN (balanceamount - @amt) <= 0 THEN 'Fully Settled'
                                ELSE 'Partially Paid'
                            END
                        WHERE salesid = @id AND ""CompanyId"" = @cid";

                    await using (var cmd = new NpgsqlCommand(sqlUpd, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@amt", bill.PayAmount);
                        cmd.Parameters.AddWithValue("@id", bill.SalesId);
                        cmd.Parameters.AddWithValue("@cid", companyId);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                await trans.CommitAsync();
                return new JsonResult(new { success = true, message = "Payment saved successfully" });
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error saving vendor payment");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }

        private async Task EnsureDatabaseSchema()
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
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
                    );";
                await using var cmd = new NpgsqlCommand(sql, con);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking schema in VendorPaymentEntry");
            }
        }
    }

    public class VendorPaymentRequest
    {
        [JsonPropertyName("VendorId")]
        public int VendorId { get; set; }
        [JsonPropertyName("PaymentDate")]
        public string PaymentDate { get; set; }
        [JsonPropertyName("PayModeId")]
        public int PayModeId { get; set; }
        [JsonPropertyName("RefNo")]
        public string RefNo { get; set; }
        [JsonPropertyName("Remarks")]
        public string Remarks { get; set; }
        [JsonPropertyName("Bills")]
        public List<VendorPaymentBillItem> Bills { get; set; }
    }

    public class VendorPaymentBillItem
    {
        [JsonPropertyName("SalesId")]
        public int SalesId { get; set; }
        [JsonPropertyName("PayAmount")]
        public decimal PayAmount { get; set; }
    }
}
