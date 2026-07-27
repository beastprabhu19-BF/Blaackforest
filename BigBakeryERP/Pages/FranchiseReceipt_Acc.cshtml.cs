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

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class FranchiseReceiptAccModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<FranchiseReceiptAccModel> _logger;

        public FranchiseReceiptAccModel(IConfiguration configuration, IPermissionService permissionService, ITenantAccessor tenantAccessor, ILogger<FranchiseReceiptAccModel> logger)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
            _tenantAccessor = tenantAccessor;
            _logger = logger;
        }

        public List<BranchDropdownModel> Branches { get; set; } = new();
        public string NextReceiptNo { get; set; } = "";
        public List<PaymentModeDto> PaymentModes { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            await EnsureDatabaseSchema();

            // Load branches
            await LoadBranchesAsync();

            // Load payment modes
            await LoadPaymentModesAsync();

            // Generate next receipt number
            NextReceiptNo = await GenerateReceiptNoAsync();

            return Page();
        }

        public async Task<JsonResult> OnGetPendingBillsAsync(Guid branchTenantId)
        {
            var list = new List<object>();
            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty || branchTenantId == Guid.Empty)
            {
                return new JsonResult(list);
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT bill_id, bill_no, to_char(bill_date, 'YYYY-MM-DD'), amount, paid_amount, balance_amount
                    FROM public.tblfranchisebill
                    WHERE branch_tenant_id = @branch_tenant_id 
                      AND company_id = @company_id 
                      AND status = 'Active' 
                      AND balance_amount > 0
                    ORDER BY bill_date ASC";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@branch_tenant_id", branchTenantId);
                cmd.Parameters.AddWithValue("@company_id", companyId);

                using var rdr = await cmd.ExecuteReaderAsync();
                int sno = 1;
                while (await rdr.ReadAsync())
                {
                    list.Add(new
                    {
                        sNo = sno++,
                        billId = rdr.GetInt32(0),
                        billNo = rdr.GetString(1),
                        dcNo = "OP",
                        billDate = rdr.GetString(2),
                        billAmount = rdr.GetDecimal(3),
                        paidAmount = rdr.GetDecimal(4),
                        returnAmount = 0.00,
                        creditNote = 0.00,
                        balanceAmount = rdr.GetDecimal(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching pending franchise bills");
            }

            return new JsonResult(list);
        }

        public async Task<JsonResult> OnPostProcessReceiptAsync([FromBody] FranchiseReceiptRequest model)
        {
            if (model == null || model.Bills == null || !model.Bills.Any())
            {
                return new JsonResult(new { success = false, message = "No payment details selected." });
            }

            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session Invalid" });
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var trans = await con.BeginTransactionAsync();

            try
            {
                // Re-generate to prevent race conditions or duplicates
                string finalReceiptNo = await GenerateReceiptNoAsync();

                // 1. Insert Header
                string sqlHead = @"
                    INSERT INTO public.tblfranchise_receipt (
                        receipt_no, receipt_date, branch_tenant_id, paid_amount, close_discount, bank_name, pay_mode, cheque_date, cheque_utr, remarks, ""CompanyId"", ""CreatedBy""
                    ) VALUES (
                        @receipt_no, @receipt_date, @branch_tenant_id, @paid_amount, @close_discount, @bank_name, @pay_mode, @cheque_date, @cheque_utr, @remarks, @company_id, @created_by
                    ) RETURNING receipt_id";

                int receiptId = 0;
                using (var cmd = new NpgsqlCommand(sqlHead, con, trans))
                {
                    cmd.Parameters.AddWithValue("@receipt_no", finalReceiptNo);
                    cmd.Parameters.AddWithValue("@receipt_date", model.ReceiptDate);
                    cmd.Parameters.AddWithValue("@branch_tenant_id", model.BranchTenantId);
                    cmd.Parameters.AddWithValue("@paid_amount", model.TotalPaidAmount);
                    cmd.Parameters.AddWithValue("@close_discount", model.TotalCloseDiscount);
                    cmd.Parameters.AddWithValue("@bank_name", (object?)model.BankName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@pay_mode", model.PayMode);
                    cmd.Parameters.AddWithValue("@cheque_date", (object?)model.ChequeDate ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@cheque_utr", (object?)model.ChequeUtr ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@remarks", (object?)model.Remarks ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@company_id", companyId);
                    cmd.Parameters.AddWithValue("@created_by", User.FindFirst("UserName")?.Value ?? "System");

                    receiptId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                }

                // 2. Insert Details & Update Bill Balances
                foreach (var bill in model.Bills)
                {
                    if (bill.ReceivedAmount <= 0 && bill.CloseDiscount <= 0) continue;

                    // Insert detail record
                    string sqlDetail = @"
                        INSERT INTO public.tbltransfranchise_receipt (
                            receipt_id, bill_id, received_amount, close_discount, narration
                        ) VALUES (
                            @receipt_id, @bill_id, @received_amount, @close_discount, @narration
                        )";

                    using (var cmd = new NpgsqlCommand(sqlDetail, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@receipt_id", receiptId);
                        cmd.Parameters.AddWithValue("@bill_id", bill.BillId);
                        cmd.Parameters.AddWithValue("@received_amount", bill.ReceivedAmount);
                        cmd.Parameters.AddWithValue("@close_discount", bill.CloseDiscount);
                        cmd.Parameters.AddWithValue("@narration", (object?)bill.Narration ?? DBNull.Value);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    // Update bill paid/balance amounts
                    string sqlUpdateBill = @"
                        UPDATE public.tblfranchisebill
                        SET paid_amount = paid_amount + @received_amount + @close_discount,
                            balance_amount = balance_amount - @received_amount - @close_discount
                        WHERE bill_id = @bill_id";

                    using (var cmd = new NpgsqlCommand(sqlUpdateBill, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@received_amount", bill.ReceivedAmount);
                        cmd.Parameters.AddWithValue("@close_discount", bill.CloseDiscount);
                        cmd.Parameters.AddWithValue("@bill_id", bill.BillId);

                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                await trans.CommitAsync();
                return new JsonResult(new { success = true, message = "Receipt processed successfully. Receipt No: " + finalReceiptNo });
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error processing franchise invoice receipt");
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

        private async Task<string> GenerateReceiptNoAsync()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"SELECT COALESCE(MAX(receipt_id), 0) FROM public.tblfranchise_receipt";
                using var cmd = new NpgsqlCommand(sql, con);
                int maxId = Convert.ToInt32(await cmd.ExecuteScalarAsync());

                return (maxId + 1).ToString();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating receipt number");
                return "1";
            }
        }

        private async Task EnsureDatabaseSchema()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string schemaSql = @"
                    CREATE TABLE IF NOT EXISTS public.tblfranchise_receipt (
                        receipt_id SERIAL PRIMARY KEY,
                        receipt_no VARCHAR(50) NOT NULL,
                        receipt_date DATE NOT NULL,
                        branch_tenant_id UUID NOT NULL,
                        paid_amount NUMERIC(18,2) DEFAULT 0,
                        close_discount NUMERIC(18,2) DEFAULT 0,
                        bank_name VARCHAR(100),
                        pay_mode VARCHAR(50),
                        cheque_date DATE,
                        cheque_utr VARCHAR(100),
                        remarks TEXT,
                        ""CompanyId"" UUID,
                        ""CreatedBy"" VARCHAR(100),
                        ""CreatedDate"" TIMESTAMP DEFAULT NOW()
                    );

                    CREATE TABLE IF NOT EXISTS public.tbltransfranchise_receipt (
                        id SERIAL PRIMARY KEY,
                        receipt_id INT NOT NULL,
                        bill_id INT NOT NULL,
                        received_amount NUMERIC(18,2) DEFAULT 0,
                        close_discount NUMERIC(18,2) DEFAULT 0,
                        narration TEXT,
                        CONSTRAINT fk_franchise_receipt FOREIGN KEY(receipt_id) REFERENCES public.tblfranchise_receipt(receipt_id) ON DELETE CASCADE
                    );";

                using var cmd = new NpgsqlCommand(schemaSql, con);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error executing self-healing schema DDL for receipts");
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
            }
        }

        public class PaymentModeDto
        {
            public int PaymentId { get; set; }
            public string PaymentModeName { get; set; } = "";
        }
    }

    public class FranchiseReceiptRequest
    {
        public string ReceiptNo { get; set; } = "";
        public DateTime ReceiptDate { get; set; }
        public Guid BranchTenantId { get; set; }
        public decimal TotalPaidAmount { get; set; }
        public decimal TotalCloseDiscount { get; set; }
        public string? BankName { get; set; }
        public string PayMode { get; set; } = "";
        public DateTime? ChequeDate { get; set; }
        public string? ChequeUtr { get; set; }
        public string? Remarks { get; set; }
        public List<FranchiseReceiptBillInput> Bills { get; set; } = new();
    }

    public class FranchiseReceiptBillInput
    {
        public int BillId { get; set; }
        public decimal ReceivedAmount { get; set; }
        public decimal CloseDiscount { get; set; }
        public string? Narration { get; set; }
    }
}
