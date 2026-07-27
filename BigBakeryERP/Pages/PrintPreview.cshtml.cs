using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    public static class NumberToWordsHelper
    {
        public static string NumberToWords(decimal number)
        {
            if (number == 0)
                return "Zero";

            if (number < 0)
                return "Minus " + NumberToWords(Math.Abs(number));

            string words = "";

            long intPart = (long)number;
            int decPart = (int)((number - intPart) * 100);

            words = IntegerToWords(intPart);

            if (decPart > 0)
            {
                words += " and " + IntegerToWords(decPart) + " Paise";
            }

            return words + " Only";
        }

        private static string IntegerToWords(long n)
        {
            if (n < 20)
            {
                string[] units = { "", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen" };
                return units[n];
            }

            if (n < 100)
            {
                string[] tens = { "", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety" };
                return tens[n / 10] + ((n % 10 != 0) ? " " + IntegerToWords(n % 10) : "");
            }

            if (n < 1000)
            {
                return IntegerToWords(n / 100) + " Hundred" + ((n % 100 != 0) ? " " + IntegerToWords(n % 100) : "");
            }

            if (n < 100000)
            {
                return IntegerToWords(n / 1000) + " Thousand" + ((n % 1000 != 0) ? " " + IntegerToWords(n % 1000) : "");
            }

            if (n < 10000000)
            {
                return IntegerToWords(n / 100000) + " Lakh" + ((n % 100000 != 0) ? " " + IntegerToWords(n % 100000) : "");
            }

            return IntegerToWords(n / 10000000) + " Crore" + ((n % 10000000 != 0) ? " " + IntegerToWords(n % 10000000) : "");
        }
    }

    public class TaxSummaryViewModel
    {
        public decimal TaxRate { get; set; }
        public decimal TaxableAmount { get; set; }
        public decimal CgstAmount { get; set; }
        public decimal SgstAmount { get; set; }
        public decimal TotalAmount { get; set; }
  
    }

    public class PrintPreviewModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<PrintPreviewModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public PrintPreviewModel(IConfiguration configuration, ILogger<PrintPreviewModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        [BindProperty(SupportsGet = true)]
        public int? BillId { get; set; }

        public Billing Bill { get; set; }
        public List<TransSales> BillItems { get; set; }
        public BranchMaster Branch { get; set; }
        public SubCompany SubCompany { get; set; }
        public List<TaxSummaryViewModel> TaxSummary { get; set; }
        public string PaymentModeName { get; set; }

        public string SalesTypeFromDb { get; set; } = "N/A"; // New property for sales type from DB
        public string BranchCode { get; set; }
        public string BillPrintWithLogo { get; set; }
        public string CurrencyType { get; set; }
        public string CustomerGstNo { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public bool PrintKOT { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public bool IsOriginal { get; set; }

       

        public async Task<IActionResult> OnGetAsync()
        {
            if (BillId == null)
            {
                _logger.LogWarning("BillId is null in PrintPreview.OnGetAsync.");
                return NotFound("Bill ID is required.");
            }

            var tenant = _tenantAccessor.Current;
            if (tenant == null)
            {
                _logger.LogWarning("Tenant is null in PrintPreview.OnGetAsync.");
                return NotFound("Branch information not found.");
            }
            var tenantId = tenant.Id;
            var companyId = tenant.CompanyId;

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Fetch SubCompany Details
            const string subCompanySql = @"SELECT * FROM ""tblsubcompany"" WHERE ""CompanyId"" = @CompanyId";
            await using (var subCompanyCmd = new NpgsqlCommand(subCompanySql, con))
            {
                subCompanyCmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var subCompanyReader = await subCompanyCmd.ExecuteReaderAsync();
                if (await subCompanyReader.ReadAsync())
                {
                    SubCompany = new SubCompany
                    {
                        LogoPath = subCompanyReader.IsDBNull(subCompanyReader.GetOrdinal("LogoPath")) ? null : subCompanyReader.GetString(subCompanyReader.GetOrdinal("LogoPath")).Replace("Logo/", "").TrimStart('/'),
                        Website = subCompanyReader.IsDBNull(subCompanyReader.GetOrdinal("Website")) ? null : subCompanyReader.GetString(subCompanyReader.GetOrdinal("Website")),
                        CustomerCareNo = subCompanyReader.IsDBNull(subCompanyReader.GetOrdinal("CustomerCareNo")) ? null : subCompanyReader.GetString(subCompanyReader.GetOrdinal("CustomerCareNo")),
                        Email = subCompanyReader.IsDBNull(subCompanyReader.GetOrdinal("Email")) ? null : subCompanyReader.GetString(subCompanyReader.GetOrdinal("Email")),
                        SocialMedia = subCompanyReader.IsDBNull(subCompanyReader.GetOrdinal("SocialMedia")) ? null : subCompanyReader.GetString(subCompanyReader.GetOrdinal("SocialMedia"))
                    };
                }
            }

            // Fetch Branch Details
            const string branchSql = @"SELECT * FROM ""tblbranchmaster"" WHERE ""TenantId"" = @TenantId";
            await using (var branchCmd = new NpgsqlCommand(branchSql, con))
            {
                branchCmd.Parameters.AddWithValue("@TenantId", tenantId);
                await using var branchReader = await branchCmd.ExecuteReaderAsync();
                if (await branchReader.ReadAsync())
                {
                    Branch = new BranchMaster
                    {
                        TenantId = branchReader.GetGuid(branchReader.GetOrdinal("TenantId")),
                        BranchName = branchReader.GetString(branchReader.GetOrdinal("BranchName")),
                        Address = branchReader.GetString(branchReader.GetOrdinal("Address")),
                        GSTIN = branchReader.IsDBNull(branchReader.GetOrdinal("GSTIN")) ? null : branchReader.GetString(branchReader.GetOrdinal("GSTIN")),
                        FSSAINo = branchReader.IsDBNull(branchReader.GetOrdinal("FSSAINo")) ? null : branchReader.GetString(branchReader.GetOrdinal("FSSAINo")),
                        MobileNo = branchReader.IsDBNull(branchReader.GetOrdinal("MobileNo")) ? null : branchReader.GetString(branchReader.GetOrdinal("MobileNo"))
                    };
                    BranchCode = branchReader.IsDBNull(branchReader.GetOrdinal("branchcode")) ? "" : branchReader.GetString(branchReader.GetOrdinal("branchcode"));
                }
                else
                {
                    _logger.LogWarning("Branch with TenantId {TenantId} not found.", tenantId);
                    return NotFound("Branch details not found.");
                }
            }

            // Fetch Branch Settings & Currency
            const string settingsSql = @"SELECT billprintwithlogo, currencytype FROM tblbranchsetting WHERE tenantid = @TenantId";
            await using (var settingsCmd = new NpgsqlCommand(settingsSql, con))
            {
                settingsCmd.Parameters.AddWithValue("@TenantId", tenantId);
                await using var settingsReader = await settingsCmd.ExecuteReaderAsync();
                if (await settingsReader.ReadAsync())
                {
                    BillPrintWithLogo = settingsReader.IsDBNull(0) ? "Yes" : settingsReader.GetString(0);
                    CurrencyType = settingsReader.IsDBNull(1) ? "INR" : settingsReader.GetString(1);
                }
                else
                {
                    BillPrintWithLogo = "Yes";
                    CurrencyType = "INR";
                }
            }

            // Fetch Billing Details with customer GST No from contact master
            const string billSql = @"
                SELECT s.*, s.ordertakenby, c.gstno AS customer_gstno 
                FROM ""tblsales"" s
                LEFT JOIN ""tblcontactmaster"" c ON s.contactid = c.contactid
                WHERE s.salesid = @BillId AND s.""TenantId"" = @TenantId";
            await using (var billCmd = new NpgsqlCommand(billSql, con))
            {
                billCmd.Parameters.AddWithValue("@BillId", BillId.Value);
                billCmd.Parameters.AddWithValue("@TenantId", tenantId);
                await using var billReader = await billCmd.ExecuteReaderAsync();
                if (await billReader.ReadAsync())
                {
                    Bill = new Billing
                    {
                        SalesId = billReader.GetInt32(billReader.GetOrdinal("salesid")),
                        BillNo = billReader.GetString(billReader.GetOrdinal("billno")),
                        BillDate = billReader.GetDateTime(billReader.GetOrdinal("billdate")),
                        CustomerName = billReader.IsDBNull(billReader.GetOrdinal("customername")) ? null : billReader.GetString(billReader.GetOrdinal("customername")),
                        Total = billReader.GetDecimal(billReader.GetOrdinal("total")),
                        Tax = billReader.GetDecimal(billReader.GetOrdinal("tax")),
                        NetAmount = billReader.GetDecimal(billReader.GetOrdinal("netamount")),
                        Cgst = billReader.IsDBNull(billReader.GetOrdinal("cgst")) ? 0 : billReader.GetDecimal(billReader.GetOrdinal("cgst")),
                        Sgst = billReader.IsDBNull(billReader.GetOrdinal("sgst")) ? 0 : billReader.GetDecimal(billReader.GetOrdinal("sgst")),
                        Discount = billReader.IsDBNull(billReader.GetOrdinal("discount")) ? 0 : billReader.GetDecimal(billReader.GetOrdinal("discount")),
                        SalesTypeId = billReader.IsDBNull(billReader.GetOrdinal("salestypeid")) ? (int?)null : billReader.GetInt32(billReader.GetOrdinal("salestypeid")),
                        IPayMode = billReader.IsDBNull(billReader.GetOrdinal("ipaymode")) ? (int?)null : billReader.GetInt32(billReader.GetOrdinal("ipaymode")),
                        EmpId = billReader.IsDBNull(billReader.GetOrdinal("empid")) ? (int?)null : billReader.GetInt32(billReader.GetOrdinal("empid")),
                        OrderTakenBy = billReader.IsDBNull(billReader.GetOrdinal("ordertakenby")) ? null : billReader.GetString(billReader.GetOrdinal("ordertakenby")),
                        IsSplit =  !billReader.IsDBNull(billReader.GetOrdinal("issplit")) && billReader.GetBoolean(billReader.GetOrdinal("issplit"))
                    };
                    CustomerGstNo = billReader.IsDBNull(billReader.GetOrdinal("customer_gstno")) ? "" : billReader.GetString(billReader.GetOrdinal("customer_gstno"));
                }
                else
                {
                    _logger.LogWarning("Bill with ID {BillId} not found for Tenant ID {TenantId}.", BillId.Value, tenantId);
                    return NotFound("Bill not found.");
                }
            }

            if (Bill != null)
            {
                 // Fetch SalesType from tblsalestypemaster
                if (Bill.SalesTypeId.HasValue) 
                {
                    const string salesTypeSql = @"SELECT salestype FROM tblsalestypemaster WHERE salestypeid = @SalesTypeId";
                    await using (var salesTypeCmd = new NpgsqlCommand(salesTypeSql, con))
                    {
                        salesTypeCmd.Parameters.AddWithValue("@SalesTypeId", Bill.SalesTypeId.Value);
                        var salesTypeResult = await salesTypeCmd.ExecuteScalarAsync();
                        if (salesTypeResult != null)
                        {
                            SalesTypeFromDb = salesTypeResult.ToString();
                        }
                    }
                }

                PaymentModeName = "N/A";
                if (Bill.IsSplit == true)
                {
                    const string splitSql = @"
                        SELECT string_agg(pm.paymentmode || ' : ' || tp.amount, ', ') 
                        FROM tbltranspayment tp 
                        JOIN tblpaymentmode pm ON tp.paymentmodeid = pm.paymentid 
                        WHERE tp.salesid = @BillId";
                    
                    await using (var splitCmd = new NpgsqlCommand(splitSql, con))
                    {
                        splitCmd.Parameters.AddWithValue("@BillId", Bill.SalesId); 
                        var result = await splitCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            PaymentModeName = result.ToString();
                        }
                    }
                }
                else if (Bill.IPayMode.HasValue)
                {
                    const string paymodeSql = @"SELECT ""paymentmode"" FROM tblpaymentmode WHERE paymentid = @PaymentId";
                    await using (var paymodeCmd = new NpgsqlCommand(paymodeSql, con))
                    {
                        paymodeCmd.Parameters.AddWithValue("@PaymentId", Bill.IPayMode.Value);
                        var result = await paymodeCmd.ExecuteScalarAsync();
                        if (result != null)
                        {
                            PaymentModeName = result.ToString();
                        }
                    }
                }
            }

            // Fetch Bill Items (TransSales)
            BillItems = new List<TransSales>();
            const string itemsSql = @"
                SELECT 
                    ts.*, 
                    i.itemname, 
                    COALESCE(u.""UomName"", i.uom) as uom 
                FROM ""tbltranssales"" ts 
                JOIN ""tblitems"" i ON ts.itemid = i.itemid 
                LEFT JOIN ""tbluom"" u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND i.""CompanyId"" = u.""CompanyId""
                WHERE ts.salesid = @BillId";
            await using (var itemsCmd = new NpgsqlCommand(itemsSql, con))
            {
                itemsCmd.Parameters.AddWithValue("@BillId", BillId.Value);
                await using var itemsReader = await itemsCmd.ExecuteReaderAsync();
                while (await itemsReader.ReadAsync())
                {
                     BillItems.Add(new TransSales
                    {
                        ItemName = itemsReader.GetString(itemsReader.GetOrdinal("itemname")),
                        Uom = itemsReader.IsDBNull(itemsReader.GetOrdinal("uom")) ? "" : itemsReader.GetString(itemsReader.GetOrdinal("uom")),
                        Quantity = itemsReader.GetDecimal(itemsReader.GetOrdinal("quantity")),
                        UnitPrice = itemsReader.GetDecimal(itemsReader.GetOrdinal("unitprice")),
                        Amount = itemsReader.GetDecimal(itemsReader.GetOrdinal("amount")),
                        Tax = itemsReader.IsDBNull(itemsReader.GetOrdinal("tax")) ? 0 : itemsReader.GetDecimal(itemsReader.GetOrdinal("tax"))
                    });
                }
            }

            // Calculate Tax Summary
            TaxSummary = BillItems
                .GroupBy(item => item.Tax ?? 0)
                .Select(g => {
                    var totalAmount = g.Sum(i => i.Amount ?? 0);
                    var taxRate = g.Key;
                    var taxableAmount = totalAmount / (1 + taxRate / 100);
                    var totalTax = totalAmount - taxableAmount;
                    return new TaxSummaryViewModel
                    {
                        TaxRate = taxRate,
                        TaxableAmount = Math.Round(taxableAmount, 2),
                        CgstAmount = Math.Round(totalTax / 2, 2),
                        SgstAmount = Math.Round(totalTax / 2, 2),
                        TotalAmount = Math.Round(totalAmount, 2)
                    };
                })
                .ToList();

            return Page();
        }
    }
}