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
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json.Serialization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class SupplierPaymentAccModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<SupplierPaymentAccModel> _logger;

        public SupplierPaymentAccModel(IConfiguration configuration, IPermissionService permissionService, ITenantAccessor tenantAccessor, ILogger<SupplierPaymentAccModel> logger)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
            _tenantAccessor = tenantAccessor;
            _logger = logger;
        }

        public bool CanView { get; set; }
        
        // Dropdowns
        public List<object> PaymentModeList { get; set; } = new();
        public List<SelectListItem> StoreList { get; set; } = new();

        private async Task LoadStores()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                string sql = "SELECT storeid, storename FROM tblstore WHERE companyid = @cid ORDER BY storename";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", _tenantAccessor.Current?.CompanyId ?? Guid.Empty);
                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    StoreList.Add(new SelectListItem { Value = rdr.GetGuid(0).ToString(), Text = rdr.GetString(1) });
                }
            }
            catch { }
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            CanView = await _permissionService.CanViewAsync(User, "/SupplierPayment_Acc");
            if (!CanView)
            {
                // Temporary allow if they have Purchase access, while permission entry is added
                if (!await _permissionService.CanViewAsync(User, "/Dashboard_Purchase") && !await _permissionService.CanViewAsync(User, "/Purchase_Store"))
                {
                    return RedirectToPage("/AccessDenied");
                }
            }

            await EnsureDatabaseSchema();
            await LoadPaymentModes();
            await LoadStores();

            return Page();
        }

        // Schema Migration (Lazy)
        private async Task EnsureDatabaseSchema()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Create Header Table
                string sql1 = @"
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
                    );";
                using (var cmd = new NpgsqlCommand(sql1, con)) await cmd.ExecuteNonQueryAsync();

                // 2. Create Details Table
                string sql2 = @"
                    CREATE TABLE IF NOT EXISTS tblsupplierpayment_details (
                        id SERIAL PRIMARY KEY,
                        paymentid INT NOT NULL,
                        purchaseid INT NOT NULL,
                        paidamount NUMERIC(18,2) DEFAULT 0,
                        CONSTRAINT fk_payment FOREIGN KEY(paymentid) REFERENCES tblsupplierpayment(paymentid)
                    );";
                using (var cmd = new NpgsqlCommand(sql2, con)) await cmd.ExecuteNonQueryAsync();

                // 3. Alter Purchase Table (Add Columns)
                // We use DO block to avoid error if column exists
                string sql3 = @"
                    DO $$ 
                    BEGIN 
                        BEGIN
                            ALTER TABLE tblkitchenpurchase_prodcntrl ADD COLUMN ""PaidAmount"" NUMERIC(18,2) DEFAULT 0;
                        EXCEPTION
                            WHEN duplicate_column THEN RAISE NOTICE 'column PaidAmount already exists in tblkitchenpurchase_prodcntrl.';
                        END;
                        BEGIN
                            ALTER TABLE tblkitchenpurchase_prodcntrl ADD COLUMN ""PaymentStatus"" VARCHAR(50) DEFAULT 'Open';
                        EXCEPTION
                            WHEN duplicate_column THEN RAISE NOTICE 'column PaymentStatus already exists in tblkitchenpurchase_prodcntrl.';
                        END;
                    END $$;";
                using (var cmd = new NpgsqlCommand(sql3, con)) await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error ensuring database schema for Supplier Payment");
            }
        }

        private async Task LoadPaymentModes()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                string sql = "SELECT paymentid, paymentmode FROM tblpaymentmode WHERE \"CompanyId\" = @cid ORDER BY paymentmode";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", _tenantAccessor.Current?.CompanyId ?? Guid.Empty);
                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    PaymentModeList.Add(new { id = rdr.GetInt32(0), name = rdr.GetString(1) });
                }
            }
            catch { }
        }

        public async Task<JsonResult> OnGetSuppliersAsync()
        {
             var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
             if (companyId == Guid.Empty) return new JsonResult(new List<object>());

             using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();
             
             string sql = @"SELECT contactid, companyname FROM tblcontactmaster WHERE ""CompanyId"" = @cid AND contacttypeid = 2 AND isactive='Y' ORDER BY companyname";
             var list = new List<object>();
             
             using(var cmd = new NpgsqlCommand(sql, con))
             {
                 cmd.Parameters.AddWithValue("@cid", companyId);
                 using(var rdr = await cmd.ExecuteReaderAsync())
                 {
                     while(await rdr.ReadAsync())
                     {
                         list.Add(new { id = rdr.GetInt32(0), name = rdr.GetString(1) });
                     }
                 }
             }
             return new JsonResult(list);
         }

        public async Task<JsonResult> OnGetPendingBillsAsync(int supplierId, Guid? storeId)
        {
            var list = new List<object>();

            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty) companyId = GetCompanyId(); // Fallback to Claim
            
            if (companyId == Guid.Empty || supplierId == 0) return new JsonResult(list);

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Select bills where Total > PaidAmount (or PaidAmount is null)
                // Also ensure we handle the case where correct PaidAmount data might be missing for old bills (assume 0 if null)
                string storeCond = storeId.HasValue && storeId.Value != Guid.Empty ? " AND storeid = @storeId " : "";

                string sql = $@"
                    SELECT ""purchaseId"", ""BillNo"", to_char(""BillDate"", 'YYYY-MM-DD'), ""Total""::numeric, COALESCE(""PaidAmount"", 0)
                    FROM tblkitchenpurchase_prodcntrl
                    WHERE ""CompanyId"" = @cid 
                      AND ""SupplierId"" = @sid
                      {storeCond}
                      AND ""Paymode"" = (SELECT paymentid FROM tblpaymentmode WHERE paymentmode='Credit' AND ""CompanyId""=@cid LIMIT 1)
                      AND ""Total""::numeric > COALESCE(""PaidAmount"", 0)
                    ORDER BY ""BillDate"" ASC
                    LIMIT 100";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);
                cmd.Parameters.AddWithValue("@sid", supplierId);
                if (storeId.HasValue && storeId.Value != Guid.Empty)
                {
                    cmd.Parameters.AddWithValue("@storeId", storeId.Value);
                }

                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    var total = Convert.ToDouble(rdr.GetValue(3));
                    var paid = Convert.ToDouble(rdr.GetValue(4));
                    var pending = total - paid;

                    if (pending > 0)
                    {
                        list.Add(new
                        {
                            purchaseId = rdr.GetInt32(0),
                            billNo = rdr.IsDBNull(1) ? "" : rdr.GetValue(1).ToString(), // robust cast
                            billDate = rdr.GetString(2),
                            total = total,
                            paid = paid,
                            pending = pending
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching pending bills");
            }
            return new JsonResult(list);
        }



        public async Task<JsonResult> OnPostSavePaymentAsync([FromBody] SupplierPaymentRequest model)
        {
            if (!ModelState.IsValid)
            {
                var errors = string.Join("; ", ModelState.Values
                                    .SelectMany(x => x.Errors)
                                    .Select(x => x.ErrorMessage + " " + x.Exception?.Message));
                _logger.LogError("SupplierPayment Validation Failed: " + errors);
                return new JsonResult(new { success = false, message = "Validation Failed: " + errors });
            }

            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            var tenantId = _tenantAccessor.Current?.Id ?? Guid.Empty;
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Session Invalid" });
            if (model == null || model.Bills == null || !model.Bills.Any()) return new JsonResult(new { success = false, message = "No bills selected" });

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var trans = await con.BeginTransactionAsync();

            try
            {
                // 1. Insert Payment Header
                string sqlHead = @"
                    INSERT INTO tblsupplierpayment (paymentdate, supplierid, paymodeid, amount, refno, remarks, ""CompanyId"", ""TenantId"", ""CreatedBy"")
                    VALUES (@dt, @sid, @mode, @amt, @ref, @rem, @cid, @tid, @user)
                    RETURNING paymentid";
                
                int paymentId = 0;
                double totalPaid = model.Bills.Sum(x => x.PayAmount);

                using (var cmd = new NpgsqlCommand(sqlHead, con, trans))
                {
                    cmd.Parameters.AddWithValue("@dt", NpgsqlDbType.Date, DateTime.Parse(model.PaymentDate));
                    cmd.Parameters.AddWithValue("@sid", model.SupplierId);
                    cmd.Parameters.AddWithValue("@mode", model.PayModeId);
                    cmd.Parameters.AddWithValue("@amt", totalPaid);
                    cmd.Parameters.AddWithValue("@ref", (object)model.RefNo ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@rem", (object)model.Remarks ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    cmd.Parameters.AddWithValue("@tid", tenantId);
                    cmd.Parameters.AddWithValue("@user", User.Identity.Name ?? "System");
                    
                    paymentId = (int)await cmd.ExecuteScalarAsync();
                }

                // 2. Process Bills
                foreach (var bill in model.Bills)
                {
                    if (bill.PayAmount <= 0) continue;

                    // A. Insert Details
                    string sqlDet = @"INSERT INTO tblsupplierpayment_details (paymentid, purchaseid, paidamount) VALUES (@pid, @purid, @amt)";
                    using (var cmd = new NpgsqlCommand(sqlDet, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@pid", paymentId);
                        cmd.Parameters.AddWithValue("@purid", bill.PurchaseId);
                        cmd.Parameters.AddWithValue("@amt", bill.PayAmount);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // B. Update Bill Header (PaidAmount, Status)
                    string sqlUpd = @"
                        UPDATE tblkitchenpurchase_prodcntrl
                        SET ""PaidAmount"" = COALESCE(""PaidAmount"", 0) + @amt,
                            ""PaymentStatus"" = CASE 
                                WHEN (COALESCE(""PaidAmount"", 0) + @amt) >= ""Total""::numeric THEN 'Closed'
                                ELSE 'Partially Paid'
                            END
                        WHERE ""purchaseId"" = @id";
                    
                    using (var cmd = new NpgsqlCommand(sqlUpd, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@amt", bill.PayAmount);
                        cmd.Parameters.AddWithValue("@id", bill.PurchaseId);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                await trans.CommitAsync();
                return new JsonResult(new { success = true, message = "Payment Recorded Successfully" });
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error saving payment");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }

    }

    public class SupplierPaymentRequest
    {
        [JsonPropertyName("SupplierId")]
        public int SupplierId { get; set; }

        [JsonPropertyName("PaymentDate")]
        public string PaymentDate { get; set; }

        [JsonPropertyName("PayModeId")]
        public int PayModeId { get; set; }

        [JsonPropertyName("RefNo")]
        public string RefNo { get; set; }

        [JsonPropertyName("Remarks")]
        public string Remarks { get; set; }

        [JsonPropertyName("Bills")]
        public List<SupplierPaymentBillItem> Bills { get; set; }
    }

    public class SupplierPaymentBillItem
    {
        [JsonPropertyName("PurchaseId")]
        public int PurchaseId { get; set; }

        [JsonPropertyName("PayAmount")]
        public double PayAmount { get; set; }
    }
}
