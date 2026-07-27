using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using BigBakeryERP.Models;
using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Linq;
using System.Globalization;
using BigBakeryERP.Api.Services;
using NpgsqlTypes;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class VendorOrdertakingProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorOrdertakingProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        private readonly RedisCacheService _redisCache;
        private readonly IPermissionService _permissionService;

        public VendorOrdertakingProductionModel(IConfiguration configuration, ILogger<VendorOrdertakingProductionModel> logger, ITenantAccessor tenantAccessor, RedisCacheService redisCache, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")
                ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _redisCache = redisCache;
            _permissionService = permissionService;
        }

        public List<Categorymaster> Categories { get; set; } = new();
        public List<ItemData> Items { get; set; } = new();
        public List<SalesTypeMaster> SalesTypes { get; set; } = new();
        public List<PaymentMode> PaymentModes { get; set; } = new();
        
        // Vendors List for Dropdown
        public List<Supplier> Vendors { get; set; } = new();

        public string SelectedCategory { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
        public bool CanAdd { get; set; } = false;

        [BindProperty]
        public Billing Billing { get; set; } = new();

        [BindProperty]
        public List<TransSales> TransSales { get; set; } = new();

        private Guid GetCompanyId()
        {
            var tenant = _tenantAccessor.Current;
            if (tenant != null)
            {
                return tenant.CompanyId;
            }
            _logger.LogWarning("Could not get tenant from ITenantAccessor.");
            return Guid.Empty;
        }

        private async Task<string> GetNextOrderNoAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null) return "1";

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"
                SELECT COALESCE(MAX(vendororderno), 0) + 1 
                FROM public.tblvendororder 
                WHERE ""CompanyId"" = @CompanyId;";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);

            var result = await cmd.ExecuteScalarAsync();
            return result?.ToString() ?? "1";
        }

        public async Task<IActionResult> OnGetAsync(int? categoryId = null)
        {
            // Permission Check
            // You might want to add a specific permission for Vendor Billing later.
            // For now, reusing Billing_Sales or creating a new one if permissions are granular.
            // Using /VendorOrdertaking_Production as the permission key.
            if (!await _permissionService.CanViewAsync(User, "/VendorOrdertaking_Production")) 
            {
                // Fallback: if specific permission not found, check generic Billing
                 if (!await _permissionService.CanViewAsync(User, "/Billing_Sales"))
                 {
                     return RedirectToPage("/AccessDenied");
                 }
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/VendorOrdertaking_Production") || await _permissionService.CanAddAsync(User, "/Billing_Sales");

            Billing = new Billing
            {
                BillDate = DateTime.Now
            };

            TransSales = new List<TransSales>();

            await LoadCategories();
            await LoadVendors(); // Load Vendors

            if (categoryId.HasValue)
            {
                SelectedCategory = categoryId.Value.ToString();
                await LoadItems(categoryId);
            }
            else
            {
                Items.Clear();
            }
            return Page();
        }

        private async Task LoadVendors()
        {
            Vendors.Clear();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

             await using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();

             // ContactTypeId = 3 for Vendors
             const string sql = @"
                SELECT contactid, companyname, customername, mobileno 
                FROM tblcontactmaster 
                WHERE ""CompanyId"" = @CompanyId 
                  AND contacttypeid = 3 
                  AND isactive = 'Y'
                ORDER BY companyname;";

             await using var cmd = new NpgsqlCommand(sql, con);
             cmd.Parameters.AddWithValue("@CompanyId", companyId);
             
             await using var reader = await cmd.ExecuteReaderAsync();
             while (await reader.ReadAsync())
             {
                 string name = reader["companyname"]?.ToString();
                 if (string.IsNullOrEmpty(name)) name = reader["customername"]?.ToString();

                 Vendors.Add(new Supplier
                 {
                     ContactId = reader.GetInt32(reader.GetOrdinal("contactid")),
                     CompanyName = name, 
                     PrimaryMobile = reader["mobileno"]?.ToString()
                 });
             }
        }

        // Reusing Item Loading Logic from BillingModel
        public async Task<IActionResult> OnGetItemsByCategoryAsync(int categoryId)
        {
             // ... (Same as BillingModel, creating a new instance or helper would be cleaner but copying for speed/isolation)
            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;

                if (companyId == Guid.Empty || tenantId == null)
                    return new JsonResult(new { error = "Invalid Session" });

                var items = new List<object>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        i.""itemname"", 
                        COALESCE(i.""mrpprice"", 0) AS ""Rate"", 
                        COALESCE(i.""categoryid"", 0) AS ""categoryid"", 
                        COALESCE(i.""itemid"", 0) AS ""itemid"", 
                        COALESCE(i.""subcategoryid"", 0) AS ""subCategoryId"", 
                        COALESCE(i.""taxrate"", 0) AS ""TaxRate"", 
                        COALESCE(c.""CatType"", '') AS ""CatType"",
                        COALESCE(ps.stockqty, 0) AS ""StockQty""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c 
                      ON i.""categoryid"" = c.""categoryid"" AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN (
                        SELECT itemid, SUM(prod_qty) as stockqty 
                        FROM tblproductionqty 
                        WHERE ""CompanyId"" = @CompanyId
                        GROUP BY itemid
                    ) ps ON i.""itemid"" = ps.itemid
                    WHERE i.""CompanyId"" = @CompanyId 
                      AND i.""categoryid"" = @CategoryId
                    ORDER BY i.""itemname"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        itemName = reader["itemname"]?.ToString() ?? "",
                        rate = reader["Rate"] != DBNull.Value ? Convert.ToDecimal(reader["Rate"]) : 0,
                        categoryId = reader["categoryid"] != DBNull.Value ? Convert.ToInt32(reader["categoryid"]) : 0,
                        itemId = reader["itemid"] != DBNull.Value ? Convert.ToInt32(reader["itemid"]) : 0,
                        subCategoryId = reader["subCategoryId"] != DBNull.Value ? Convert.ToInt32(reader["subCategoryId"]) : 0,
                        taxRate = reader["TaxRate"] != DBNull.Value ? Convert.ToDecimal(reader["TaxRate"]) : 0,
                        catType = reader["CatType"]?.ToString() ?? "",
                        stockQty = reader["StockQty"] != DBNull.Value ? Convert.ToDecimal(reader["StockQty"]) : 0
                    });
                }

                return new JsonResult(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnGetItemsByCategoryAsync");
                return new JsonResult(new { error = "Failed to load items." });
            }
        }

        public async Task<IActionResult> OnGetSearchItemsAsync(string term)
        {
            // ... (Same search logic)
             try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;

                if (companyId == Guid.Empty || string.IsNullOrWhiteSpace(term) || tenantId == null)
                    return new JsonResult(new List<object>());

                var items = new List<object>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        i.""itemname"", 
                        COALESCE(i.""mrpprice"", 0) AS ""Rate"", 
                        COALESCE(i.""categoryid"", 0) AS ""categoryid"", 
                        COALESCE(i.""itemid"", 0) AS ""itemid"", 
                        COALESCE(i.""subcategoryid"", 0) AS ""subCategoryId"", 
                        COALESCE(i.""taxrate"", 0) AS ""TaxRate"", 
                        COALESCE(c.""CatType"", '') AS ""CatType"",
                        COALESCE(ps.stockqty, 0) AS ""StockQty""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c 
                      ON i.""categoryid"" = c.""categoryid"" AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN (
                        SELECT itemid, SUM(prod_qty) as stockqty 
                        FROM tblproductionqty 
                        WHERE ""CompanyId"" = @CompanyId
                        GROUP BY itemid
                    ) ps ON i.""itemid"" = ps.itemid
                    WHERE i.""CompanyId"" = @CompanyId
                      AND LOWER(i.""itemname"") LIKE LOWER(@Search)
                    ORDER BY i.""itemname"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@Search", $"%{term.Trim()}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        itemName = reader["itemname"]?.ToString() ?? "",
                        rate = reader["Rate"] != DBNull.Value ? Convert.ToDecimal(reader["Rate"]) : 0,
                        categoryId = reader["categoryid"] != DBNull.Value ? Convert.ToInt32(reader["categoryid"]) : 0,
                        itemId = reader["itemid"] != DBNull.Value ? Convert.ToInt32(reader["itemid"]) : 0,
                        subCategoryId = reader["subCategoryId"] != DBNull.Value ? Convert.ToInt32(reader["subCategoryId"]) : 0,
                        taxRate = reader["TaxRate"] != DBNull.Value ? Convert.ToDecimal(reader["TaxRate"]) : 0,
                        catType = reader["CatType"]?.ToString() ?? "",
                        stockQty = reader["StockQty"] != DBNull.Value ? Convert.ToDecimal(reader["StockQty"]) : 0
                    });
                }
                return new JsonResult(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnGetSearchItemsAsync");
                return new JsonResult(new { error = "Search failed." });
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/VendorOrdertaking_Production") && !await _permissionService.CanAddAsync(User, "/Billing_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;

                if (tenantId == null)
                {
                    ErrorMessage = "Error: Tenant not identified.";
                    await LoadCategories(); 
                    await LoadVendors(); 
                    return Page();
                }

                var form = Request.Form;

                var manualBilling = new Billing
                {
                    CompanyId = companyId,
                    BillDate = DateTime.TryParse(form["Billing.BillDate"], out var bd) ? bd : DateTime.Now,
                    ContactId = int.TryParse(form["Billing.ContactId"], out var cid) ? cid : 0 // Vendor ID
                };

                // Get Delivery DateTime
                DateTime deliveryDateTime = DateTime.TryParse(form["Billing.DeliveryDateTime"], out var ddt) ? ddt : DateTime.Now.AddDays(1);

                // Fetch Vendor details for snapshot
                string vendorName = "";
                string vendorMobile = "";
                if(manualBilling.ContactId > 0)
                {
                     // Get Name/Mobile from DB for record
                     await using var conCheck = new NpgsqlConnection(_conn);
                     await conCheck.OpenAsync();
                     using var cmdCheck = new NpgsqlCommand("SELECT companyname, customername, mobileno FROM tblcontactmaster WHERE contactid = @Id", conCheck);
                     cmdCheck.Parameters.AddWithValue("@Id", manualBilling.ContactId);
                     using var rdr = await cmdCheck.ExecuteReaderAsync();
                     if(await rdr.ReadAsync())
                     {
                         vendorName = rdr["companyname"]?.ToString();
                         if(string.IsNullOrEmpty(vendorName)) vendorName = rdr["customername"]?.ToString();
                         vendorMobile = rdr["mobileno"]?.ToString();
                     }
                }
                manualBilling.CustomerName = vendorName;
                manualBilling.MobileNo = vendorMobile;


                var manualTransSales = new List<TransSales>();
                var transSalesKeys = form.Keys
                  .Where(k => k.StartsWith("TransSales["))
                  .Select(k => k.Split('[', ']')[1])
                  .Distinct();

                foreach (var index in transSalesKeys)
                {
                    var transSale = new TransSales
                    {
                        CompanyId = companyId
                    };
                    if (decimal.TryParse(form[$"TransSales[{index}].UnitPrice"], NumberStyles.Any, CultureInfo.InvariantCulture, out var unitPrice))
                        transSale.UnitPrice = unitPrice;
                    if (decimal.TryParse(form[$"TransSales[{index}].Quantity"], NumberStyles.Any, CultureInfo.InvariantCulture, out var qty))
                        transSale.Quantity = qty;
                    if (int.TryParse(form[$"TransSales[{index}].ItemId"], out var itemId))
                        transSale.ItemId = itemId;
                     if (int.TryParse(form[$"TransSales[{index}].CategoryId"], out var catId))
                        transSale.CategoryId = catId;
                    
                    if (decimal.TryParse(form[$"TransSales[{index}].Tax"], NumberStyles.Any, CultureInfo.InvariantCulture, out var tax))
                        transSale.Tax = tax;

                    transSale.CatType = form[$"TransSales[{index}].CatType"];
                    transSale.Amount = (transSale.UnitPrice ?? 0) * (transSale.Quantity ?? 0);
                    manualTransSales.Add(transSale);
                }

                // Calculations
                decimal inclusiveTotal = manualTransSales.Sum(x => x.Amount ?? 0);

                decimal totalTax = 0;
                decimal exclusiveTotal = 0;

                foreach(var item in manualTransSales)
                {
                    decimal itemTotal = item.Amount ?? 0;
                    decimal taxRate = item.Tax ?? 0;
                    decimal itemBase = itemTotal / (1 + taxRate / 100);
                    exclusiveTotal += itemBase;
                    totalTax += (itemTotal - itemBase);
                }

                exclusiveTotal = Math.Round(exclusiveTotal, 2);
                totalTax = Math.Round(totalTax, 2);
                inclusiveTotal = Math.Round(inclusiveTotal, 2);

                manualBilling.Total = inclusiveTotal; // Total to pay
                manualBilling.Tax = totalTax;
                manualBilling.NetAmount = exclusiveTotal; 
                manualBilling.STotal = inclusiveTotal;

                 // Insert Vendor Order
                 await using var con = new NpgsqlConnection(_conn);
                 await con.OpenAsync();
                 await using var transaction = await con.BeginTransactionAsync();

                 try
                 {
                    // Get Next Order No using Sequence (Same as Mobile App)
                    const string nextOrderSql = "SELECT nextval('seq_vendororderno')";
                    int nextOrderNo = 0;
                    await using (var orderCmd = new NpgsqlCommand(nextOrderSql, con, transaction))
                    {
                        var result = await orderCmd.ExecuteScalarAsync();
                        nextOrderNo = Convert.ToInt32(result);
                        manualBilling.BillNo = nextOrderNo.ToString();
                    }

                    const string insertOrderSql = @"
                        INSERT INTO tblvendororder (
                            ""CompanyId"", vendororderno, orderdate, deliverydatetime,
                            vendorid, netamount, tax, totalamount, orderstatus,
                            createdat, updatedat
                        )
                        VALUES (
                            @CompanyId, @VendorOrderNo, @OrderDate, @DeliveryDateTime,
                            @VendorID, @NetAmount, @Tax, @TotalAmount, @OrderStatus,
                            @CreatedAt, @UpdatedAt
                        )
                        RETURNING vendororderid;";

                    await using var insertOrderCmd = new NpgsqlCommand(insertOrderSql, con, transaction);
                    insertOrderCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    insertOrderCmd.Parameters.AddWithValue("@VendorOrderNo", nextOrderNo);
                    insertOrderCmd.Parameters.AddWithValue("@OrderDate", manualBilling.BillDate);
                    insertOrderCmd.Parameters.AddWithValue("@DeliveryDateTime", deliveryDateTime);
                    insertOrderCmd.Parameters.AddWithValue("@VendorID", manualBilling.ContactId);
                    insertOrderCmd.Parameters.AddWithValue("@NetAmount", manualBilling.NetAmount ?? 0);
                    insertOrderCmd.Parameters.AddWithValue("@Tax", manualBilling.Tax ?? 0);
                    insertOrderCmd.Parameters.AddWithValue("@TotalAmount", manualBilling.Total ?? 0);
                    insertOrderCmd.Parameters.AddWithValue("@OrderStatus", "Pending");
                    insertOrderCmd.Parameters.AddWithValue("@CreatedAt", DateTime.Now);
                    insertOrderCmd.Parameters.AddWithValue("@UpdatedAt", DateTime.Now);

                    var vendorOrderId = Convert.ToInt32(await insertOrderCmd.ExecuteScalarAsync());

                    // Trans Vendor Order Items
                    const string insertTransSql = @"
                        INSERT INTO tbltransvendororder (
                            ""CompanyId"", vendororderid, categoryid, itemid,
                            orderquantity, rate, tax, itemamount
                        )
                        VALUES (
                            @CompanyId, @VendorOrderId, @CategoryId, @ItemID,
                            @OrderQuantity, @Rate, @Tax, @ItemAmount
                        );";

                    foreach (var ts in manualTransSales)
                    {
                        await using var insertTransCmd = new NpgsqlCommand(insertTransSql, con, transaction);
                        insertTransCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        insertTransCmd.Parameters.AddWithValue("@VendorOrderId", vendorOrderId);
                        insertTransCmd.Parameters.AddWithValue("@CategoryId", ts.CategoryId ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@ItemID", ts.ItemId ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@OrderQuantity", ts.Quantity ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@Rate", ts.UnitPrice ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@Tax", ts.Tax ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@ItemAmount", ts.Amount ?? 0);
                        await insertTransCmd.ExecuteNonQueryAsync();
                        // NOTE: Stock is NOT reduced for vendor orders - only when fulfilled
                    }

                    await transaction.CommitAsync();
                    TempData["PrintBillId"] = vendorOrderId;
                    return RedirectToPage("./VendorOrdertaking_Production");

                 }
                 catch(Exception ex)
                 {
                     await transaction.RollbackAsync();
                     _logger.LogError(ex, "Error saving vendor bill");
                     ErrorMessage = "Failed to save bill: " + ex.Message;
                     await LoadCategories();
                     await LoadVendors();
                     return Page();
                 }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Detailed Error in OnPostAsync");
                ErrorMessage = "Error: " + ex.Message;
                return Page();
            }
        }
        
        // Helpers
         private async Task LoadCategories()
        {
             // ... Same logic as BillingModel ...
             // Simplified for this file to avoid massive duplication in chat output
             var companyId = GetCompanyId();
             await using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();
             const string sql = @"SELECT ""categoryid"", ""category"" FROM tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY ""category"";";
             await using var cmd = new NpgsqlCommand(sql, con);
             cmd.Parameters.AddWithValue("@CompanyId", companyId);
             await using var reader = await cmd.ExecuteReaderAsync();
             while (await reader.ReadAsync())
             {
                 Categories.Add(new Categorymaster { Categoryid = reader.GetInt32(0), Category = reader.GetString(1) });
             }
        }
        private async Task LoadSalesTypes()
        {
             var companyId = GetCompanyId();
             await using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();
             const string sql = @"SELECT salestypeid, salestype FROM tblsalestypemaster ORDER BY salestype;";
             await using var cmd = new NpgsqlCommand(sql, con);
             await using var reader = await cmd.ExecuteReaderAsync();
             while (await reader.ReadAsync())
             {
                 SalesTypes.Add(new SalesTypeMaster { SalesTypeId = reader.GetInt32(0), SalesType = reader.GetString(1) });
             }
        }
        private async Task LoadPaymentModes()
        {
             var companyId = GetCompanyId();
             await using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();
             const string sql = @"SELECT paymentid, paymentmode FROM tblpaymentmode ORDER BY paymentmode;";
             await using var cmd = new NpgsqlCommand(sql, con);
             await using var reader = await cmd.ExecuteReaderAsync();
             while (await reader.ReadAsync())
             {
                 PaymentModes.Add(new PaymentMode { PaymentId = reader.GetInt32(0), PaymentModeName = reader.GetString(1) });
             }
        }
        private async Task LoadItems(int? categoryId)
        {
            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;
                
                if (tenantId == null) return;

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                 string sql = @"
                    SELECT 
                        i.""itemname"", 
                        COALESCE(i.""mrpprice"", 0) AS ""Rate"", 
                        COALESCE(i.""categoryid"", 0) AS ""categoryid"", 
                        COALESCE(i.""itemid"", 0) AS ""itemid"", 
                        COALESCE(i.""subcategoryid"", 0) AS ""subCategoryId"", 
                        COALESCE(i.""taxrate"", 0) AS ""TaxRate"", 
                        COALESCE(c.""CatType"", '') AS ""CatType"",
                        COALESCE(ps.stockqty, 0) AS ""StockQty""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
                    LEFT JOIN (
                        SELECT itemid, SUM(prod_qty) as stockqty 
                        FROM tblproductionqty 
                        WHERE ""CompanyId"" = @CompanyId
                        GROUP BY itemid
                    ) ps ON i.""itemid"" = ps.itemid
                    WHERE i.""CompanyId"" = @CompanyId";
                 if(categoryId.HasValue) sql += @" AND i.""categoryid"" = @CategoryId";
                 sql += " ORDER BY i.\"itemname\"";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                if(categoryId.HasValue) cmd.Parameters.AddWithValue("@CategoryId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                     Items.Add(new ItemData
                    {
                        ItemName = reader["itemname"]?.ToString() ?? "",
                        Rate = reader["Rate"] != DBNull.Value ? Convert.ToDecimal(reader["Rate"]) : 0,
                        CategoryId = reader["categoryid"] != DBNull.Value ? Convert.ToInt32(reader["categoryid"]) : 0,
                        ItemId = reader["itemid"] != DBNull.Value ? Convert.ToInt32(reader["itemid"]) : 0,
                        SubCategoryId = reader["subCategoryId"] != DBNull.Value ? Convert.ToInt32(reader["subCategoryId"]) : 0,
                        TaxRate = reader["TaxRate"] != DBNull.Value ? Convert.ToDecimal(reader["TaxRate"]) : 0,
                        CatType = reader["CatType"]?.ToString() ?? "",
                        StockQty = reader["StockQty"] != DBNull.Value ? Convert.ToDecimal(reader["StockQty"]) : 0
                    });
                }
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Error loading items");
            }
        }
    }
}
