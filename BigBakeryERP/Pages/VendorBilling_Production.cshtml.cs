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
using Microsoft.AspNetCore.Http;

namespace BigBakeryERP.Pages
{
    public class VendorBillingProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorBillingProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        private readonly RedisCacheService _redisCache;
        private readonly IPermissionService _permissionService;

        public VendorBillingProductionModel(IConfiguration configuration, ILogger<VendorBillingProductionModel> logger, ITenantAccessor tenantAccessor, RedisCacheService redisCache, IPermissionService permissionService)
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

        [BindProperty]
        public DateTime DeliveryDateTime { get; set; }

        [BindProperty]
        public DateTime OrderDate { get; set; } // Bind Property for OrderDate = DateTime.Now;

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

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            // Permission Check
            if (!await _permissionService.CanViewAsync(User, "/VendorBilling_Production")) 
            {
                 if (!await _permissionService.CanViewAsync(User, "/Billing_Sales"))
                 {
                     return RedirectToPage("/AccessDenied");
                 }
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/VendorBilling_Production") || await _permissionService.CanAddAsync(User, "/Billing_Sales");

            await EnsureDatabaseSchema();
            await LoadVendors(); 
            await LoadPaymentModes();

            if (id.HasValue && id.Value > 0)
            {
                var mode = Request.Query["mode"].ToString();
                if (mode == "Edit")
                {
                    await LoadSavedSale(id.Value);
                }
                else
                {
                    await LoadOrder(id.Value);
                }
            }
            else
            {
                // Check Session for Order ID (Clean URL flow)
                var sessionOrderId = HttpContext.Session.GetInt32("VendorBilling_OrderId");
                if (sessionOrderId.HasValue && sessionOrderId.Value > 0)
                {
                    await LoadOrder(sessionOrderId.Value);
                    // Keep the session value so refresh works
                }
                else
                {
                    // Default / New
                    Billing = new Billing
                    {
                        BillDate = DateTime.Now
                    };
                    DeliveryDateTime = DateTime.Now;
                    TransSales = new List<TransSales>();
                }
            }

            return Page();
        }

        private async Task LoadSavedSale(int salesId)
        {
            var companyId = GetCompanyId();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // 1. Load Header
            const string sqlHeader = @"
                SELECT billno, orderno, billdate, orderdate, deliverydate, vendorid, vendor,
                       total, tax, netamount, discount, discounttype, ordertakenby, status,
                       paymode, payid
                FROM tblvendorsales
                WHERE salesid = @Id AND ""CompanyId"" = @CompanyId";

            await using (var cmd = new NpgsqlCommand(sqlHeader, con))
            {
                cmd.Parameters.AddWithValue("@Id", salesId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    if (await reader.ReadAsync())
                    {
                        Billing = new Billing
                        {
                            SalesId = salesId,
                            BillNo = reader["billno"]?.ToString(),
                            OrderNo = reader["orderno"]?.ToString(),
                            BillDate = Convert.ToDateTime(reader["billdate"]),
                            ContactId = Convert.ToInt32(reader["vendorid"]),
                            Total = Convert.ToDecimal(reader["total"]),
                            Tax = Convert.ToDecimal(reader["tax"]),
                            NetAmount = Convert.ToDecimal(reader["netamount"]),
                            Discount = Convert.ToDecimal(reader["discount"]),
                            DiscountType = reader["discounttype"]?.ToString(),
                            AttenderNameInput = reader["ordertakenby"]?.ToString(),
                            PayMode = reader["paymode"]?.ToString(),
                            IPayMode = reader["payid"] != DBNull.Value ? Convert.ToInt32(reader["payid"]) : 0
                        };
                        DeliveryDateTime = Convert.ToDateTime(reader["deliverydate"]);
                        OrderDate = Convert.ToDateTime(reader["orderdate"]);
                    }
                }
            }

            if (Billing == null) return;

            // 2. Load Items
            TransSales = new List<TransSales>();
            const string sqlItems = @"
                SELECT t.itemid, t.categoryid, t.quantity, t.unitprice, t.tax, t.amount,
                       i.itemname, c.""CatType"",
                       COALESCE(p.prod_qty, 0) as stockqty
                FROM tbltransvendorsales t
                LEFT JOIN tblitems i ON t.itemid = i.itemid
                LEFT JOIN tblcategory c ON t.categoryid = c.categoryid
                LEFT JOIN tblproductionqty p ON t.itemid = p.itemid
                WHERE t.salesid = @Id AND t.""CompanyId"" = @CompanyId";

            await using (var cmdItems = new NpgsqlCommand(sqlItems, con))
            {
                cmdItems.Parameters.AddWithValue("@Id", salesId);
                cmdItems.Parameters.AddWithValue("@CompanyId", companyId);
                using (var reader = await cmdItems.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        TransSales.Add(new TransSales
                        {
                            ItemId = Convert.ToInt32(reader["itemid"]),
                            CategoryId = Convert.ToInt32(reader["categoryid"]),
                            ItemName = reader["itemname"]?.ToString(),
                            Quantity = Convert.ToDecimal(reader["quantity"]),
                            UnitPrice = Convert.ToDecimal(reader["unitprice"]),
                            Tax = Convert.ToDecimal(reader["tax"]),
                            Amount = Convert.ToDecimal(reader["amount"]),
                            CatType = reader["CatType"]?.ToString(),
                            StockQty = Convert.ToDecimal(reader["stockqty"])
                        });
                    }
                }
            }
        }

        private async Task LoadOrder(int orderId)
        {
             var companyId = GetCompanyId();
             await using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();

             // 1. Load Header
             const string sqlHeader = @"
                SELECT vendororderno, orderdate, deliverydatetime, vendorid, 
                       netamount, tax, totalamount 
                FROM tblvendororder 
                WHERE vendororderid = @Id AND ""CompanyId"" = @CompanyId";
             
             await using (var cmd = new NpgsqlCommand(sqlHeader, con))
             {
                 cmd.Parameters.AddWithValue("@Id", orderId);
                 cmd.Parameters.AddWithValue("@CompanyId", companyId);
                 using (var reader = await cmd.ExecuteReaderAsync())
                 {
                     if (await reader.ReadAsync())
                     {
                         var oDate = reader["orderdate"] != DBNull.Value ? Convert.ToDateTime(reader["orderdate"]) : DateTime.Now;
                         Billing = new Billing
                         {
                             SalesId = orderId, 
                             OrderNo = reader["vendororderno"]?.ToString(),
                             BillNo = "Auto",
                             BillDate = oDate, // Load actual order date to match UI label
                             ContactId = reader["vendorid"] != DBNull.Value ? Convert.ToInt32(reader["vendorid"]) : 0,
                             Total = reader["totalamount"] != DBNull.Value ? Convert.ToDecimal(reader["totalamount"]) : 0,
                             Tax = reader["tax"] != DBNull.Value ? Convert.ToDecimal(reader["tax"]) : 0,
                             NetAmount = reader["netamount"] != DBNull.Value ? Convert.ToDecimal(reader["netamount"]) : 0,
                             Discount = 0,
                             DiscountType = "Amount",
                             AttenderNameInput = "" 
                         };
                         DeliveryDateTime = reader["deliverydatetime"] != DBNull.Value ? Convert.ToDateTime(reader["deliverydatetime"]) : DateTime.Now;
                         OrderDate = oDate;
                     }
                  }
              }

             if(Billing == null) 
             {
                 Billing = new Billing { BillDate = DateTime.Now };
                 return;
             }

             // 2. Load Items
             TransSales = new List<TransSales>();
             const string sqlItems = @"
                SELECT t.itemid, t.categoryid, t.orderquantity, t.rate, t.tax, t.itemamount,
                       i.itemname, c.""CatType"",
                       COALESCE(ps.stockqty, 0) as stockqty
                FROM tbltransvendororder t
                LEFT JOIN tblitems i ON t.itemid = i.itemid
                LEFT JOIN tblcategory c ON t.categoryid = c.categoryid
                LEFT JOIN (
                    SELECT itemid, SUM(prod_qty) as stockqty 
                    FROM tblproductionqty 
                    WHERE ""CompanyId"" = @CompanyId
                    GROUP BY itemid
                ) ps ON t.itemid = ps.itemid
                WHERE t.vendororderid = @Id AND t.""CompanyId"" = @CompanyId";

             await using (var cmdItems = new NpgsqlCommand(sqlItems, con))
             {
                 cmdItems.Parameters.AddWithValue("@Id", orderId);
                 cmdItems.Parameters.AddWithValue("@CompanyId", companyId);
                 using (var reader = await cmdItems.ExecuteReaderAsync())
                 {
                     while (await reader.ReadAsync())
                     {
                         TransSales.Add(new TransSales
                         {
                             ItemId = reader["itemid"] != DBNull.Value ? Convert.ToInt32(reader["itemid"]) : 0,
                             CategoryId = reader["categoryid"] != DBNull.Value ? Convert.ToInt32(reader["categoryid"]) : 0,
                             Quantity = reader["orderquantity"] != DBNull.Value ? Convert.ToDecimal(reader["orderquantity"]) : 0,
                             UnitPrice = reader["rate"] != DBNull.Value ? Convert.ToDecimal(reader["rate"]) : 0,
                             Tax = reader["tax"] != DBNull.Value ? Convert.ToDecimal(reader["tax"]) : 0,
                             Amount = reader["itemamount"] != DBNull.Value ? Convert.ToDecimal(reader["itemamount"]) : 0,
                             ItemName = reader["itemname"]?.ToString(), 
                             CatType = reader["CatType"]?.ToString(),
                             StockQty = reader["stockqty"] != DBNull.Value ? Convert.ToDecimal(reader["stockqty"]) : 0
                         });
                     }
                 }
             }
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
                        COALESCE(p.prod_qty, 0) AS ""StockQty""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c 
                      ON i.""categoryid"" = c.""categoryid"" AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN public.tblproductionqty p
                      ON i.""itemid"" = p.itemid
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

                string sql = @"
                    SELECT 
                        i.""itemname"", 
                        COALESCE(i.""mrpprice"", 0) AS ""Rate"", 
                        COALESCE(i.""categoryid"", 0) AS ""categoryid"", 
                        COALESCE(i.""itemid"", 0) AS ""itemid"", 
                        COALESCE(i.""subcategoryid"", 0) AS ""subCategoryId"", 
                        COALESCE(i.""taxrate"", 0) AS ""TaxRate"", 
                        COALESCE(c.""CatType"", '') AS ""CatType"",
                        COALESCE(p.prod_qty, 0) AS ""StockQty""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c 
                      ON i.""categoryid"" = c.""categoryid"" AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN public.tblproductionqty p
                      ON i.""itemid"" = p.itemid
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
            if (!await _permissionService.CanAddAsync(User, "/VendorBilling_Production") && !await _permissionService.CanAddAsync(User, "/Billing_Sales"))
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
                    await LoadPaymentModes();
                    return Page();
                }
                
                await EnsureDatabaseSchema();

                var form = Request.Form;

                var manualBilling = new Billing
                {
                    CompanyId = companyId,
                    BillDate = DateTime.TryParse(form["Billing.BillDate"], out var bd) ? bd : DateTime.Now,
                    ContactId = int.TryParse(form["Billing.ContactId"], out var cid) ? cid : 0, // Vendor ID
                    OrderNo = form["Billing.OrderNo"],
                    Discount = decimal.TryParse(form["Billing.Discount"], NumberStyles.Any, CultureInfo.InvariantCulture, out var dis) ? dis : 0,
                    DiscountType = form["Billing.DiscountType"],
                    AttenderNameInput = form["Billing.AttenderNameInput"],
                    PayMode = form["Billing.PayMode"]
                };
                
                if (string.IsNullOrWhiteSpace(manualBilling.PayMode)) {
                    manualBilling.PayMode = "Cash";
                }

                int payId = 0;
                if (int.TryParse(form["Billing.IPayMode"], out var pid))
                {
                    payId = pid;
                    // Fallback to fetch name if hidden input missed it (e.g. JS error)
                    if (string.IsNullOrWhiteSpace(manualBilling.PayMode) && payId > 0)
                    {
                        await using var conName = new NpgsqlConnection(_conn);
                        await conName.OpenAsync();
                        using var cmdName = new NpgsqlCommand("SELECT paymentmode FROM tblpaymentmode WHERE paymentid = @Id", conName);
                        cmdName.Parameters.AddWithValue("@Id", payId);
                        var resName = await cmdName.ExecuteScalarAsync();
                        manualBilling.PayMode = resName?.ToString() ?? "Cash";
                    }
                }

                // Get Delivery DateTime
                DateTime deliveryDateTime = DeliveryDateTime;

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

                // Discount Calculation
                decimal discountAmt = 0;
                if (!string.IsNullOrEmpty(manualBilling.DiscountType) && manualBilling.Discount.HasValue)
                {
                    if (manualBilling.DiscountType == "Percentage")
                    {
                        discountAmt = (inclusiveTotal * manualBilling.Discount.Value) / 100;
                    }
                    else
                    {
                        discountAmt = manualBilling.Discount.Value;
                    }
                }
                manualBilling.Total = inclusiveTotal - discountAmt;
                manualBilling.Discount = discountAmt; // Storing calculated amount or value? Usually stored as entered.
                // Let's store the entered value in discount column and type in discounttype. 
                // Wait, typically 'discount' column stores the amount reduced. 
                // Let's assume 'discount' is the value and 'discounttype' tells us how to interpret it.
                // But generally TotalAmount in DB is the FINAL amount.
                
                // Saving accurate figures:
                // TotalAmount = Final Payable
                // NetAmount = Exclusive Total
                // Tax = Total Tax
                
                // Insert Vendor Order
                 await using var con = new NpgsqlConnection(_conn);
                 await con.OpenAsync();
                 await using var transaction = await con.BeginTransactionAsync();

                 try
                 {
                    int salesId = 0;
                    var mode = Request.Query["mode"].ToString();
                    bool isEdit = mode == "Edit" && int.TryParse(form["Billing.SalesId"], out salesId) && salesId > 0;

                    if (isEdit)
                    {
                        const string updateSaleSql = @"
                            UPDATE tblvendorsales SET
                                billdate = @BillDate, orderdate = @OrderDate, deliverydate = @DeliveryDate,
                                vendorid = @VendorID, vendor = @Vendor, total = @Total, tax = @Tax,
                                netamount = @NetAmount, discount = @Discount, discounttype = @DiscountType,
                                ordertakenby = @OrderTakenBy, paymode = @PayMode, payid = @PayId,
                                paidamount = @PaidAmount, balanceamount = @BalanceAmount
                            WHERE salesid = @SalesId AND ""CompanyId"" = @CompanyId";

                        await using var updateSaleCmd = new NpgsqlCommand(updateSaleSql, con, transaction);
                        updateSaleCmd.Parameters.AddWithValue("@BillDate", manualBilling.BillDate ?? DateTime.Now);
                        updateSaleCmd.Parameters.AddWithValue("@OrderDate", OrderDate);
                        updateSaleCmd.Parameters.AddWithValue("@DeliveryDate", deliveryDateTime);
                        updateSaleCmd.Parameters.AddWithValue("@VendorID", manualBilling.ContactId ?? 0);
                        updateSaleCmd.Parameters.AddWithValue("@Vendor", vendorName);
                        updateSaleCmd.Parameters.AddWithValue("@Total", manualBilling.Total ?? 0);
                        updateSaleCmd.Parameters.AddWithValue("@Tax", manualBilling.Tax ?? 0);
                        var netAmt = manualBilling.NetAmount ?? 0;
                        updateSaleCmd.Parameters.AddWithValue("@NetAmount", netAmt);
                        updateSaleCmd.Parameters.AddWithValue("@Discount", manualBilling.Discount ?? 0);
                        updateSaleCmd.Parameters.AddWithValue("@DiscountType", manualBilling.DiscountType ?? "Amount");
                        updateSaleCmd.Parameters.AddWithValue("@OrderTakenBy", manualBilling.AttenderNameInput ?? "");
                        
                        var pMode = manualBilling.PayMode;
                        if (string.IsNullOrWhiteSpace(pMode)) pMode = "Cash";

                        decimal finalTotal = manualBilling.Total ?? 0;
                        decimal paidAmt = (pMode.Equals("Credit", StringComparison.OrdinalIgnoreCase)) ? 0 : finalTotal;
                        decimal balAmt = finalTotal - paidAmt;

                        updateSaleCmd.Parameters.AddWithValue("@PayMode", pMode);
                        updateSaleCmd.Parameters.AddWithValue("@PayId", payId);
                        updateSaleCmd.Parameters.AddWithValue("@PaidAmount", paidAmt);
                        updateSaleCmd.Parameters.AddWithValue("@BalanceAmount", balAmt);
                        updateSaleCmd.Parameters.AddWithValue("@SalesId", salesId);
                        updateSaleCmd.Parameters.AddWithValue("@CompanyId", companyId);

                        await updateSaleCmd.ExecuteNonQueryAsync();

                        // Delete existing items to replace
                        const string deleteItemsSql = @"DELETE FROM tbltransvendorsales WHERE salesid = @SalesId AND ""CompanyId"" = @CompanyId";
                        await using var deleteItemsCmd = new NpgsqlCommand(deleteItemsSql, con, transaction);
                        deleteItemsCmd.Parameters.AddWithValue("@SalesId", salesId);
                        deleteItemsCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await deleteItemsCmd.ExecuteNonQueryAsync();
                    }
                    else
                    {
                        const string insertSaleSql = @"
                            INSERT INTO tblvendorsales (
                                ""CompanyId"", billno, orderno, billdate, orderdate, deliverydate,
                                vendorid, vendor, total, tax, netamount, discount, discounttype,
                                ordertakenby, status, cgst, sgst, stotal, issplit, paymode, payid,
                                paidamount, balanceamount
                            )
                            VALUES (
                                @CompanyId, @BillNo, @OrderNo, @BillDate, @OrderDate, @DeliveryDate,
                                @VendorID, @Vendor, @Total, @Tax, @NetAmount, @Discount, @DiscountType,
                                @OrderTakenBy, @Status, 0, 0, @Total, FALSE, @PayMode, @PayId,
                                @PaidAmount, @BalanceAmount
                            )
                            RETURNING salesid;";

                        await using var insertSaleCmd = new NpgsqlCommand(insertSaleSql, con, transaction);
                        insertSaleCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        insertSaleCmd.Parameters.AddWithValue("@BillNo", manualBilling.BillNo ?? "Auto");
                        insertSaleCmd.Parameters.AddWithValue("@OrderNo", manualBilling.OrderNo ?? "");
                        insertSaleCmd.Parameters.AddWithValue("@BillDate", manualBilling.BillDate ?? DateTime.Now);
                        insertSaleCmd.Parameters.AddWithValue("@OrderDate", OrderDate);
                        insertSaleCmd.Parameters.AddWithValue("@DeliveryDate", deliveryDateTime);
                        insertSaleCmd.Parameters.AddWithValue("@VendorID", manualBilling.ContactId ?? 0);
                        insertSaleCmd.Parameters.AddWithValue("@Vendor", vendorName);
                        insertSaleCmd.Parameters.AddWithValue("@Total", manualBilling.Total ?? 0);
                        insertSaleCmd.Parameters.AddWithValue("@Tax", manualBilling.Tax ?? 0);
                        var netAmt = manualBilling.NetAmount ?? 0;
                        insertSaleCmd.Parameters.AddWithValue("@NetAmount", netAmt);
                        insertSaleCmd.Parameters.AddWithValue("@Discount", manualBilling.Discount ?? 0);
                        insertSaleCmd.Parameters.AddWithValue("@DiscountType", manualBilling.DiscountType ?? "Amount");
                        insertSaleCmd.Parameters.AddWithValue("@OrderTakenBy", manualBilling.AttenderNameInput ?? "");
                        var pMode = manualBilling.PayMode;
                        if (string.IsNullOrWhiteSpace(pMode)) pMode = "Cash";

                        var status = (pMode.Equals("Credit", StringComparison.OrdinalIgnoreCase)) ? "Pending Payment" : "Completed";
                        insertSaleCmd.Parameters.AddWithValue("@Status", status); 
                        
                        decimal finalTotal = manualBilling.Total ?? 0;
                        decimal paidAmt = (pMode.Equals("Credit", StringComparison.OrdinalIgnoreCase)) ? 0 : finalTotal;
                        decimal balAmt = finalTotal - paidAmt;

                        insertSaleCmd.Parameters.AddWithValue("@PayMode", pMode); 
                        insertSaleCmd.Parameters.AddWithValue("@PayId", payId); 
                        insertSaleCmd.Parameters.AddWithValue("@PaidAmount", paidAmt);
                        insertSaleCmd.Parameters.AddWithValue("@BalanceAmount", balAmt);
                        insertSaleCmd.Parameters.AddWithValue("@SalesId", salesId);

                        salesId = Convert.ToInt32(await insertSaleCmd.ExecuteScalarAsync());

                        // Update BillNo with SalesId
                        string finalBillNo = salesId.ToString();
                        await using var updateBillNoCmd = new NpgsqlCommand("UPDATE tblvendorsales SET billno = @BillNo WHERE salesid = @SalesId", con, transaction);
                        updateBillNoCmd.Parameters.AddWithValue("@BillNo", finalBillNo);
                        updateBillNoCmd.Parameters.AddWithValue("@SalesId", salesId);
                        await updateBillNoCmd.ExecuteNonQueryAsync();
                    }

                    // Trans Vendor Sales Items
                    const string insertTransSql = @"
                        INSERT INTO tbltransvendorsales (
                            salesid, ""CompanyId"", categoryid, itemid, unitprice,
                            quantity, amount, tax, billdate, cattype, maintainstock, addon
                        )
                        VALUES (
                            @SalesId, @CompanyId, @CategoryId, @ItemId, @UnitPrice,
                            @Quantity, @Amount, @Tax, @BillDate, @CatType, TRUE, FALSE
                        );";

                    foreach (var ts in manualTransSales)
                    {
                        await using var insertTransCmd = new NpgsqlCommand(insertTransSql, con, transaction);
                        insertTransCmd.Parameters.AddWithValue("@SalesId", salesId);
                        insertTransCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        insertTransCmd.Parameters.AddWithValue("@CategoryId", ts.CategoryId ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@ItemId", ts.ItemId ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@UnitPrice", ts.UnitPrice ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@Quantity", ts.Quantity ?? 0); 
                        insertTransCmd.Parameters.AddWithValue("@Amount", ts.Amount ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@Tax", ts.Tax ?? 0);
                        insertTransCmd.Parameters.AddWithValue("@BillDate", manualBilling.BillDate ?? DateTime.Now);
                        insertTransCmd.Parameters.AddWithValue("@CatType", ts.CatType ?? "");

                        await insertTransCmd.ExecuteNonQueryAsync();
                    }

                    // Update Vendor Order Status
                    if (!isEdit && int.TryParse(form["Billing.SalesId"], out var vOrderId) && vOrderId > 0)
                    {
                        const string updateStatusSql = @"UPDATE public.tblvendororder SET orderstatus = 'Completed' WHERE vendororderid = @Id AND ""CompanyId"" = @CompanyId";
                        await using var cmdStatus = new NpgsqlCommand(updateStatusSql, con, transaction);
                        cmdStatus.Parameters.AddWithValue("@Id", vOrderId);
                        cmdStatus.Parameters.AddWithValue("@CompanyId", companyId);
                        await cmdStatus.ExecuteNonQueryAsync();
                    }

                    await transaction.CommitAsync();
                    TempData["PrintBillId"] = salesId;
                    
                    // Clear Session
                    HttpContext.Session.Remove("VendorBilling_OrderId");
                    
                    return RedirectToPage("./VendorOrders_Production");

                 }
                 catch(Exception ex)
                 {
                     await transaction.RollbackAsync();
                     _logger.LogError(ex, "Error saving vendor bill");
                     ErrorMessage = "Failed to save bill: " + ex.Message;
                     await LoadCategories();
                     await LoadVendors();
                     await LoadPaymentModes();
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
                        COALESCE(p.prod_qty, 0) AS ""StockQty""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
                    LEFT JOIN public.tblproductionqty p ON i.""itemid"" = p.itemid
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
                _logger.LogError(ex, "Error ensuring database schema for VendorBilling");
            }
        }
    }
}
