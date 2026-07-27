using System;
using Microsoft.AspNetCore.Authorization;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Services;
using System.Text.Json.Serialization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class SupplierPaymentListAccModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<SupplierPaymentListAccModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public SupplierPaymentListAccModel(IConfiguration configuration, ILogger<SupplierPaymentListAccModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<PaymentRecord> Payments { get; set; } = new List<PaymentRecord>();
        public bool CanDelete { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/SupplierPaymentList_Acc"))
            {
                return RedirectToPage("/AccessDenied");
            }
            // CanDelete = await _permissionService.CanDeleteAsync(User, "/SupplierPaymentList_Acc");
            CanDelete = true;

            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty) return Page();

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 0. Ensure Schema (Just in case)
                string initSql = @"
                    CREATE TABLE IF NOT EXISTS tblsupplierpayment (
                        paymentid SERIAL PRIMARY KEY,
                        paymentdate DATE NOT NULL,
                        supplierid INT NOT NULL,
                        paymodeid INT,
                        amount NUMERIC(18,2) DEFAULT 0,
                        refno VARCHAR(100),
                        remarks TEXT,
                        ""CompanyId"" UUID,
                        ""TenantId"" UUID,
                        ""CreatedBy"" VARCHAR(100),
                        ""CreatedDate"" TIMESTAMP DEFAULT NOW()
                    );
                    CREATE TABLE IF NOT EXISTS tblsupplierpayment_details (
                        id SERIAL PRIMARY KEY,
                        paymentid INT NOT NULL,
                        purchaseid INT NOT NULL,
                        paidamount NUMERIC(18,2) DEFAULT 0
                    );";
                using (var cmdInit = new NpgsqlCommand(initSql, con)) await cmdInit.ExecuteNonQueryAsync();



                // 2. Fetch Data
                string sql = @"
                    SELECT 
                        p.paymentid, 
                        p.paymentdate, 
                        c.companyname, 
                        m.paymentmode, 
                        p.amount, 
                        p.refno, 
                        p.remarks,
                        p.""CreatedDate""
                    FROM tblsupplierpayment p
                    LEFT JOIN tblcontactmaster c ON p.supplierid = c.contactid
                    LEFT JOIN tblpaymentmode m ON p.paymodeid = m.paymentid
                    WHERE p.""CompanyId"" = @CompanyId
                    ORDER BY p.paymentdate DESC
                    LIMIT 200";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    Payments.Add(new PaymentRecord
                    {
                        Id = rdr.GetInt32(0),
                        Date = rdr.GetDateTime(1),
                        SupplierName = rdr.IsDBNull(2) ? "Unknown" : rdr.GetString(2),
                        PayMode = rdr.IsDBNull(3) ? "-" : rdr.GetString(3),
                        Amount = (double)rdr.GetDecimal(4),
                        RefNo = rdr.IsDBNull(5) ? "" : rdr.GetString(5),
                        Remarks = rdr.IsDBNull(6) ? "" : rdr.GetString(6)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading payment list");

            }

            return Page();
        }





        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty || id <= 0) return new JsonResult(new { success = false, message = "Invalid Request" });

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var trans = await con.BeginTransactionAsync();

            try
            {
                // 1. Fetch Details to Revert Balances
                // We need: purchaseid, paidamount for each detail row
                var details = new List<(int PurchaseId, decimal PaidAmount)>();
                string sqlDetails = "SELECT purchaseid, paidamount FROM tblsupplierpayment_details WHERE paymentid = @pid";
                using (var cmdD = new NpgsqlCommand(sqlDetails, con, trans))
                {
                    cmdD.Parameters.AddWithValue("@pid", id);
                    using var rdr = await cmdD.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        details.Add((rdr.GetInt32(0), rdr.GetDecimal(1)));
                    }
                }

                // 2. Revert Balances
                foreach (var (pid, amount) in details)
                {
                    // Update Purchase Table: Reduce PaidAmount
                    // Check if new PaidAmount < Total, set Status = 'Partially Paid' or 'Pending' (if 0)
                    string sqlUpd = @"
                        UPDATE tblkitchenpurchase_prodcntrl 
                        SET ""PaidAmount"" = (COALESCE(""PaidAmount""::numeric, 0) - @amt)::money,
                            ""PaymentStatus"" = CASE 
                                WHEN (COALESCE(""PaidAmount""::numeric, 0) - @amt) <= 0 THEN 'Pending'
                                WHEN (COALESCE(""PaidAmount""::numeric, 0) - @amt) < ""Total""::numeric THEN 'Partially Paid'
                                ELSE 'Closed'
                            END
                        WHERE ""purchaseId"" = @pId AND ""CompanyId"" = @cid";

                    using var cmdU = new NpgsqlCommand(sqlUpd, con, trans);
                    cmdU.Parameters.AddWithValue("@amt", amount);
                    cmdU.Parameters.AddWithValue("@pId", pid);
                    cmdU.Parameters.AddWithValue("@cid", companyId);
                    await cmdU.ExecuteNonQueryAsync();
                }

                // 3. Delete Details
                string sqlDelD = "DELETE FROM tblsupplierpayment_details WHERE paymentid = @pid";
                using (var cmdDelD = new NpgsqlCommand(sqlDelD, con, trans))
                {
                    cmdDelD.Parameters.AddWithValue("@pid", id);
                    await cmdDelD.ExecuteNonQueryAsync();
                }

                // 4. Delete Header
                string sqlDelH = "DELETE FROM tblsupplierpayment WHERE paymentid = @pid AND \"CompanyId\" = @cid";
                using (var cmdDelH = new NpgsqlCommand(sqlDelH, con, trans))
                {
                    cmdDelH.Parameters.AddWithValue("@pid", id);
                    cmdDelH.Parameters.AddWithValue("@cid", companyId);
                    await cmdDelH.ExecuteNonQueryAsync();
                }

                await trans.CommitAsync();
                return new JsonResult(new { success = true, message = "Payment deleted and balances reverted." });
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error deleting payment");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }

        public class PaymentRecord
        {
            public int Id { get; set; }
            public DateTime Date { get; set; }
            public string SupplierName { get; set; }
            public string PayMode { get; set; }
            public double Amount { get; set; }
            public string RefNo { get; set; }
            public string Remarks { get; set; }
        }
    }
}
