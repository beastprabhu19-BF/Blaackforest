using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Models;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class KOTBillingModel : PageModel
    {
        private readonly IPermissionService _permissionService;
        private readonly string _conn;
        private readonly ILogger<KOTBillingModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public KOTBillingModel(IPermissionService permissionService, IConfiguration configuration, ILogger<KOTBillingModel> logger, ITenantAccessor tenantAccessor)
        {
            _permissionService = permissionService;
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        public int TableId { get; set; }
        public string TableName { get; set; }
        public string OrderDate { get; set; }

        public List<CategoryItem> Categories { get; set; } = new List<CategoryItem>();
        public List<ItemModel> Items { get; set; } = new List<ItemModel>();
        public List<SelectListItem> Employees { get; set; } = new List<SelectListItem>();
        public List<SelectListItem> SalesTypes { get; set; } = new List<SelectListItem>();
        public List<SelectListItem> PaymentModes { get; set; } = new List<SelectListItem>();
        public string PosAttenderCheck { get; set; } = "No";

        // JSON properties for frontend usage
        public string ItemsJson { get; set; } = "[]";

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }
        
        private Guid GetTenantId()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId != null) return tenantId.Value;

            var tenantIdClaim = User.FindFirst("TenantId");
            if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out Guid tid))
                return tid;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync(int? tableId, string tableName)
        {
            // Permission check
            if (!await _permissionService.CanViewAsync(User, "/KOT_Billing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            TableId = tableId ?? 0;
            TableName = tableName ?? "Unknown Table";
            OrderDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId != Guid.Empty)
            {
                await LoadDataAsync(companyId, tenantId);
            }

            return Page();
        }

        private async Task LoadDataAsync(Guid companyId, Guid tenantId)
        {
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // 0. Load Branch Settings (PosAttenderCheck)
            const string settingsSql = @"SELECT posattendercheck FROM tblbranchsetting WHERE tenantid = @TenantId LIMIT 1";
            using (var cmdSettings = new NpgsqlCommand(settingsSql, con))
            {
                cmdSettings.Parameters.AddWithValue("TenantId", tenantId);
                var obj = await cmdSettings.ExecuteScalarAsync();
                if (obj != null && obj != DBNull.Value) PosAttenderCheck = obj.ToString()!;
            }

            // 1. Load Categories
            using (var cmd = new NpgsqlCommand("SELECT categoryid, category FROM tblcategory WHERE \"CompanyId\" = @CompanyId ORDER BY category", con))
            {
                cmd.Parameters.AddWithValue("CompanyId", companyId);
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        Categories.Add(new CategoryItem
                        {
                            CategoryId = reader.GetInt32(0),
                            CategoryName = reader.GetString(1)
                        });
                    }
                }
            }

            // 2. Load Items (Include items with stock > 0 OR maintenancestock = false)
            const string itemSql = @"
                SELECT i.itemid, i.itemname, i.mrpprice, i.categoryid, COALESCE(CAST(s.quantity AS NUMERIC), 0), COALESCE(i.maintenancestock, false)
                FROM tblitems i
                LEFT JOIN tblstock s ON i.itemid = s.itemid AND s.""TenantId"" = @TenantId
                WHERE i.""CompanyId"" = @CompanyId 
                  AND (COALESCE(i.maintenancestock, false) = false OR COALESCE(CAST(s.quantity AS NUMERIC), 0) > 0)
                ORDER BY i.itemname";

            using (var cmd = new NpgsqlCommand(itemSql, con))
            {
                cmd.Parameters.AddWithValue("CompanyId", companyId);
                cmd.Parameters.AddWithValue("TenantId", tenantId);
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        Items.Add(new ItemModel
                        {
                            ItemId = reader.GetInt32(0),
                            ItemName = reader.GetString(1),
                            Price = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                            CategoryId = reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                            Stock = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4),
                            MaintenanceStock = !reader.IsDBNull(5) && reader.GetBoolean(5)
                        });
                    }
                }
            }
            ItemsJson = System.Text.Json.JsonSerializer.Serialize(Items);

            // Filter categories to only keep categories that have items in stock
            var validCatIds = Items.Select(x => x.CategoryId).Distinct().ToHashSet();
            Categories = Categories.Where(c => validCatIds.Contains(c.CategoryId)).ToList();

            // 3. Load Attenders (like Billing_Sales)
            const string attenderSql = @"SELECT a.""attid"", a.""name"" 
                                         FROM ""tblattender"" a
                                         JOIN public.tblattenderbranchmapping m ON a.""attid"" = m.""AttId""
                                         WHERE m.""CompanyId"" = @CompanyId 
                                           AND m.""TenantId"" = @TenantId
                                           AND a.""isactive"" = true
                                         ORDER BY a.""name"";";
            using (var cmd = new NpgsqlCommand(attenderSql, con))
            {
                cmd.Parameters.AddWithValue("CompanyId", companyId);
                cmd.Parameters.AddWithValue("TenantId", tenantId);
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        Employees.Add(new SelectListItem
                        {
                            Value = reader.GetInt32(0).ToString(),
                            Text = reader.GetString(1)
                        });
                    }
                }
            }

            // 4. Load Sales Types
            using (var cmd = new NpgsqlCommand("SELECT salestypeid, salestype FROM tblsalestypemaster ORDER BY salestype", con))
            {
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        string text = reader.GetString(1);
                        SalesTypes.Add(new SelectListItem
                        {
                            Value = reader.GetInt32(0).ToString(),
                            Text = text,
                            Selected = text.Equals("direct", StringComparison.OrdinalIgnoreCase)
                        });
                    }
                }
            }

            // 5. Load Payment Modes
            using (var cmd = new NpgsqlCommand("SELECT paymentid, paymentmode FROM tblpaymentmode ORDER BY paymentmode", con))
            {
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        string text = reader.GetString(1);
                        PaymentModes.Add(new SelectListItem
                        {
                            Value = reader.GetInt32(0).ToString(),
                            Text = text,
                            Selected = text.Equals("cash", StringComparison.OrdinalIgnoreCase)
                        });
                    }
                }
            }
        }

        public async Task<IActionResult> OnGetCustomerDetailsAsync(string mobileNo)
        {
             if (string.IsNullOrWhiteSpace(mobileNo)) return new JsonResult(new { success = false });

             var companyId = GetCompanyId();
             var tenantId = GetTenantId();
             if (companyId == Guid.Empty || tenantId == Guid.Empty) return new JsonResult(new { success = false });

             await using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();
             const string sql = @"SELECT customername FROM tblcontactmaster WHERE mobileno = @MobileNo AND ""TenantId"" = @TenantId LIMIT 1";
             await using var cmd = new NpgsqlCommand(sql, con);
             cmd.Parameters.AddWithValue("MobileNo", mobileNo);
             cmd.Parameters.AddWithValue("TenantId", tenantId);
             
             var result = await cmd.ExecuteScalarAsync();
             if (result != null)
             {
                 return new JsonResult(new { success = true, customerName = result.ToString() });
             }
             return new JsonResult(new { success = false });
        }

        public async Task<IActionResult> OnPostSettlementAsync([FromBody] SettlementRequest request)
        {
            _logger.LogInformation("KOT Settlement Request Received.");

            try
            {
                 if (request == null)
                 {
                     _logger.LogError("Settlement Request is NULL");
                     return new JsonResult(new { success = false, message = "Invalid Data: Request is null" });
                 }
                 
                 _logger.LogInformation("Settlement Data: Mobile={Mobile}, Customer={Customer}, ItemsCount={Count}", 
                     request.MobileNo, request.CustomerName, request.Items?.Count ?? 0);

                if (request.Items == null || !request.Items.Any())
                {
                    _logger.LogError("Settlement Request has NO items");
                    return new JsonResult(new { success = false, message = "Invalid Data: No items in cart" });
                }

                var companyId = GetCompanyId();
                var tenantId = GetTenantId();
                
                _logger.LogInformation("CompanyId: {CompanyId}, TenantId: {TenantId}", companyId, tenantId);
                
                if (companyId == Guid.Empty || tenantId == Guid.Empty)
                {
                     _logger.LogError("Session Invalid. Company or Tenant ID is empty.");
                     return new JsonResult(new { success = false, message = "Session Invalid" });
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                     // Local Helper
                    void AddParam(NpgsqlCommand cmd, string name, object? value, NpgsqlDbType? dbType = null)
                    {
                        if (value == null || value == DBNull.Value || (value is string s && string.IsNullOrEmpty(s)))
                        {
                            if (dbType.HasValue) cmd.Parameters.Add(new NpgsqlParameter(name, dbType.Value) { Value = DBNull.Value });
                            else cmd.Parameters.AddWithValue(name, DBNull.Value);
                        }
                        else
                        {
                            if (dbType.HasValue) cmd.Parameters.Add(new NpgsqlParameter(name, dbType.Value) { Value = value });
                            else cmd.Parameters.AddWithValue(name, value);
                        }
                    }

                    // 1. Get Next Bill No
                    string billNo = "1";
                    const string nextBillSql = @"
                        SELECT COALESCE(MAX(CAST(""billno"" AS INTEGER)), 0) + 1 
                        FROM public.tblsales 
                        WHERE ""CompanyId"" = @CompanyId 
                            AND ""TenantId"" = @TenantId;";
                    
                    await using (var billCmd = new NpgsqlCommand(nextBillSql, con, transaction))
                    {
                        billCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        billCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        var nextBillObj = await billCmd.ExecuteScalarAsync();
                        billNo = nextBillObj?.ToString() ?? "1";
                    }
                    _logger.LogInformation("Generated BillNo: {BillNo}", billNo);

                    // 2. Customer Contact Logic
                    int? contactId = null;
                    if(!string.IsNullOrWhiteSpace(request.MobileNo)) 
                    {
                        const string contactSql = @"SELECT ""contactid"" FROM public.tblcontactmaster WHERE ""mobileno"" = @MobileNo AND ""TenantId"" = @TenantId LIMIT 1;";
                        await using (var contactCmd = new NpgsqlCommand(contactSql, con, transaction))
                        {
                            AddParam(contactCmd, "@MobileNo", request.MobileNo, NpgsqlDbType.Varchar);
                            AddParam(contactCmd, "@TenantId", tenantId, NpgsqlDbType.Uuid);
                            var result = await contactCmd.ExecuteScalarAsync();
                            if (result != null && int.TryParse(result.ToString(), out var id)) contactId = id;
                        }
                        
                        if(contactId == null) {
                            _logger.LogInformation("Creating new contact for Mobile: {Mobile}", request.MobileNo);
                            const string insertContactSql = @"INSERT INTO public.tblcontactmaster (""CompanyId"", ""TenantId"", ""customername"", ""mobileno"", ""isactive"" ,""contacttypeid"") VALUES (@CompanyId, @TenantId, @CustomerName, @MobileNo, 'Y', 1) RETURNING ""contactid"";";
                             await using (var insertContactCmd = new NpgsqlCommand(insertContactSql, con, transaction))
                            {
                                AddParam(insertContactCmd, "@CompanyId", companyId, NpgsqlDbType.Uuid);
                                AddParam(insertContactCmd, "@TenantId", tenantId, NpgsqlDbType.Uuid);
                                AddParam(insertContactCmd, "@CustomerName", request.CustomerName, NpgsqlDbType.Varchar);
                                AddParam(insertContactCmd, "@MobileNo", request.MobileNo, NpgsqlDbType.Varchar);
                                var newIdObj = await insertContactCmd.ExecuteScalarAsync();
                                if (newIdObj != null) contactId = Convert.ToInt32(newIdObj);
                            }
                        }
                    }
                    _logger.LogInformation("ContactID: {ContactId}", contactId);

                    // Validate PosAttenderCheck setting
                    string posAttenderCheck = "No";
                    const string checkAttenderSql = @"SELECT posattendercheck FROM tblbranchsetting WHERE tenantid = @TenantId LIMIT 1";
                    using (var checkCmd = new NpgsqlCommand(checkAttenderSql, con, transaction))
                    {
                        checkCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        var cRes = await checkCmd.ExecuteScalarAsync();
                        if (cRes != null && cRes != DBNull.Value) posAttenderCheck = cRes.ToString()!;
                    }

                    if (string.Equals(posAttenderCheck, "Yes", StringComparison.OrdinalIgnoreCase) && (!request.AttenderId.HasValue || request.AttenderId.Value == 0))
                    {
                        return new JsonResult(new { success = false, message = "Attender Selection is required." });
                    }

                    // 3. Calculate Totals
                    decimal totalAmount = request.Items.Sum(x => x.Amount);
                    decimal taxRate = 5; 
                    decimal taxable = Math.Round(totalAmount / (1 + (taxRate / 100)), 2);
                    decimal tax = totalAmount - taxable;
                    decimal cgst = Math.Round(tax / 2, 2);
                    decimal sgst = tax - cgst;

                    bool isSplit = request.SplitPayments != null && request.SplitPayments.Any();

                    // 4. Insert tblsales
                    const string insertSalesSql = @"
                        INSERT INTO tblsales (
                            ""CompanyId"", ""TenantId"", ""billno"", ""billdate"", ""contactid"",
                            ""total"", ""tax"", ""netamount"", ""discount"", ""cashpaid"", ""balance"",
                            ""customername"", ""mobileno"", ""status"", ""salestypeid"", ""ipaymode"",
                            ""empid"", ""stotal"", ""cgst"", ""sgst"", ""ordertakenby"", ""issplit""
                        )
                        VALUES (
                            @CompanyId, @TenantId, @BillNo, @BillDate, @ContactId,
                            @Total, @Tax, @NetAmount, @Discount, @CashPaid, @Balance,
                            @CustomerName, @MobileNo, @Status, @SalesTypeId, @IPayMode,
                            @EmpId, @STotal, @Cgst, @Sgst, @OrderTakenBy, @IsSplit
                        )
                        RETURNING ""salesid"";";

                    await using var insertSalesCmd = new NpgsqlCommand(insertSalesSql, con, transaction);
                    AddParam(insertSalesCmd, "@CompanyId", companyId, NpgsqlDbType.Uuid);
                    AddParam(insertSalesCmd, "@TenantId", tenantId, NpgsqlDbType.Uuid);
                    AddParam(insertSalesCmd, "@BillNo", billNo, NpgsqlDbType.Varchar);
                    AddParam(insertSalesCmd, "@BillDate", DateTime.Now, NpgsqlDbType.Timestamp);
                    AddParam(insertSalesCmd, "@ContactId", (object?)contactId ?? DBNull.Value, NpgsqlDbType.Integer);
                    
                    AddParam(insertSalesCmd, "@Total", totalAmount, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Tax", tax, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@NetAmount", taxable, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Discount", request.Discount, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@CashPaid", totalAmount, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Balance", 0, NpgsqlDbType.Numeric);
                    
                    AddParam(insertSalesCmd, "@CustomerName", request.CustomerName, NpgsqlDbType.Varchar);
                    AddParam(insertSalesCmd, "@MobileNo", request.MobileNo, NpgsqlDbType.Varchar);
                    AddParam(insertSalesCmd, "@Status", "Active", NpgsqlDbType.Varchar);
                    
                    AddParam(insertSalesCmd, "@SalesTypeId", request.SalesTypeId ?? 1, NpgsqlDbType.Integer);
                    AddParam(insertSalesCmd, "@IPayMode", request.PaymentModeId ?? 1, NpgsqlDbType.Integer); 
                    AddParam(insertSalesCmd, "@EmpId", request.AttenderId, NpgsqlDbType.Integer); 
                    
                    AddParam(insertSalesCmd, "@STotal", (object?)null ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Cgst", cgst, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Sgst", sgst, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@OrderTakenBy", request.AttenderName, NpgsqlDbType.Varchar);
                    AddParam(insertSalesCmd, "@IsSplit", isSplit, NpgsqlDbType.Boolean);

                    var salesIdObj = await insertSalesCmd.ExecuteScalarAsync();
                    var salesId = Convert.ToInt32(salesIdObj);
                    _logger.LogInformation("Inserted SalesID: {SalesId}", salesId);

                    // 5. Insert Items
                     const string insertTransSql = @"
                        INSERT INTO tbltranssales (
                            ""CompanyId"", ""TenantId"", ""salesid"", ""unitprice"", ""quantity"", ""amount"",
                            ""categoryid"", ""itemid"", ""tax"", ""tablename"", ""kotno""
                        )
                        VALUES (
                            @CompanyId, @TenantId, @SalesId, @UnitPrice, @Quantity, @Amount,
                            @CategoryId, @ItemId, @Tax, @TableName, @KotNo
                        );";
                    
                    foreach(var item in request.Items)
                    {
                        await using var insertTransCmd = new NpgsqlCommand(insertTransSql, con, transaction);
                        AddParam(insertTransCmd, "@CompanyId", companyId, NpgsqlDbType.Uuid);
                        AddParam(insertTransCmd, "@TenantId", tenantId, NpgsqlDbType.Uuid);
                        AddParam(insertTransCmd, "@SalesId", salesId, NpgsqlDbType.Integer);
                        AddParam(insertTransCmd, "@UnitPrice", item.Price, NpgsqlDbType.Numeric);
                        AddParam(insertTransCmd, "@Quantity", item.Qty, NpgsqlDbType.Numeric);
                        AddParam(insertTransCmd, "@Amount", item.Amount, NpgsqlDbType.Numeric);
                        AddParam(insertTransCmd, "@CategoryId", item.CategoryId, NpgsqlDbType.Integer); 
                        AddParam(insertTransCmd, "@ItemId", item.ItemId, NpgsqlDbType.Integer);
                        AddParam(insertTransCmd, "@Tax", 5, NpgsqlDbType.Numeric);
                        AddParam(insertTransCmd, "@TableName", request.TableName, NpgsqlDbType.Varchar);
                        AddParam(insertTransCmd, "@KotNo", item.KotNo, NpgsqlDbType.Integer);
                        
                        await insertTransCmd.ExecuteNonQueryAsync();

                        // Update Stock (Only if MaintenanceStock is TRUE)
                        // Update Stock (Only if MaintenanceStock is TRUE)
                        const string updateStockSql = @"
                            UPDATE public.tblstock
                            SET ""quantity"" = CAST(""quantity"" AS NUMERIC) - @Quantity
                            WHERE ""itemid"" = @ItemId 
                                AND ""TenantId"" = @TenantId
                                AND EXISTS (
                                    SELECT 1 
                                    FROM public.tblitems 
                                    WHERE ""itemid"" = @ItemId 
                                    AND ""maintenancestock"" = true
                                );";
                         await using var stockCmd = new NpgsqlCommand(updateStockSql, con, transaction);
                        AddParam(stockCmd, "@ItemId", item.ItemId, NpgsqlDbType.Integer);
                        AddParam(stockCmd, "@TenantId", tenantId, NpgsqlDbType.Uuid);
                        AddParam(stockCmd, "@Quantity", item.Qty, NpgsqlDbType.Numeric);
                        AddParam(stockCmd, "@Quantity", item.Qty, NpgsqlDbType.Numeric);
                        await stockCmd.ExecuteNonQueryAsync();
                    }

                    // 6. Handle Split Payments
                    if (request.SplitPayments != null && request.SplitPayments.Any())
                    {
                         // Ensure table exists
                         const string createTableSql = @"
                            CREATE TABLE IF NOT EXISTS public.tbltranspayment (
                                paymenttransid SERIAL PRIMARY KEY,
                                salesid INTEGER NOT NULL,
                                paymentmodeid INTEGER NOT NULL,
                                amount NUMERIC(18,2) NOT NULL,
                                ""CompanyId"" UUID,
                                ""TenantId"" UUID
                            );";
                         await using (var createCmd = new NpgsqlCommand(createTableSql, con, transaction))
                         {
                             await createCmd.ExecuteNonQueryAsync();
                         }

                         // Insert Splits
                         const string insertSplitSql = @"
                            INSERT INTO public.tbltranspayment (salesid, paymentmodeid, amount, ""CompanyId"", ""TenantId"")
                            VALUES (@SalesId, @PaymentModeId, @Amount, @CompanyId, @TenantId);";
                         
                         foreach(var split in request.SplitPayments)
                         {
                             await using var splitCmd = new NpgsqlCommand(insertSplitSql, con, transaction);
                             AddParam(splitCmd, "@SalesId", salesId, NpgsqlDbType.Integer);
                             AddParam(splitCmd, "@PaymentModeId", split.PaymentModeId, NpgsqlDbType.Integer);
                             AddParam(splitCmd, "@Amount", split.Amount, NpgsqlDbType.Numeric);
                             AddParam(splitCmd, "@CompanyId", companyId, NpgsqlDbType.Uuid);
                             AddParam(splitCmd, "@TenantId", tenantId, NpgsqlDbType.Uuid);
                             await splitCmd.ExecuteNonQueryAsync();
                         }
                    }

                    await transaction.CommitAsync();
                    _logger.LogInformation("Transaction Committed Successfully.");

                    // Handle Split Payments
                    if (request.SplitPayments != null && request.SplitPayments.Any())
                    {
                         // New Transaction for Helper Table (or could be same, but let's keep it safe)
                         // We actually need this in the SAME transaction ideally, but let's do it after for now 
                         // or better, inside the same flow.
                         // WAIT - I need to do this INSIDE the existing transaction for atomicity.
                    }
                    return new JsonResult(new { success = true, message = "Saved Successfully", billNo = billNo, salesId = salesId });
                 }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Settlement Transaction Failed");
                    return new JsonResult(new { success = false, message = "Settlement Failed: " + ex.Message });
                }
            }
            catch (Exception ex)
            {
                 _logger.LogError(ex, "Settlement Outer Exception");
                 return new JsonResult(new { success = false, message = "Server Error: " + ex.Message });
            }
        }

        public class SettlementRequest
        {
            public string CustomerName { get; set; }
            public string MobileNo { get; set; }
            public string AttenderName { get; set; }
            public int? AttenderId { get; set; }
            public int? SalesTypeId { get; set; }
            public int? PaymentModeId { get; set; }
            public decimal Discount { get; set; }
            public string TableName { get; set; } // Added
            public List<KOTItemDto> Items { get; set; }
            public List<PaymentSplitDto> SplitPayments { get; set; }
        }

        public class PaymentSplitDto
        {
            public int PaymentModeId { get; set; }
            public decimal Amount { get; set; }
        }

        public class KOTItemDto
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; }
            public decimal Qty { get; set; }
            public decimal Price { get; set; }
            public decimal Amount { get; set; }
            public int? CategoryId { get; set; }
            public int? KotNo { get; set; } // Added
        }

        public class CategoryItem
        {
            public int CategoryId { get; set; }
            public string CategoryName { get; set; }
        }

        public class ItemModel
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; }
            public decimal Price { get; set; }
            public int CategoryId { get; set; }
            public decimal Stock { get; set; }
            public bool MaintenanceStock { get; set; }
        }
    }
}
