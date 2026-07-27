using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq; // For .Sum()
using System.Threading.Tasks;
using BigBakeryERP.Api.Services; // For ITenantAccessor
using BigBakeryERP.Models; // <-- You must create these models (see below)
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class OFPrintModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OFPrintModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty(SupportsGet = true)]
        public int OrderId { get; set; } // Gets 'orderid' from the URL

        // Properties to hold all the data for the frontend
        public BranchMaster Branch { get; set; }
        public Order Order { get; set; } // <-- This model must have the new properties (see notes)
        public List<TransOrder> TransOrders { get; set; }
        public string PaymentModeName { get; set; }
        public string BalancePaymentModeName { get; set; } // For balance payment
        public string DeliveryLocationName { get; set; }
        public SubCompany SubCompany { get; set; }
        public List<PaymentHistoryDto> PaymentHistory { get; set; } = new List<PaymentHistoryDto>();

        public class PaymentHistoryDto
        {
            public DateTime Date { get; set; }
            public decimal Amount { get; set; }
            public string Mode { get; set; }
        }

        public OFPrintModel(IConfiguration configuration, ILogger<OFPrintModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            TransOrders = new List<TransOrder>();
        }

        public async Task<IActionResult> OnGetAsync(int? orderId, int? balancePayMode)
        {
            // Check TempData if parameters are missing
            if (orderId == null && TempData["PrintOrderId"] != null)
            {
                if (int.TryParse(TempData["PrintOrderId"].ToString(), out int tempId))
                {
                    orderId = tempId;
                    TempData.Keep("PrintOrderId");
                }
            }

            if (balancePayMode == null && TempData["PrintBalancePayMode"] != null)
            {
                if (int.TryParse(TempData["PrintBalancePayMode"].ToString(), out int tempMode))
                {
                    balancePayMode = tempMode;
                    TempData.Keep("PrintBalancePayMode");
                }
            }

            if (orderId == null)
            {
                _logger.LogWarning("OrderId is required for OFPrint.");
                return NotFound("Order ID is required.");
            }
            OrderId = orderId.Value;

            var tenant = _tenantAccessor.Current;
            if (tenant == null)
            {
                _logger.LogWarning("Tenant could not be found for OFPrint.");
                return NotFound("Branch information not found.");
            }
            var tenantId = tenant.Id;
            var companyId = tenant.CompanyId; // <-- ADD THIS LINE

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Branch Details (No changes)
                const string branchSql = @"
                    SELECT ""BranchName"", ""Address"", ""MobileNo"", ""GSTIN"", ""FSSAINo"" 
                    FROM ""tblbranchmaster"" 
                    WHERE ""TenantId"" = @TenantId 
                    LIMIT 1";

                await using (var branchCmd = new NpgsqlCommand(branchSql, con))
                {
                    branchCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    await using var reader = await branchCmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Branch = new BranchMaster
                        {
                            BranchName = reader.GetString(reader.GetOrdinal("BranchName")),
                            Address = reader.GetString(reader.GetOrdinal("Address")),
                            MobileNo = reader.IsDBNull(reader.GetOrdinal("MobileNo")) ? null : reader.GetString(reader.GetOrdinal("MobileNo")),
                            GSTIN = reader.IsDBNull(reader.GetOrdinal("GSTIN")) ? null : reader.GetString(reader.GetOrdinal("GSTIN")),
                            FSSAINo = reader.IsDBNull(reader.GetOrdinal("FSSAINo")) ? null : reader.GetString(reader.GetOrdinal("FSSAINo"))
                        };
                    }
                    else
                    {
                        _logger.LogWarning("Branch with TenantId {TenantId} not found.", tenantId);
                        return NotFound("Branch details not found.");
                    }
                }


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
                // 2. Fetch Main Order Details
                // --- MODIFIED SQL ---
                // Added: stotal, advancedate, balancedate, balance
                // Removed: balancetobepaid
                const string orderSql = @"
                    SELECT 
                        ""ordercustomername"", ""ordermobileno"", ""bookno"", ""deliverydate"", 
                        ""orderid"", ""orderdate"", ""pickuplocation"", ""cgst"", ""sgst"", 
                        ""total"", ""advance"", ""balance"", ""ipaymode"", ""ordertakenby"",
                        ""stotal"", ""advancedate"", ""balancedate"", ""issplit""
                    FROM tblorder
                    WHERE orderid = @OrderId AND ""TenantId"" = @TenantId";

                await using (var cmd = new NpgsqlCommand(orderSql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", OrderId);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        // --- MODIFIED Object Instantiation ---
                        Order = new Order
                        {
                            OrderCustomerName = reader.GetString(reader.GetOrdinal("ordercustomername")),
                            OrderMobileNo = reader.GetString(reader.GetOrdinal("ordermobileno")),
                            BookNo = reader.IsDBNull(reader.GetOrdinal("bookno")) ? null : reader.GetString(reader.GetOrdinal("bookno")),
                            DeliveryDate = reader.IsDBNull(reader.GetOrdinal("deliverydate")) ? (DateTime?)null : reader.GetDateTime(reader.GetOrdinal("deliverydate")),
                            OrderId = reader.GetInt32(reader.GetOrdinal("orderid")),
                            OrderDate = reader.GetDateTime(reader.GetOrdinal("orderdate")),
                            PickupLocation = reader.IsDBNull(reader.GetOrdinal("pickuplocation")) ? null : reader.GetString(reader.GetOrdinal("pickuplocation")),
                            Cgst = SafeParseDecimal(reader, "cgst"),
                            Sgst = SafeParseDecimal(reader, "sgst"),

                            // Mapped stotal -> Total (for SubTotal field)
                            Total = SafeParseDecimal(reader, "stotal"),
                            // Mapped total -> NetAmount (for Grand Total field)
                            NetAmount = SafeParseDecimal(reader, "total"),

                            Advance = SafeParseDecimal(reader, "advance"),

                            // Mapped balance -> BalanceToBePaid (to match Razor page)
                            BalanceToBePaid = SafeParseDecimal(reader, "balance"),

                            IPayMode = reader.IsDBNull(reader.GetOrdinal("ipaymode")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("ipaymode")),
                            OrderTakenBy = reader.IsDBNull(reader.GetOrdinal("ordertakenby")) ? null : reader.GetString(reader.GetOrdinal("ordertakenby")),

                            // --- NEW MAPPINGS --- 
                            // (Assumes 'Order' model has AdvanceDate and BalanceDate properties)
                            AdvanceDate = reader.IsDBNull(reader.GetOrdinal("advancedate")) ? (DateTime?)null : reader.GetDateTime(reader.GetOrdinal("advancedate")),
                            BalanceDate = reader.IsDBNull(reader.GetOrdinal("balancedate")) ? (DateTime?)null : reader.GetDateTime(reader.GetOrdinal("balancedate")),
                            IsSplit = reader.IsDBNull(reader.GetOrdinal("issplit")) ? false : reader.GetBoolean(reader.GetOrdinal("issplit"))
                        };
                    }
                    else
                    {
                        _logger.LogWarning("Order with ID {OrderId} not found for Tenant {TenantId}.", OrderId, tenantId);
                        return NotFound("Order not found.");
                    }
                }

                // 3. Fetch Payment Mode Name (No changes)
                PaymentModeName = "N/A";
                if (Order.IPayMode.HasValue)
                {
                    const string paymodeSql = @"SELECT ""paymentmode"" FROM tblpaymentmode WHERE paymentid = @PaymentId";
                    await using (var paymodeCmd = new NpgsqlCommand(paymodeSql, con))
                    {
                        paymodeCmd.Parameters.AddWithValue("@PaymentId", Order.IPayMode.Value);
                        var result = await paymodeCmd.ExecuteScalarAsync();
                        if (result != null)
                        {
                            PaymentModeName = result.ToString();
                        }
                    }
                }

                // --- 3.5 Multi-Payment History ---
                if (Order.IsSplit)
                {
                    const string splitSql = @"
                        SELECT tp.amount, pm.paymentmode, o.orderdate
                        FROM tbltranspayment tp
                        JOIN tblpaymentmode pm ON tp.paymentmodeid = pm.paymentid
                        JOIN tblorder o ON tp.orderid = o.orderid
                        WHERE tp.orderid = @OrderId";
                    await using (var splitCmd = new NpgsqlCommand(splitSql, con))
                    {
                        splitCmd.Parameters.AddWithValue("@OrderId", OrderId);
                        await using var splitReader = await splitCmd.ExecuteReaderAsync();
                        while (await splitReader.ReadAsync())
                        {
                            PaymentHistory.Add(new PaymentHistoryDto
                            {
                                Date = splitReader.GetDateTime(2),
                                Amount = splitReader.GetDecimal(0),
                                Mode = splitReader.GetString(1)
                            });
                        }
                    }
                }
                else if (Order.Advance.HasValue && Order.Advance > 0)
                {
                    PaymentHistory.Add(new PaymentHistoryDto
                    {
                        Date = Order.AdvanceDate ?? Order.OrderDate,
                        Amount = Order.Advance.Value,
                        Mode = PaymentModeName
                    });
                }

                // Fetch Balance Payment Mode Name if provided
                BalancePaymentModeName = PaymentModeName; // Default to same as advance
                if (balancePayMode.HasValue)
                {
                    const string balancePaymodeSql = @"SELECT ""paymentmode"" FROM tblpaymentmode WHERE paymentid = @PaymentId";
                    await using (var balancePaymodeCmd = new NpgsqlCommand(balancePaymodeSql, con))
                    {
                        balancePaymodeCmd.Parameters.AddWithValue("@PaymentId", balancePayMode.Value);
                        var result = await balancePaymodeCmd.ExecuteScalarAsync();
                        if (result != null)
                        {
                            BalancePaymentModeName = result.ToString();
                        }
                    }
                }

                // 4. Fetch Delivery Location Name (No changes)
                DeliveryLocationName = Order.PickupLocation; // Default to code
                if (!string.IsNullOrEmpty(Order.PickupLocation))
                {
                    const string locationSql = @"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""BranchCode"" = @BranchCode";
                    await using (var locationCmd = new NpgsqlCommand(locationSql, con))
                    {
                        locationCmd.Parameters.AddWithValue("@BranchCode", Order.PickupLocation);
                        var result = await locationCmd.ExecuteScalarAsync();
                        if (result != null)
                        {
                            DeliveryLocationName = result.ToString();
                        }
                    }
                }

                // 5. Fetch Transaction Order Items
                // --- MODIFIED SQL ---
                // Added: unitmrp, mrpamount
                // Removed: rate, amount
                const string transOrderSql = @"
                    SELECT ""setnarration"", ""gst"", ""unitmrp"", ""qty"", ""mrpamount""
                    FROM tbltransorder 
                    WHERE orderid = @OrderId";

                await using (var cmd = new NpgsqlCommand(transOrderSql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", OrderId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        // --- MODIFIED Object Instantiation ---
                        TransOrders.Add(new TransOrder
                        {
                            SetNarration = reader.IsDBNull(reader.GetOrdinal("setnarration")) ? "Item" : reader.GetString(reader.GetOrdinal("setnarration")),
                            Gst = SafeParseDecimal(reader, "gst"),
                            // Mapped unitmrp -> Rate
                            Rate = SafeParseDecimal(reader, "unitmrp"),
                            Qty = SafeParseDecimal(reader, "qty"),
                            // Mapped mrpamount -> Amount
                            Amount = SafeParseDecimal(reader, "mrpamount")
                        });
                    }
                }

                // --- SECTION 6 DELETED ---
                // SubTotal is now fetched directly from tblorder.stotal, no calculation needed.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching data for OFPrint with OrderId {OrderId}", OrderId);
                return Page();
            }

            return Page();
        }

        // --- Helper Function (No changes) ---
        private decimal? SafeParseDecimal(NpgsqlDataReader reader, string columnName)
        {
            try
            {
                int ordinal = reader.GetOrdinal(columnName);
                if (reader.IsDBNull(ordinal)) return null;

                var typeName = reader.GetDataTypeName(ordinal).ToLower();

                if (typeName.Contains("numeric") || typeName.Contains("decimal") || typeName.Contains("money") || typeName.Contains("double") || typeName.Contains("real") || typeName.Contains("int"))
                {
                    return reader.GetDecimal(ordinal);
                }
                else if (typeName.Contains("varchar") || typeName.Contains("char") || typeName.Contains("text"))
                {
                    string stringValue = reader.GetString(ordinal);
                    if (decimal.TryParse(stringValue, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal result))
                    {
                        return result;
                    }
                    return null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not parse decimal from column {ColumnName}", columnName);
            }
            return null;
        }
    }
}