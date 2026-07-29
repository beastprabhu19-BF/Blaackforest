using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Models;
using BigBakeryERP.Api.Services;
using System.Globalization;
using System.Linq; // Added for .Any() and .Sum()

namespace BigBakeryERP.Pages
{
    public class OCPrintModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OCPrintModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty(SupportsGet = true)]
        public int OrderId { get; set; }

        public Order Order { get; set; }
        public BranchMaster Branch { get; set; }
        public string PaymentModeName { get; set; }
        public string DeliveryLocationName { get; set; }
        public List<TransOrder> TransOrders { get; set; }
        public List<PaymentHistoryDto> PaymentHistory { get; set; } = new List<PaymentHistoryDto>();
        public string? CustomerGstNo { get; set; }

        public class PaymentHistoryDto
        {
            public DateTime Date { get; set; }
            public decimal Amount { get; set; }
            public string Type { get; set; }
            public string Mode { get; set; }
        }

        public OCPrintModel(IConfiguration configuration, ILogger<OCPrintModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            TransOrders = new List<TransOrder>();
        }

        private decimal? SafeParseDecimal(NpgsqlDataReader reader, string columnName)
        {
            try
            {
                int ordinal = reader.GetOrdinal(columnName);
                if (reader.IsDBNull(ordinal))
                {
                    return null;
                }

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

                _logger.LogWarning("Unknown or unhandled data type '{TypeName}' for column {ColumnName}. Trying to parse as string.", typeName, columnName);
                string fallbackString = reader.GetString(ordinal);
                if (decimal.TryParse(fallbackString, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal fallbackResult))
                {
                    return fallbackResult;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not parse decimal from column {ColumnName}", columnName);
            }

            return null;
        }

        private static int? GetSetNoFromReader(NpgsqlDataReader reader)
        {
            try
            {
                int setNoOrdinal = reader.GetOrdinal("setno");
                if (!reader.IsDBNull(setNoOrdinal))
                    return reader.GetInt32(setNoOrdinal);
            }
            catch { }

            try
            {
                int setIdOrdinal = reader.GetOrdinal("setid");
                if (!reader.IsDBNull(setIdOrdinal))
                    return reader.GetInt32(setIdOrdinal);
            }
            catch { }

            return null;
        }

        public async Task<IActionResult> OnGetAsync(int? id, int? orderId)
        {
            if (orderId == null && id.HasValue)
            {
                orderId = id.Value;
            }

            // Check TempData if parameters are missing
            if (orderId == null && TempData["PrintOrderId"] != null)
            {
                if (int.TryParse(TempData["PrintOrderId"].ToString(), out int tempId))
                {
                    orderId = tempId;
                    TempData.Keep("PrintOrderId");
                }
            }

            if (orderId == null && OrderId > 0)
            {
                orderId = OrderId;
            }

            if (orderId == null)
            {
                return NotFound("Order ID is required.");
            }

            OrderId = orderId.Value;

            var tenant = _tenantAccessor.Current;
            if (tenant == null)
            {
                _logger.LogWarning("Tenant is null in OCPrint.OnGetAsync.");
                return NotFound("Branch information not found.");
            }
            var tenantId = tenant.Id;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Branch Details
                const string branchSql = @"SELECT * FROM ""tblbranchmaster"" WHERE ""TenantId"" = @TenantId";
                await using (var branchCmd = new NpgsqlCommand(branchSql, con))
                {
                    branchCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    await using var branchReader = await branchCmd.ExecuteReaderAsync();
                    if (await branchReader.ReadAsync())
                    {
                        Branch = new BranchMaster
                        {
                            BranchName = branchReader.GetString(branchReader.GetOrdinal("BranchName")),
                            Address = branchReader.GetString(branchReader.GetOrdinal("Address")),
                            MobileNo = branchReader.IsDBNull(branchReader.GetOrdinal("MobileNo")) ? null : branchReader.GetString(branchReader.GetOrdinal("MobileNo")),
                            GSTIN = branchReader.IsDBNull(branchReader.GetOrdinal("GSTIN")) ? null : branchReader.GetString(branchReader.GetOrdinal("GSTIN")),
                            Email = branchReader.IsDBNull(branchReader.GetOrdinal("Email")) ? null : branchReader.GetString(branchReader.GetOrdinal("Email"))
                        };
                    }
                    else
                    {
                        _logger.LogWarning("Branch with TenantId {TenantId} not found.", tenantId);
                        return NotFound("Branch details not found.");
                    }
                }

                // 2. Fetch Order Details
                const string orderSql = @"
                    SELECT o.*, COALESCE(c.gstno, (SELECT gstno FROM public.tblcontactmaster WHERE mobileno = o.ordermobileno AND ""TenantId"" = o.""TenantId"" AND isdelete = 0 LIMIT 1)) AS customer_gstno
                    FROM tblorder o
                    LEFT JOIN tblcontactmaster c ON o.contactid = c.contactid
                    WHERE o.orderid = @OrderId AND o.""TenantId"" = @TenantId";

                await using (var cmd = new NpgsqlCommand(orderSql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", OrderId);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        CustomerGstNo = reader.IsDBNull(reader.GetOrdinal("customer_gstno")) ? null : reader.GetString(reader.GetOrdinal("customer_gstno"));
                        Order = new Order
                        {
                            OrderId = reader.GetInt32(reader.GetOrdinal("orderid")),
                            OrderDate = reader.GetDateTime(reader.GetOrdinal("orderdate")),
                            BookNo = reader.IsDBNull(reader.GetOrdinal("bookno")) ? null : reader.GetString(reader.GetOrdinal("bookno")),
                            OrderMobileNo = reader.GetString(reader.GetOrdinal("ordermobileno")),
                            OrderCustomerName = reader.GetString(reader.GetOrdinal("ordercustomername")),
                            DeliveryDate = reader.IsDBNull(reader.GetOrdinal("deliverydate")) ? (DateTime?)null : reader.GetDateTime(reader.GetOrdinal("deliverydate")),
                            DeliveryTime = reader.IsDBNull(reader.GetOrdinal("deliverytime")) ? null : reader.GetString(reader.GetOrdinal("deliverytime")),
                            OrderAlternativeNo = reader.IsDBNull(reader.GetOrdinal("orderalternativeno")) ? null : reader.GetString(reader.GetOrdinal("orderalternativeno")),
                            OrderTakenBy = reader.IsDBNull(reader.GetOrdinal("ordertakenby")) ? null : reader.GetString(reader.GetOrdinal("ordertakenby")),
                            PickupLocation = reader.IsDBNull(reader.GetOrdinal("pickuplocation")) ? null : reader.GetString(reader.GetOrdinal("pickuplocation")),
                            Address = reader.IsDBNull(reader.GetOrdinal("address")) ? null : reader.GetString(reader.GetOrdinal("address")),
                            Ceremonies = reader.IsDBNull(reader.GetOrdinal("ceremonies")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("ceremonies")),
                            PayType = reader.IsDBNull(reader.GetOrdinal("paytype")) ? null : reader.GetString(reader.GetOrdinal("paytype")),
                            IPayMode = reader.IsDBNull(reader.GetOrdinal("ipaymode")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("ipaymode")),
                            Notes = reader.IsDBNull(reader.GetOrdinal("notes")) ? null : reader.GetString(reader.GetOrdinal("notes")),
                            Message = reader.IsDBNull(reader.GetOrdinal("message")) ? null : reader.GetString(reader.GetOrdinal("message")),

                            Advance = SafeParseDecimal(reader, "advance"),
                            DiscountAmount = SafeParseDecimal(reader, "discountamount"),
                            Total = SafeParseDecimal(reader, "total"),
                            Balance = SafeParseDecimal(reader, "balance"),
                            BalanceToBePaid = SafeParseDecimal(reader, "balancetobepaid"),
                            Cgst = SafeParseDecimal(reader, "cgst"),
                            Sgst = SafeParseDecimal(reader, "sgst"),
                            NetAmount = SafeParseDecimal(reader, "total"),
                            IsSplit = reader.IsDBNull(reader.GetOrdinal("issplit")) ? false : reader.GetBoolean(reader.GetOrdinal("issplit"))
                        };
                    }
                    else
                    {
                        _logger.LogWarning("Order with ID {OrderId} not found for Tenant {TenantId}.", OrderId, tenantId);
                        return NotFound("Order not found for this branch.");
                    }
                }

                // 2.5 Fetch Payment History (Multi-Payment Support)
                // --- Load Transaction History from tblorderpaymenttransaction ---
                const string txHistorySql = @"
                    SELECT t.transdate, t.amount, t.paytype, COALESCE(p.paymentmode, 'Split Payment') as mode
                    FROM public.tblorderpaymenttransaction t
                    LEFT JOIN public.tblpaymentmode p ON t.paymodeid = p.paymentid
                    WHERE t.orderid = @OrderId
                    ORDER BY t.transdate ASC, t.transid ASC";

                await using (var txCmd = new NpgsqlCommand(txHistorySql, con))
                {
                    txCmd.Parameters.AddWithValue("@OrderId", OrderId);
                    await using var txReader = await txCmd.ExecuteReaderAsync();
                    while (await txReader.ReadAsync())
                    {
                        PaymentHistory.Add(new PaymentHistoryDto
                        {
                            Date = txReader.GetDateTime(0),
                            Amount = txReader.GetDecimal(1),
                            Type = txReader.IsDBNull(2) ? "N/A" : txReader.GetString(2),
                            Mode = txReader.IsDBNull(3) ? "Cash" : txReader.GetString(3)
                        });
                    }
                }

                // Fallback for legacy orders if no tblorderpaymenttransaction found
                if (!PaymentHistory.Any())
                {
                    if (Order != null && Order.IsSplit)
                    {
                        const string splitSql = @"
                            SELECT tp.amount, pm.paymentmode, o.orderdate, o.paytype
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
                                    Mode = splitReader.GetString(1),
                                    Type = splitReader.IsDBNull(3) ? "N/A" : splitReader.GetString(3)
                                });
                            }
                        }
                    }
                    else if (Order != null && Order.Advance.HasValue && Order.Advance > 0)
                    {
                        string singleMode = "N/A";
                        if (Order.IPayMode.HasValue)
                        {
                            const string paymodeSql = @"SELECT paymentmode FROM tblpaymentmode WHERE paymentid = @PaymentId";
                            await using (var paymodeCmd = new NpgsqlCommand(paymodeSql, con))
                            {
                                paymodeCmd.Parameters.AddWithValue("@PaymentId", Order.IPayMode.Value);
                                var res = await paymodeCmd.ExecuteScalarAsync();
                                if (res != null) singleMode = res.ToString();
                            }
                        }
                        PaymentHistory.Add(new PaymentHistoryDto
                        {
                            Date = Order.OrderDate,
                            Amount = Order.Advance.Value,
                            Mode = singleMode,
                            Type = Order.PayType ?? "N/A"
                        });
                    }
                }

                DeliveryLocationName = Order?.PickupLocation;
                if (Order != null && !string.IsNullOrEmpty(Order.PickupLocation))
                {
                    const string locationSql = @"SELECT ""BranchCode"", ""BranchName"" FROM tblbranchmaster WHERE ""BranchCode"" = @BranchCode";
                    await using (var locationCmd = new NpgsqlCommand(locationSql, con))
                    {
                        locationCmd.Parameters.AddWithValue("@BranchCode", Order.PickupLocation);
                        await using var reader = await locationCmd.ExecuteReaderAsync();
                        if (await reader.ReadAsync())
                        {
                            DeliveryLocationName = $"{reader.GetString(reader.GetOrdinal("BranchName"))}";
                        }
                    }
                }

                // 3. Fetch Transaction Order Details
                const string transOrderSql = "SELECT * FROM tbltransorder WHERE orderid = @OrderId";
                await using (var cmd = new NpgsqlCommand(transOrderSql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", OrderId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var transOrder = new TransOrder
                        {
                            TransId = reader.GetInt32(reader.GetOrdinal("transid")),
                            CatType = reader.IsDBNull(reader.GetOrdinal("cattype")) ? null : reader.GetString(reader.GetOrdinal("cattype")),
                            Flavour = reader.IsDBNull(reader.GetOrdinal("flavour")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("flavour")),
                            ShapeId = reader.IsDBNull(reader.GetOrdinal("shapeid")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("shapeid")),
                            SetId = GetSetNoFromReader(reader),
                            ModelNo = reader.IsDBNull(reader.GetOrdinal("modelno")) ? null : reader.GetString(reader.GetOrdinal("modelno")),
                            ModelImgPath = reader.IsDBNull(reader.GetOrdinal("modelimgpath")) ? null : reader.GetString(reader.GetOrdinal("modelimgpath")),
                            MessageOnCake = reader.IsDBNull(reader.GetOrdinal("messageoncake")) ? null : reader.GetString(reader.GetOrdinal("messageoncake")),
                            SplInstruction = reader.IsDBNull(reader.GetOrdinal("splinstruction")) ? null : reader.GetString(reader.GetOrdinal("splinstruction")),
                            UploadPhoto = reader.IsDBNull(reader.GetOrdinal("uploadphoto")) ? null : reader.GetString(reader.GetOrdinal("uploadphoto")),
                            Reference1 = reader.IsDBNull(reader.GetOrdinal("reference1")) ? null : reader.GetString(reader.GetOrdinal("reference1")),
                            Reference2 = reader.IsDBNull(reader.GetOrdinal("reference2")) ? null : reader.GetString(reader.GetOrdinal("reference2")),
                            SetNarration = reader.IsDBNull(reader.GetOrdinal("setnarration")) ? null : reader.GetString(reader.GetOrdinal("setnarration")),
                            ShapeRate = SafeParseDecimal(reader, "shaperate"),
                            SubShapeRate = SafeParseDecimal(reader, "subshaperate"),
                            Qty = SafeParseDecimal(reader, "qty"),
                            Rate = SafeParseDecimal(reader, "rate"),
                            Amount = SafeParseDecimal(reader, "amount"),
                            Gst = SafeParseDecimal(reader, "gst")
                        };
                        TransOrders.Add(transOrder);
                    }
                    if (Order != null && TransOrders.Any())
                    {
                        Order.Total = TransOrders.Sum(item => item.Amount ?? 0);
                        _logger.LogInformation("Overwriting Order.Total with calculated sum: {Sum}", Order.Total);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching data for OCPrint with OrderId {OrderId}", OrderId);
                return Page();
            }

            return Page();
        }
    }
}