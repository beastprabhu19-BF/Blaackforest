using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json.Serialization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class FranchiseSaleEntryAccModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<FranchiseSaleEntryAccModel> _logger;

        public FranchiseSaleEntryAccModel(IConfiguration configuration, IPermissionService permissionService, ITenantAccessor tenantAccessor, ILogger<FranchiseSaleEntryAccModel> logger)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
            _tenantAccessor = tenantAccessor;
            _logger = logger;
        }

        public List<BranchDropdownModel> Branches { get; set; } = new();
        public List<FranchiseBillViewModel> FranchiseBills { get; set; } = new();
        public List<PaymentModeDto> PaymentModes { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            await EnsureDatabaseSchema();

            // Load branches
            await LoadBranchesAsync();

            // Load existing opening bills
            await LoadOpeningBillsAsync();

            // Load payment modes
            await LoadPaymentModesAsync();

            return Page();
        }

        public async Task<IActionResult> OnGetDeleteAsync(int id)
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty) return RedirectToPage();

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Delete only if it belongs to this company
                string sql = "DELETE FROM public.tblfranchisebill WHERE bill_id = @id AND company_id = @cid";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@id", id);
                cmd.Parameters.AddWithValue("@cid", companyId);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting franchise bill " + id);
            }

            return RedirectToPage();
        }

        public async Task<JsonResult> OnPostSaveBillsAsync([FromBody] List<FranchiseBillInputModel> bills)
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session Invalid" });
            }

            if (bills == null || !bills.Any())
            {
                return new JsonResult(new { success = false, message = "No bills provided" });
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                foreach (var bill in bills)
                {
                    string sql = @"
                        INSERT INTO public.tblfranchisebill (
                            branch_tenant_id, company_id, bill_no, bill_date, amount, remarks, payment_type, op_type, paid_amount, balance_amount
                        ) VALUES (
                            @branch_tenant_id, @company_id, @bill_no, @bill_date, @amount, @remarks, @payment_type, @op_type, 0, @amount
                        )";

                    using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@branch_tenant_id", bill.BranchTenantId);
                    cmd.Parameters.AddWithValue("@company_id", companyId);
                    cmd.Parameters.AddWithValue("@bill_no", bill.BillNo ?? "");
                    cmd.Parameters.AddWithValue("@bill_date", bill.BillDate);
                    cmd.Parameters.AddWithValue("@amount", bill.Amount);
                    cmd.Parameters.AddWithValue("@remarks", bill.Remarks ?? "");
                    cmd.Parameters.AddWithValue("@payment_type", bill.PaymentType ?? "Credit");
                    cmd.Parameters.AddWithValue("@op_type", bill.OpType ?? "From Invoice");

                    await cmd.ExecuteNonQueryAsync();
                }

                return new JsonResult(new { success = true, message = "Bills saved successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving opening bills");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        private async Task LoadBranchesAsync()
        {
            Branches.Clear();
            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Select branches for current company
                string sql = @"
                    SELECT ""TenantId"", ""BranchName"" 
                    FROM public.tblbranchmaster 
                    WHERE ""CompanyId"" = @cid 
                    ORDER BY ""BranchName""";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);

                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    Branches.Add(new BranchDropdownModel
                    {
                        TenantId = rdr.GetGuid(0),
                        BranchName = rdr.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches");
            }
        }

        private async Task LoadOpeningBillsAsync()
        {
            FranchiseBills.Clear();
            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT fb.bill_id, bm.""BranchName"", fb.bill_no, fb.bill_date, fb.amount, fb.remarks, fb.created_at, fb.paid_amount, fb.balance_amount
                    FROM public.tblfranchisebill fb
                    JOIN public.tblbranchmaster bm ON fb.branch_tenant_id = bm.""TenantId""
                    WHERE fb.company_id = @cid
                    ORDER BY fb.created_at DESC";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);

                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    FranchiseBills.Add(new FranchiseBillViewModel
                    {
                        BillId = rdr.GetInt32(0),
                        BranchName = rdr.GetString(1),
                        BillNo = rdr.GetString(2),
                        BillDate = rdr.GetDateTime(3),
                        Amount = rdr.GetDecimal(4),
                        Remarks = rdr.IsDBNull(5) ? "" : rdr.GetString(5),
                        CreatedAt = rdr.GetDateTime(6),
                        PaidAmount = rdr.GetDecimal(7),
                        BalanceAmount = rdr.GetDecimal(8)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading opening bills");
            }
        }

        private async Task EnsureDatabaseSchema()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    CREATE TABLE IF NOT EXISTS public.tblfranchisebill (
                        bill_id SERIAL PRIMARY KEY,
                        branch_tenant_id UUID NOT NULL,
                        company_id UUID NOT NULL,
                        bill_no VARCHAR(100) NOT NULL,
                        bill_date DATE NOT NULL,
                        amount NUMERIC(18,2) NOT NULL DEFAULT 0,
                        remarks TEXT,
                        payment_type VARCHAR(50) DEFAULT 'Credit',
                        op_type VARCHAR(50) DEFAULT 'From Invoice',
                        created_at TIMESTAMP DEFAULT NOW(),
                        paid_amount NUMERIC(18,2) DEFAULT 0,
                        balance_amount NUMERIC(18,2) DEFAULT 0,
                        entry_date DATE DEFAULT CURRENT_DATE,
                        status VARCHAR(50) DEFAULT 'Active'
                    );";

                using var cmd = new NpgsqlCommand(sql, con);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error executing self-healing schema DDL");
            }
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        private async Task LoadPaymentModesAsync()
        {
            PaymentModes.Clear();
            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT paymentid, paymentmode 
                    FROM public.tblpaymentmode 
                    WHERE ""CompanyId"" = @cid 
                    ORDER BY paymentmode";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);

                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    PaymentModes.Add(new PaymentModeDto
                    {
                        PaymentId = rdr.GetInt32(0),
                        PaymentModeName = rdr.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading payment modes from tblpaymentmode");
            }

            if (PaymentModes.Count == 0)
            {
                PaymentModes.Add(new PaymentModeDto { PaymentId = 1, PaymentModeName = "Cash" });
                PaymentModes.Add(new PaymentModeDto { PaymentId = 2, PaymentModeName = "Bank/Online" });
                PaymentModes.Add(new PaymentModeDto { PaymentId = 3, PaymentModeName = "Cheque" });
                PaymentModes.Add(new PaymentModeDto { PaymentId = 4, PaymentModeName = "Card" });
                PaymentModes.Add(new PaymentModeDto { PaymentId = 5, PaymentModeName = "Credit" });
                PaymentModes.Add(new PaymentModeDto { PaymentId = 6, PaymentModeName = "Debit" });
            }
        }

        public class PaymentModeDto
        {
            public int PaymentId { get; set; }
            public string PaymentModeName { get; set; } = "";
        }
    }

    public class BranchDropdownModel
    {
        public Guid TenantId { get; set; }
        public string BranchName { get; set; } = "";
    }

    public class FranchiseBillViewModel
    {
        public int BillId { get; set; }
        public string BranchName { get; set; } = "";
        public string BillNo { get; set; } = "";
        public DateTime BillDate { get; set; }
        public decimal Amount { get; set; }
        public string Remarks { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public decimal PaidAmount { get; set; }
        public decimal BalanceAmount { get; set; }
    }

    public class FranchiseBillInputModel
    {
        public Guid BranchTenantId { get; set; }
        public string? BillNo { get; set; }
        public DateTime BillDate { get; set; }
        public decimal Amount { get; set; }
        public string? Remarks { get; set; }
        public string? PaymentType { get; set; }
        public string? OpType { get; set; }
    }
}
