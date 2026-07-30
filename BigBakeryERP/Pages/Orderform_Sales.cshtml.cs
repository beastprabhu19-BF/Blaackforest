using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using BigBakeryERP.Models;
using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Linq;
using System.Globalization;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Api.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.Text.RegularExpressions;
using BigBakeryERP.Services;
using System.IO;
using Microsoft.AspNetCore.Http;

namespace BigBakeryERP.Pages
{
    public class OrderformModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OrderformModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        [BindProperty]
        public Order Order { get; set; }

        [BindProperty(SupportsGet = true)]
        public string Handler { get; set; }

        public string ItemsJson { get; set; } = string.Empty;
        public string CompositeOrderItemsJson { get; set; } = string.Empty;
        public List<SelectListItem> Shapes { get; set; }
        public List<SelectListItem> CakeModels { get; set; }
        public List<SelectListItem> Occasions { get; set; }
        public List<SelectListItem> Branches { get; set; }
        public List<SelectListItem> PaymentModes { get; set; }
        public List<SelectListItem> Attenders { get; set; }

        public string TransOrdersJson { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
        public string CakeModelsJson { get; set; } = "[]";
        public string ShapesJson { get; set; } = "[]";
        public string AddonItemsJson { get; set; } = "[]";

        [BindProperty]
        public string SplitPaymentsJson { get; set; } = "[]";

        [BindProperty]
        public string GstNo { get; set; } = "";

        [BindProperty]
        public IFormFile? VoiceAudioFile { get; set; }

        [BindProperty]
        public string? VoiceAudioBase64 { get; set; }

        public string? ExistingVoiceMsgUrl { get; set; }

        public List<OrderPaymentTransactionDto> PaymentTransactions { get; set; } = new();
        public int PaymentCount { get; set; }
        public string DeliveryStatus { get; set; } = "Pending";
        public string PosAttenderCheck { get; set; } = "No";

        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool IsOrderDisabled { get; set; } = false;
        public string DayCloseTimeSetting { get; set; }

        [BindProperty(SupportsGet = true)]
        public bool IsPaymentMode { get; set; }

        public OrderformModel(IConfiguration configuration, ILogger<OrderformModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            Order = new Order
            {
                PayType = "advance",
                DiscountType = "percent"
            };
        }

        public class PaymentSplitDto
        {
            public int PaymentModeId { get; set; }
            public decimal Amount { get; set; }
        }

        private async Task EnsureDatabaseColumns()
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand();
                cmd.Connection = con;
                cmd.CommandText = "ALTER TABLE tblorder ADD COLUMN IF NOT EXISTS issplit BOOLEAN DEFAULT FALSE;";
                await cmd.ExecuteNonQueryAsync();
                cmd.CommandText = "ALTER TABLE tbltranspayment ADD COLUMN IF NOT EXISTS orderid INTEGER;";
                await cmd.ExecuteNonQueryAsync();
                cmd.CommandText = "ALTER TABLE tbltranspayment ALTER COLUMN salesid DROP NOT NULL;";
                await cmd.ExecuteNonQueryAsync();

                cmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS public.tblorderpaymenttransaction (
                        transid SERIAL PRIMARY KEY,
                        orderid INTEGER NOT NULL,
                        billno VARCHAR(50),
                        billdate DATE,
                        paytype VARCHAR(50),
                        amount NUMERIC(18,2) NOT NULL,
                        paymodeid INTEGER,
                        transdate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                        createdby VARCHAR(100),
                        ""CompanyId"" UUID,
                        ""TenantId"" UUID
                    );";
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error ensuring multi-payment database columns");
            }
        }

        private Guid GetCompanyId()
        {
            var tenant = _tenantAccessor.Current;
            if (tenant != null)
            {
                return tenant.CompanyId;
            }
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            _logger.LogWarning("Could not get tenant/company from ITenantAccessor or Claims.");
            return Guid.Empty;
        }

        private Guid GetTenantId()
        {
            var tenant = _tenantAccessor.Current;
            if (tenant != null)
            {
                return tenant.Id;
            }
            var tenantIdClaim = User.FindFirst("TenantId");
            if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out Guid tid))
                return tid;
            _logger.LogWarning("Could not get tenant from ITenantAccessor or Claims.");
            return Guid.Empty;
        }

        private async Task<bool> IsSettledAsync(DateTime date, Guid tenantId)
        {
            _logger.LogInformation("IsSettledAsync called for Date: {Date}, TenantId: {TenantId}", date.Date, tenantId);
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT COUNT(1) FROM public.tblfinalsettlement WHERE settlementdate::date = @Date::date AND ""TenantId"" = @TenantId";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Date", date.Date);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                return count > 0;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking settlement status for Date: {Date}", date);
                return false;
            }
        }

        private async Task LoadPaymentModes()
        {
            PaymentModes = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"SELECT paymentid, paymentmode 
                                  FROM tblpaymentmode 
                                  WHERE ""CompanyId"" = @CompanyId 
                                  ORDER BY paymentmode;";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                PaymentModes.Add(new SelectListItem
                {
                    Value = reader.GetInt32(reader.GetOrdinal("paymentid")).ToString(),
                    Text = reader.GetString(reader.GetOrdinal("paymentmode"))
                });
            }
        }

        private async Task LoadAttenders()
        {
            Attenders = new List<SelectListItem>();
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return;

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"SELECT a.attid, a.name FROM public.tblattender a JOIN public.tblattenderbranchmapping m ON a.attid = m.""AttId"" WHERE m.""CompanyId"" = @CompanyId AND m.""TenantId"" = @TenantId AND a.""isactive"" = true ORDER BY a.name;";
            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@TenantId", tenantId);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Attenders.Add(new SelectListItem
                {
                    Value = reader.GetInt32(0).ToString(),
                    Text = reader.GetString(1)
                });
            }
        }

        private async Task LoadBranchSettingsAsync(Guid tenantId)
        {
            if (tenantId == Guid.Empty) return;
            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();
                const string sql = "SELECT posattendercheck FROM tblbranchsetting WHERE tenantid = @TenantId LIMIT 1";
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("TenantId", tenantId);
                var obj = await cmd.ExecuteScalarAsync();
                if (obj != null && obj != DBNull.Value)
                {
                    PosAttenderCheck = obj.ToString()!;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branch settings for tenant {TenantId}", tenantId);
            }
        }

        private ContentResult OpenPrintAndRedirect(string printUrl, string redirectUrl)
        {
            var html = $@"<!doctype html>
<html><head><meta charset=""utf-8""></head>
<body>
<script>
  window.open('{printUrl}', '_blank');
  window.location.href = '{redirectUrl}';
</script>
</body></html>";
            return Content(html, "text/html");
        }

        public async Task<JsonResult> OnGetItemMrp(int itemId, string itemType)
        {
            decimal mrp = 0;
            decimal taxValue = 0;
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                string query;
                if (itemType == "Food Item")
                {
                    query = "SELECT COALESCE(mrpprice, 0), COALESCE(taxrate, 0) FROM public.tblitems WHERE itemid = @itemId";
                }
                else if (itemType == "Order Item")
                {
                    query = "SELECT COALESCE(mrp, 0), COALESCE(taxvalue, 0) FROM public.tblorderitem WHERE orderitemid = @itemId";
                }
                else if (itemType == "Addon")
                {
                    query = @"SELECT COALESCE(mrpprice, 0), COALESCE(taxrate, 0) FROM public.tblitems WHERE itemid = @itemId AND ""isaddon"" = true";
                }
                else
                {
                    return new JsonResult(new { mrp = 0, taxValue = 0 });
                }

                await using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@itemId", itemId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    mrp = reader.GetDecimal(0);
                    taxValue = reader.GetDecimal(1);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching MRP for item {ItemId} of type {ItemType}", itemId, itemType);
            }
            return new JsonResult(new { mrp, taxValue });
        }

        public async Task<JsonResult> OnGetCustomerDetails(string mobileNo)
        {
            if (string.IsNullOrWhiteSpace(mobileNo))
            {
                return new JsonResult(new { success = false, message = "Mobile number is required" });
            }

            var companyId = GetCompanyId();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Try finding in tblcontactmaster
                const string contactSql = @"
                    SELECT customername, gstno 
                    FROM public.tblcontactmaster 
                    WHERE mobileno = @MobileNo AND ""CompanyId"" = @CompanyId AND isdelete = 0 
                    ORDER BY contactid DESC LIMIT 1;";

                await using (var cmd = new NpgsqlCommand(contactSql, con))
                {
                    cmd.Parameters.AddWithValue("@MobileNo", mobileNo);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        string cName = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        string gst = reader.IsDBNull(1) ? "" : reader.GetString(1);
                        if (!string.IsNullOrWhiteSpace(cName))
                        {
                            return new JsonResult(new { success = true, customerName = cName, gstNo = gst });
                        }
                    }
                }

                // 2. Fallback: Try finding in tblorder (most recent order with this mobile)
                const string orderSql = @"
                    SELECT ordercustomername 
                    FROM public.tblorder 
                    WHERE ordermobileno = @MobileNo AND ""CompanyId"" = @CompanyId 
                    ORDER BY orderid DESC LIMIT 1;";

                await using (var cmd2 = new NpgsqlCommand(orderSql, con))
                {
                    cmd2.Parameters.AddWithValue("@MobileNo", mobileNo);
                    cmd2.Parameters.AddWithValue("@CompanyId", companyId);
                    var result = await cmd2.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value && !string.IsNullOrWhiteSpace(result.ToString()))
                    {
                        return new JsonResult(new { success = true, customerName = result.ToString(), gstNo = "" });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching customer details for mobile {MobileNo}", mobileNo);
            }

            return new JsonResult(new { success = false, message = "Customer not found" });
        }

        public async Task<IActionResult> OnGet(int? id)
        {
            await EnsureDatabaseColumns();
            if (!await _permissionService.CanViewAsync(User, "/Orderform_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/Orderform_Sales");
            CanEdit = await _permissionService.CanEditAsync(User, "/Orderform_Sales");
            var companyId = GetCompanyId();
            var tenantIdOnGet = GetTenantId();
            await LoadBranchSettingsAsync(tenantIdOnGet);

            var yesterday = DateTime.Today.AddDays(-1);
            if (tenantIdOnGet != Guid.Empty && !await IsSettledAsync(yesterday, tenantIdOnGet))
            {
                return RedirectToPage("/FinalSettlement_Sales", new { BusinessDate = yesterday.ToString("yyyy-MM-dd") });
            }

            var today = DateTime.Today;
            if (tenantIdOnGet != Guid.Empty && await IsSettledAsync(today, tenantIdOnGet))
            {
                TempData["ErrorMessage"] = $"Today's Final Settlement ({today:dd-MMM-yyyy}) is already completed. You cannot create new orders for today.";
                IsOrderDisabled = true;
            }

            if (!id.HasValue && TempData["OrderId"] != null)
            {
                if (int.TryParse(TempData["OrderId"].ToString(), out int tempId))
                {
                    id = tempId;
                    TempData.Keep("OrderId");
                }
            }

            if (TempData["IsPaymentMode"] != null && (bool)TempData["IsPaymentMode"])
            {
                IsPaymentMode = true;
                TempData.Keep("IsPaymentMode");
            }

            if (TempData.ContainsKey("ErrorMessage"))
            {
                ErrorMessage = TempData["ErrorMessage"] as string;
            }

            if (id.HasValue)
            {
                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    con.Open();

                    const string orderQuery = @"
                        SELECT o.*, COALESCE(os.deliverstatus, 'Pending') as deliverstatus 
                        FROM tblorder o 
                        LEFT JOIN tblordersummary os ON o.orderid = os.orderid 
                        WHERE o.orderid = @OrderId";
                    using (var cmd = new NpgsqlCommand(orderQuery, con))
                    {
                        cmd.Parameters.AddWithValue("@OrderId", id.Value);
                        using var reader = cmd.ExecuteReader();
                        if (reader.Read())
                        {
                            DeliveryStatus = reader["deliverstatus"]?.ToString() ?? "Pending";
                            Order = new Order
                            {
                                OrderId = reader["orderid"] == DBNull.Value ? 0 : Convert.ToInt32(reader["orderid"]),
                                OrderDate = reader["orderdate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["orderdate"]),
                                BookNo = reader["bookno"]?.ToString(),
                                OrderMobileNo = reader["ordermobileno"]?.ToString(),
                                OrderCustomerName = reader["ordercustomername"]?.ToString(),
                                DeliveryDate = reader["deliverydate"] == DBNull.Value ? null : (DateTime?)Convert.ToDateTime(reader["deliverydate"]),
                                DeliveryTime = reader["deliverytime"]?.ToString(),
                                OrderAlternativeNo = reader["orderalternativeno"]?.ToString(),
                                OrderTakenBy = reader["ordertakenby"]?.ToString(),
                                OrderTakenById = reader["ordertakenbyid"] == DBNull.Value ? null : (int?)Convert.ToInt32(reader["ordertakenbyid"]),
                                PickupLocation = reader["pickuplocation"]?.ToString(),
                                PBranch = reader["pbranch"]?.ToString(),
                                Address = reader["address"]?.ToString(),
                                Ceremonies = reader["ceremonies"] == DBNull.Value ? null : (int?)Convert.ToInt32(reader["ceremonies"]),
                                PayType = reader["paytype"]?.ToString(),
                                Advance = reader["advance"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["advance"]),
                                DiscountType = reader["discounttype"]?.ToString(),
                                DiscountAmount = reader["discountamount"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["discountamount"]),
                                IPayMode = reader["ipaymode"] == DBNull.Value ? null : (int?)Convert.ToInt32(reader["ipaymode"]),
                                Notes = reader["notes"]?.ToString(),
                                Message = reader["message"]?.ToString(),
                                Total = reader["total"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["total"]),
                                Balance = reader["balance"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["balance"]),
                                BalanceToBePaid = reader["balancetobepaid"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["balancetobepaid"]),
                                OrderStatus = reader["status"]?.ToString(),
                                TransOrders = new List<TransOrder>()
                            };
                            if ((Order.Advance == null || Order.Advance == 0) && Order.Total.HasValue && Order.BalanceToBePaid.HasValue)
                            {
                                Order.Advance = Order.Total.Value - Order.BalanceToBePaid.Value;
                            }

                            if (!string.IsNullOrEmpty(Order.OrderMobileNo))
                            {
                                const string gstSql = "SELECT gstno FROM public.tblcontactmaster WHERE mobileno = @MobileNo AND \"CompanyId\" = @CompanyId AND isdelete = 0 ORDER BY contactid DESC LIMIT 1;";
                                using var gstCmd = new NpgsqlCommand(gstSql, con);
                                gstCmd.Parameters.AddWithValue("@MobileNo", Order.OrderMobileNo);
                                gstCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                var gstRes = gstCmd.ExecuteScalar();
                                if (gstRes != null && gstRes != DBNull.Value)
                                {
                                    GstNo = gstRes.ToString() ?? "";
                                }
                            }
                        }
                        else
                        {
                            Order = new Order { TransOrders = new List<TransOrder>() };
                        }
                    }
                }
                catch (Exception ex)
                {
                    ErrorMessage = "Error fetching data: " + ex.Message;
                }

                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    con.Open();
                    const string txSql = @"
                        SELECT t.transid, t.orderid, t.billno, t.billdate, t.paytype, t.amount, t.paymodeid, 
                               COALESCE(p.paymentmode, 'Split Payment') as PaymentMode, t.transdate, t.createdby
                        FROM public.tblorderpaymenttransaction t
                        LEFT JOIN public.tblpaymentmode p ON t.paymodeid = p.paymentid
                        WHERE t.orderid = @OrderId
                        ORDER BY t.transdate ASC, t.transid ASC";
                    using var cmd = new NpgsqlCommand(txSql, con);
                    cmd.Parameters.AddWithValue("@OrderId", id.Value);
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        PaymentTransactions.Add(new OrderPaymentTransactionDto
                        {
                            TransId = reader.GetInt32(0),
                            OrderId = reader.GetInt32(1),
                            BillNo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                            BillDate = reader.IsDBNull(3) ? (DateTime?)null : reader.GetDateTime(3),
                            PayType = reader.IsDBNull(4) ? "" : reader.GetString(4),
                            Amount = reader.GetDecimal(5),
                            PayModeId = reader.IsDBNull(6) ? (int?)null : reader.GetInt32(6),
                            PaymentMode = reader.IsDBNull(7) ? "" : reader.GetString(7),
                            TransDate = reader.GetDateTime(8),
                            CreatedBy = reader.IsDBNull(9) ? "" : reader.GetString(9)
                        });
                    }
                    PaymentCount = PaymentTransactions.Count;
                    if (PaymentCount == 0 && Order != null && ((Order.Advance ?? 0) > 0 || (Order.Total ?? 0) > 0))
                    {
                        PaymentCount = 1;
                    }

                    if (PaymentTransactions.Any() && Order != null && Order.Total.HasValue)
                    {
                        var totalPaidSoFar = PaymentTransactions.Sum(t => t.Amount);
                        Order.BalanceToBePaid = Math.Max(0, Order.Total.Value - totalPaidSoFar);
                        Order.Balance = Order.BalanceToBePaid;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading payment transactions for order {OrderId}", id);
                }

                try
                {
                    if (Order != null && Order.IsSplit)
                    {
                        var splits = new List<PaymentSplitDto>();
                        using var con = new NpgsqlConnection(_conn);
                        con.Open();
                        const string sql = "SELECT paymentmodeid, amount FROM tbltranspayment WHERE orderid = @OrderId";
                        using var cmd = new NpgsqlCommand(sql, con);
                        cmd.Parameters.AddWithValue("@OrderId", id.Value);
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            splits.Add(new PaymentSplitDto { 
                                PaymentModeId = reader.GetInt32(0), 
                                Amount = reader.GetDecimal(1) 
                            });
                        }
                        SplitPaymentsJson = JsonSerializer.Serialize(splits);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading split payments for order {OrderId}", id);
                }

                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    con.Open();

                    const string transOrderQuery = @"
                        SELECT t.*, 
                               COALESCE(
                                   CASE 
                                       WHEN t.cattype = 'Order Item' THEN COALESCE(
                                           (
                                               SELECT oi.orderitemid 
                                               FROM public.tblorderitem oi 
                                               WHERE oi.categoryid = (CASE WHEN t.categoryid ~ '^[0-9]+$' THEN CAST(t.categoryid AS INTEGER) ELSE NULL END)
                                                 AND oi.flavourid = t.flavour 
                                                 AND oi.""CompanyId"" = @CompanyId
                                               LIMIT 1
                                           ),
                                           (
                                               SELECT oi.orderitemid 
                                               FROM public.tblorderitem oi 
                                               JOIN public.tblcategory c ON oi.categoryid = c.""categoryid""
                                               JOIN public.tblflavourmaster f ON oi.flavourid = f.flavourid 
                                               WHERE LOWER(TRIM(c.""category"" || ' - ' || f.flavourname)) = LOWER(TRIM(t.setnarration))
                                                 AND oi.""CompanyId"" = @CompanyId
                                               LIMIT 1
                                           ),
                                           t.flavour
                                       )
                                       WHEN t.cattype = 'Food Item' OR t.cattype = 'Addon' THEN (
                                           SELECT i.itemid 
                                           FROM public.tblitems i 
                                           WHERE LOWER(TRIM(i.itemname)) = LOWER(TRIM(t.setnarration)) 
                                             AND i.""CompanyId"" = @CompanyId
                                           LIMIT 1
                                       )
                                       ELSE t.flavour
                                   END,
                                   t.flavour
                               ) AS resolved_flavour
                        FROM tbltransorder t WHERE t.orderid = @OrderId";
                    using (var cmd = new NpgsqlCommand(transOrderQuery, con))
                    {
                        cmd.Parameters.AddWithValue("@OrderId", id.Value);
                        cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            var transId = reader["transid"] == DBNull.Value ? 0 : Convert.ToInt32(reader["transid"]);
                            var catType = reader["cattype"]?.ToString();
                            var resolvedFlavour = reader["resolved_flavour"] == DBNull.Value ? null : (int?)Convert.ToInt32(reader["resolved_flavour"]);
                            var setNarration = reader["setnarration"]?.ToString();

                            Order.TransOrders.Add(new TransOrder
                            {
                                TransId = transId,
                                CatType = catType,
                                Flavour = resolvedFlavour,
                                ShapeId = reader["shapeid"] == DBNull.Value ? null : (int?)Convert.ToInt32(reader["shapeid"]),
                                ShapeRate = reader["shaperate"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["shaperate"]),
                                SubShapeRate = reader["subshaperate"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["subshaperate"]),
                                Qty = reader["qty"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["qty"]),
                                SetId = GetSetNoFromReader(reader),
                                ModelNo = reader["modelno"]?.ToString(),
                                ModelImgPath = reader["modelimgpath"]?.ToString(),
                                Gst = reader["gst"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["gst"]),
                                UploadPhoto = reader["uploadphoto"]?.ToString(),
                                Reference1 = reader["reference1"]?.ToString(),
                                Reference2 = reader["reference2"]?.ToString(),
                                Rate = reader["rate"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["rate"]),
                                Amount = reader["amount"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["amount"]),
                                UnitMrp = reader["unitmrp"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["unitmrp"]),
                                MrpAmount = reader["mrpamount"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["mrpamount"]),
                                ItemSubAmount = reader["itemsubamount"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(reader["itemsubamount"]),
                                SetNarration = setNarration,
                                CategoryId = reader["categoryid"]?.ToString(),
                                SubCategoryId = reader["subcategoryid"]?.ToString(),
                                ItemType = reader["itemtype"]?.ToString()
                            });
                        }
                    }

                    if (Order.TransOrders == null || Order.TransOrders.Count == 0)
                    {
                        Order.TransOrders = new List<TransOrder> { new TransOrder() };
                    }
                    TransOrdersJson = JsonSerializer.Serialize(Order.TransOrders);

                    // Check for existing voice message on disk
                    var uploadsFolder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "voicemsg");
                    if (Directory.Exists(uploadsFolder))
                    {
                        var matchingFiles = Directory.GetFiles(uploadsFolder, $"voice_{id.Value}.*");
                        if (matchingFiles.Length > 0)
                        {
                            var fileName = Path.GetFileName(matchingFiles[0]);
                            ExistingVoiceMsgUrl = $"/uploads/voicemsg/{fileName}";
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error fetching order transaction details for editing");
                    ErrorMessage = "Error fetching transaction data: " + ex.Message;
                }
            }
            else
            {
                Order = new Order
                {
                    OrderDate = DateTime.Now,
                    DeliveryDate = DateTime.Now,
                    DeliveryTime = "12:00 PM",
                    OrderStatus = "Pending",
                    PayType = "advance",
                    DiscountType = "percent",
                    TransOrders = new List<TransOrder> { new TransOrder() }
                };

                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    con.Open();
                    var tenantId = GetTenantId();

                    string branchCode = "";
                    const string branchSql = @"SELECT ""BranchCode"" FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId LIMIT 1;";
                    using (var cmd = new NpgsqlCommand(branchSql, con))
                    {
                        cmd.Parameters.AddWithValue("@TenantId", tenantId);
                        var result = cmd.ExecuteScalar();
                        if (result != null && result != DBNull.Value)
                        {
                            branchCode = result.ToString();
                        }
                    }

                    int nextNum = 1;
                    if (!string.IsNullOrEmpty(branchCode))
                    {
                        const string maxBookNoSql = @"SELECT ""bookno"" FROM public.tblorder WHERE ""TenantId"" = @TenantId AND ""bookno"" IS NOT NULL;";
                        using (var cmd = new NpgsqlCommand(maxBookNoSql, con))
                        {
                            cmd.Parameters.AddWithValue("@TenantId", tenantId);
                            using (var reader = cmd.ExecuteReader())
                            {
                                int maxVal = 0;
                                while (reader.Read())
                                {
                                    string bn = reader.GetString(0);
                                    if (bn.StartsWith(branchCode + "-"))
                                    {
                                        string numPart = bn.Substring(branchCode.Length + 1);
                                        if (int.TryParse(numPart, out int val))
                                        {
                                            if (val > maxVal) maxVal = val;
                                        }
                                    }
                                }
                                nextNum = maxVal + 1;
                            }
                        }
                        Order.BookNo = $"{branchCode}-{nextNum}";
                        Order.BillNo = nextNum;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error generating BookNo");
                }
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                var CompanyId = GetCompanyId();

                Shapes = new List<SelectListItem>();
                var shapeData = new List<object>();
                try
                {
                    const string shapeQuery = "SELECT shapeid, shapename, \"CompanyId\", perkgvalue FROM public.tblshapemaster WHERE \"CompanyId\" = @CompanyId";
                    using (var cmd = new NpgsqlCommand(shapeQuery, con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", CompanyId);
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            var shapeId = reader.GetInt32(0).ToString();
                            var shapeName = reader.GetString(1);
                            var perKgValue = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3);
                            Shapes.Add(new SelectListItem { Value = shapeId, Text = shapeName });
                            shapeData.Add(new { Id = shapeId, Rate = perKgValue });
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error fetching shapes");
                    try
                    {
                        Shapes.Clear();
                        shapeData.Clear();
                        const string oldShapeQuery = "SELECT shapeid, shapename FROM public.tblshapemaster";
                        using (var cmd = new NpgsqlCommand(oldShapeQuery, con))
                        {
                            using var reader = cmd.ExecuteReader();
                            while (reader.Read())
                            {
                                Shapes.Add(new SelectListItem { Value = reader.GetInt32(0).ToString(), Text = reader.GetString(1) });
                                shapeData.Add(new { Id = reader.GetInt32(0).ToString(), Rate = 0 });
                            }
                        }
                    }
                    catch (Exception ex2)
                    {
                        _logger.LogError(ex2, "Error fetching shapes (fallback)");
                    }
                }
                ShapesJson = JsonSerializer.Serialize(shapeData);

                CakeModels = new List<SelectListItem>();
                var cakeModelData = new List<object>();
                const string cakeModelQuery = @"SELECT ""modelid"", ""modelcode"", ""modelimage"" FROM public.tblmodelcake WHERE ""CompanyId"" = @CompanyId";
                using (var cmd = new NpgsqlCommand(cakeModelQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", CompanyId);
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        var modelId = reader.GetInt32(0).ToString();
                        var modelCode = reader.GetString(1);
                        var imagePath = reader.IsDBNull(2) ? null : reader.GetString(2);
                        CakeModels.Add(new SelectListItem { Value = modelId, Text = modelCode });
                        cakeModelData.Add(new { Id = modelId, ImagePath = imagePath });
                    }
                }
                CakeModelsJson = JsonSerializer.Serialize(cakeModelData);

                Occasions = new List<SelectListItem>();
                const string occasionQuery = "SELECT \"OccasionId\", \"OccasionName\" FROM public.tbloccasion WHERE \"CompanyId\" = @CompanyId ORDER BY \"OccasionName\";";
                using (var cmd = new NpgsqlCommand(occasionQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", CompanyId);
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        Occasions.Add(new SelectListItem { Value = reader.GetInt32(0).ToString(), Text = reader.GetString(1) });
                    }
                }

                Branches = new List<SelectListItem>();
                const string branchQuery = "SELECT \"BranchCode\", \"BranchName\" FROM public.tblbranchmaster WHERE \"CompanyId\" = @CompanyId ORDER BY \"BranchName\";";
                using (var cmd = new NpgsqlCommand(branchQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", CompanyId);
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        Branches.Add(new SelectListItem { Value = reader.GetString(0), Text = reader.GetString(1) });
                    }
                }

                await LoadPaymentModes();
                await LoadAttenders();

                var items = new List<object>();
                const string itemQuery = @"
                    SELECT i.""itemid"", i.""itemname"", c.""ProductionType"" 
                    FROM public.tblitems i 
                    JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid"" 
                    WHERE i.""CompanyId"" = @CompanyId";
                using (var cmd = new NpgsqlCommand(itemQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", CompanyId);
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        items.Add(new { ItemId = reader.GetInt32(0), Name = reader.GetString(1), ProductionType = reader.IsDBNull(2) ? "" : reader.GetString(2) });
                    }
                }
                ItemsJson = JsonSerializer.Serialize(items);

                var compositeOrderItems = new List<object>();
                const string compositeItemQuery = @"
                    SELECT oi.orderitemid, c.""category"" || ' - ' || f.flavourname AS DisplayText, c.""ProductionType""
                    FROM public.tblorderitem oi 
                    JOIN public.tblcategory c ON oi.categoryid = c.""categoryid""
                    JOIN public.tblflavourmaster f ON oi.flavourid = f.flavourid 
                    WHERE oi.""CompanyId"" = @CompanyId";
                using (var cmd = new NpgsqlCommand(compositeItemQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", CompanyId);
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        compositeOrderItems.Add(new { 
                            Id = reader.GetInt32(0), 
                            DisplayText = reader.GetString(1),
                            ProductionType = reader.IsDBNull(2) ? "" : reader.GetString(2)
                        });
                    }
                }
                CompositeOrderItemsJson = JsonSerializer.Serialize(compositeOrderItems);

                var addonItems = new List<object>();
                const string addonItemQuery = @"
                    SELECT i.""itemid"", i.""itemname"", c.""ProductionType"" 
                    FROM public.tblitems i 
                    JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid"" 
                    WHERE i.""CompanyId"" = @CompanyId AND i.""isaddon"" = true";
                using (var cmd = new NpgsqlCommand(addonItemQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", CompanyId);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            addonItems.Add(new { ItemId = reader.GetInt32(0), Name = reader.GetString(1), ProductionType = reader.IsDBNull(2) ? "" : reader.GetString(2) });
                        }
                    }
                }
                AddonItemsJson = JsonSerializer.Serialize(addonItems);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching master data");
                ErrorMessage = "Error fetching master data: " + ex.Message;
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            _logger.LogInformation("OnPostAsync started.");
            if (Order.OrderId == 0)
            {
                return await OnPostSaveAsync();
            }
            else
            {
                return await OnPostUpdateAsync();
            }
        }

        private async Task<int?> SaveContactAsync(Order order, NpgsqlConnection con, NpgsqlTransaction transaction, string gstNo)
        {
            const string checkSql = @"
                SELECT contactid
                FROM public.tblcontactmaster
                WHERE mobileno = @MobileNo
                  AND ""TenantId"" = @TenantId
                  AND isdelete = 0
                LIMIT 1;";

            await using (var checkCmd = new NpgsqlCommand(checkSql, con, transaction))
            {
                checkCmd.Parameters.AddWithValue("@MobileNo", (object?)order?.OrderMobileNo ?? DBNull.Value);
                checkCmd.Parameters.AddWithValue("@TenantId", (object?)order?.TenantId ?? DBNull.Value);
                var existingContactId = await checkCmd.ExecuteScalarAsync();
                if (existingContactId != null && existingContactId != DBNull.Value && int.TryParse(existingContactId.ToString(), out var existingId))
                {
                    if (!string.IsNullOrWhiteSpace(gstNo))
                    {
                        const string updateGstSql = @"UPDATE public.tblcontactmaster SET gstno = @GstNo WHERE contactid = @ContactId";
                        await using var updateCmd = new NpgsqlCommand(updateGstSql, con, transaction);
                        updateCmd.Parameters.AddWithValue("@GstNo", gstNo);
                        updateCmd.Parameters.AddWithValue("@ContactId", existingId);
                        await updateCmd.ExecuteNonQueryAsync();
                    }
                    return existingId;
                }
            }

            const string contactSql = @"
                INSERT INTO public.tblcontactmaster (
                    ""CompanyId"", ""TenantId"",
                    customername, mobileno, alternativeno, address, gstno,
                    isdelete, isactive, contacttypeid, disc, ledgerid, customerid, userid
                ) VALUES (
                    @CompanyId, @TenantId,
                    @CustomerName, @MobileNo, @AlternativeNo, @Address, @GstNo,
                    @IsDelete, @IsActive, @ContactTypeId, @Disc, @LedgerId, @CustomerId, @UserId
                ) RETURNING contactid;";

            await using var contactCmd = new NpgsqlCommand(contactSql, con, transaction);
            contactCmd.Parameters.AddWithValue("@CompanyId", (object?)order?.CompanyId ?? DBNull.Value);
            contactCmd.Parameters.AddWithValue("@TenantId", (object?)order?.TenantId ?? DBNull.Value);
            contactCmd.Parameters.AddWithValue("@CustomerName", (object?)order?.OrderCustomerName ?? DBNull.Value);
            contactCmd.Parameters.AddWithValue("@MobileNo", (object?)order?.OrderMobileNo ?? DBNull.Value);
            contactCmd.Parameters.AddWithValue("@AlternativeNo", (object?)order?.OrderAlternativeNo ?? DBNull.Value);
            contactCmd.Parameters.AddWithValue("@Address", (object?)order?.Address ?? DBNull.Value);
            contactCmd.Parameters.AddWithValue("@GstNo", string.IsNullOrWhiteSpace(gstNo) ? (object)DBNull.Value : gstNo);
            contactCmd.Parameters.AddWithValue("@IsDelete", 0);
            contactCmd.Parameters.AddWithValue("@IsActive", "Yes");
            contactCmd.Parameters.AddWithValue("@ContactTypeId", 1);
            contactCmd.Parameters.AddWithValue("@Disc", DBNull.Value);
            contactCmd.Parameters.AddWithValue("@LedgerId", DBNull.Value);
            contactCmd.Parameters.AddWithValue("@CustomerId", DBNull.Value);
            contactCmd.Parameters.AddWithValue("@UserId", DBNull.Value);

            var contactIdObj = await contactCmd.ExecuteScalarAsync();
            if (contactIdObj != null && contactIdObj != DBNull.Value && int.TryParse(contactIdObj.ToString(), out var contactId))
            {
                return contactId;
            }
            return null;
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/Orderform_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            bool isMultiPayment = false;
            string splitDataJson = "[]";

            try
            {
                var companyId = GetCompanyId();
                var tenantId = GetTenantId();
                isMultiPayment = Request.Form["isMultiPayment"].ToString().Contains("true");
                splitDataJson = Request.Form["splitDataJson"].ToString();

                if (companyId == Guid.Empty || tenantId == Guid.Empty)
                {
                    ErrorMessage = "Error: Tenant or Company information not identified.";
                    return Page();
                }

                var form = Request.Form;

                var gstNo = form["Order.GstNo"].ToString();
                if (string.IsNullOrWhiteSpace(gstNo)) gstNo = form["gstNo"].ToString();

                var today = DateTime.Today;
                if (await IsSettledAsync(today, tenantId))
                {
                    ErrorMessage = $"Today's Final Settlement ({today:dd-MMM-yyyy}) is already completed. You cannot create new orders for today.";
                    IsOrderDisabled = true;
                    await LoadPaymentModes();
                    return Page();
                }

                var manualOrder = new Order
                {
                    CompanyId = companyId,
                    TenantId = tenantId,
                    OrderDate = DateTime.TryParse(form["Order.OrderDate"], out var od) ? od : DateTime.Now,
                    DeliveryDate = DateTime.TryParse(form["Order.DeliveryDate"], out var dd) ? dd : (DateTime?)null,
                    DeliveryTime = form["Order.DeliveryTime"],
                    OrderCustomerName = form["Order.OrderCustomerName"],
                    OrderMobileNo = form["Order.OrderMobileNo"],
                    OrderAlternativeNo = form["Order.OrderAlternativeNo"],
                    OrderTakenById = int.TryParse(form["Order.OrderTakenById"], out var otbid) ? otbid : (int?)null,
                    PickupLocation = form["Order.PickupLocation"].ToString(),
                    PBranch = form["Order.PBranch"],
                    Address = form["Order.Address"],
                    Ceremonies = int.TryParse(form["Order.Ceremonies"], out var cer) ? cer : (int?)null,
                    PayType = form["Order.PayType"],
                    Advance = decimal.TryParse(Regex.Replace(form["Order.Advance"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var adv) ? adv : (decimal?)null,
                    DiscountAmount = decimal.TryParse(Regex.Replace(form["Order.DiscountAmount"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var discAmt) ? discAmt : (decimal?)null,
                    IPayMode = isMultiPayment ? 0 : (int.TryParse(form["Order.IPayMode"], out var ipm) ? ipm : (int?)null),
                    Notes = form["Order.Notes"],
                    Message = form["Order.Message"],
                    Total = decimal.TryParse(Regex.Replace(form["Order.Total"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var total) ? total : (decimal?)null,
                    Balance = decimal.TryParse(Regex.Replace(form["Order.BalanceToBePaid"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var bal) ? bal : (decimal?)null,
                    BalanceToBePaid = decimal.TryParse(Regex.Replace(form["Order.BalanceToBePaid"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out bal) ? bal : (decimal?)null,
                    Cgst = decimal.TryParse(form["Order.Cgst"], out var cgst) ? cgst : (decimal?)null,
                    Sgst = decimal.TryParse(form["Order.Sgst"], out var sgst) ? sgst : (decimal?)null,
                    NetAmount = decimal.TryParse(form["Order.NetAmount"], out var netAmount) ? netAmount : (decimal?)null,
                    STotal = decimal.TryParse(form["Order.STotal"], out var stotal) ? stotal : (decimal?)null,
                    BookNo = form["Order.BookNo"]
                };

                await LoadBranchSettingsAsync(tenantId);
                if (string.Equals(PosAttenderCheck, "Yes", StringComparison.OrdinalIgnoreCase) && (!manualOrder.OrderTakenById.HasValue || manualOrder.OrderTakenById.Value <= 0))
                {
                    ErrorMessage = "Please select an Order Taken By (Attender).";
                    Order = manualOrder;
                    await LoadPaymentModes();
                    await LoadAttenders();
                    return Page();
                }

                if (!string.IsNullOrEmpty(manualOrder.BookNo))
                {
                    var parts = manualOrder.BookNo.Split('-');
                    if (parts.Length > 1 && int.TryParse(parts[parts.Length - 1], out int bNo))
                    {
                        manualOrder.BillNo = bNo;
                    }
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await LoadAttenders();

                var items = new List<Item>();
                const string itemQuery = @"SELECT ""itemid"", ""itemname"" FROM public.tblitems WHERE ""CompanyId"" = @CompanyId";
                using (var cmd = new NpgsqlCommand(itemQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        items.Add(new Item { ItemId = reader.GetInt32(0), Name = reader.GetString(1) });
                    }
                }

                var compositeOrderItems = new List<dynamic>();
                const string compositeItemQuery = @"
                    SELECT oi.orderitemid, c.""category"" || ' - ' || f.flavourname AS DisplayText, 
                           oi.categoryid, oi.flavourid
                    FROM public.tblorderitem oi 
                    JOIN public.tblcategory c ON oi.categoryid = c.""categoryid""
                    JOIN public.tblflavourmaster f ON oi.flavourid = f.flavourid 
                    WHERE oi.""CompanyId"" = @CompanyId";

                using (var cmd = new NpgsqlCommand(compositeItemQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        compositeOrderItems.Add(new { 
                            Id = reader.GetInt32(0), 
                            DisplayText = reader.GetString(1),
                            CategoryId = reader.GetInt32(2),
                            FlavourId = reader.GetInt32(3)
                        });
                    }
                }

                var manualTransOrders = new List<TransOrder>();
                var transOrderKeys = form.Keys.Where(k => k.StartsWith("Order.TransOrders[")).Select(k => k.Split('[', ']')[1]).Distinct();

                foreach (var index in transOrderKeys)
                {
                    var transOrder = new TransOrder
                    {
                        CompanyId = companyId,
                        TenantId = tenantId,
                        CatType = form[$"Order.TransOrders[{index}].CatType"],
                        ItemType = form[$"Order.TransOrders[{index}].ItemType"],
                        CategoryId = form[$"Order.TransOrders[{index}].CategoryId"],
                        SubCategoryId = form[$"Order.TransOrders[{index}].SubCategoryId"],
                        Flavour = int.TryParse(form[$"Order.TransOrders[{index}].Flavour"], out var flav) ? flav : (int?)null,
                        ShapeId = int.TryParse(form[$"Order.TransOrders[{index}].ShapeId"], out var sid) ? sid : (int?)null,
                        ShapeRate = decimal.TryParse(form[$"Order.TransOrders[{index}].ShapeRate"], out var sr) ? sr : (decimal?)null,
                        SubShapeRate = decimal.TryParse(form[$"Order.TransOrders[{index}].SubShapeRate"], out var ssr) ? ssr : (decimal?)null,
                        Qty = decimal.TryParse(form[$"Order.TransOrders[{index}].Qty"], NumberStyles.Any, CultureInfo.InvariantCulture, out var qty) ? qty : (decimal?)null,
                        Rate = decimal.TryParse(Regex.Replace(form[$"Order.TransOrders[{index}].Rate"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var rate) ? rate : (decimal?)null,
                        Amount = decimal.TryParse(Regex.Replace(form[$"Order.TransOrders[{index}].Amount"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) ? amount : (decimal?)null,
                        SetId = int.TryParse(form[$"Order.TransOrders[{index}].SetId"], out var setid) ? setid : (int?)null,
                        ModelNo = form[$"Order.TransOrders[{index}].ModelNo"],
                        ModelImgPath = form[$"Order.TransOrders[{index}].ModelImgPath"],
                        MessageOnCake = form[$"Order.TransOrders[{index}].MessageOnCake"],
                        SplInstruction = form[$"Order.TransOrders[{index}].SplInstruction"],
                        UploadPhoto = form[$"Order.TransOrders[{index}].UploadPhoto"],
                        Reference1 = form[$"Order.TransOrders[{index}].Reference1"],
                        Reference2 = form[$"Order.TransOrders[{index}].Reference2"],
                        Gst = decimal.TryParse(form[$"Order.TransOrders[{index}].Gst"], NumberStyles.Any, CultureInfo.InvariantCulture, out var gst) ? gst : (decimal?)null,
                        UnitMrp = decimal.TryParse(form[$"Order.TransOrders[{index}].UnitMrp"], NumberStyles.Any, CultureInfo.InvariantCulture, out var unitMrp) ? unitMrp : (decimal?)null
                    };

                    if (manualOrder.NetAmount.HasValue)
                    {
                        transOrder.Amount = manualOrder.NetAmount;
                        if (transOrder.SubShapeRate.HasValue)
                        {
                            transOrder.Rate = manualOrder.NetAmount.Value - transOrder.SubShapeRate.Value;
                        }
                    }

                    if (transOrder.CatType == "Food Item" && transOrder.Flavour.HasValue)
                    {
                        var item = items.FirstOrDefault(i => i.ItemId == transOrder.Flavour.Value);
                        if (item != null) transOrder.SetNarration = item.Name;
                    }
                    else if (transOrder.CatType == "Order Item" && transOrder.Flavour.HasValue)
                    {
                        var item = compositeOrderItems.FirstOrDefault(i => i.Id == transOrder.Flavour.Value);
                        if (item != null)
                        {
                            transOrder.SetNarration = item.DisplayText;
                            transOrder.CategoryId = item.CategoryId.ToString();
                            transOrder.Flavour = (int?)item.FlavourId;
                        }
                    }
                    else if (transOrder.CatType == "Addon" && transOrder.Flavour.HasValue)
                    {
                        var item = items.FirstOrDefault(i => i.ItemId == transOrder.Flavour.Value);
                        if (item != null) transOrder.SetNarration = item.Name;
                    }
                    manualTransOrders.Add(transOrder);
                }

                if (manualOrder.PayType == "full")
                {
                    manualOrder.Advance = manualOrder.Total;
                    manualOrder.Balance = 0;
                    manualOrder.BalanceToBePaid = 0;
                    Order.Advance = manualOrder.Advance;
                }
                else if (manualOrder.PayType == "advance")
                {
                    var advValue = manualOrder.Advance ?? 0;
                    manualOrder.Advance = advValue;
                    manualOrder.Balance = (manualOrder.Total ?? 0) - advValue;
                    manualOrder.BalanceToBePaid = (manualOrder.Total ?? 0) - advValue;
                    Order.Advance = advValue;
                }

                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                    int nextOrderNo = 1;
                    const string nextOrderNoSql = @"
                        SELECT COALESCE(MAX(orderno), 0) + 1
                        FROM public.tblorder
                        WHERE ""CompanyId"" = @CompanyId
                          AND ""TenantId"" = @TenantId;";

                    await using (var nextCmd = new NpgsqlCommand(nextOrderNoSql, con, transaction))
                    {
                        nextCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        nextCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        var result = await nextCmd.ExecuteScalarAsync();
                        if (result != null && result != DBNull.Value)
                        {
                            nextOrderNo = Convert.ToInt32(result);
                        }
                    }

                    const string orderSql = @"
                        INSERT INTO tblorder (
                            ""CompanyId"", ""TenantId"", orderdate, ordertime, deliverydate, deliverytime, ordercustomername,
                            ordermobileno, orderalternativeno, address, pickuplocation, ceremonies,
                            paytype, advance, discounttype, discountamount, ipaymode, notes, message,
                            total, balance, balancetobepaid, status, bookno, billno, cgst, sgst, netamount, stotal, contactid, advancedate,
                            orderno, ordertakenbyid, ordertakenby, pbranch, issplit
                        ) VALUES (
                            @CompanyId, @TenantId, @OrderDate, @OrderTime, @DeliveryDate, @DeliveryTime, @OrderCustomerName,
                            @OrderMobileNo, @OrderAlternativeNo, @Address, @PickupLocation, @Ceremonies,
                            @PayType, @Advance, @DiscountType, @DiscountAmount, @IPayMode, @Notes, @Message,
                            @Total, @Balance, @BalanceToBePaid, @Status, @BookNo, @BillNo, @Cgst, @Sgst, @NetAmount, @STotal, @ContactId, @AdvanceDate,
                            @OrderNo, @OrderTakenById, @OrderTakenBy, @PBranch, @IsSplit
                        ) RETURNING orderid;";

                    await using var orderCmd = new NpgsqlCommand(orderSql, con, transaction);
                    orderCmd.Parameters.AddWithValue("@CompanyId", manualOrder.CompanyId);
                    orderCmd.Parameters.AddWithValue("@TenantId", manualOrder.TenantId);
                    orderCmd.Parameters.AddWithValue("@OrderDate", manualOrder.OrderDate);
                    orderCmd.Parameters.AddWithValue("@OrderTime", DateTime.Now.ToString("HH:mm:ss"));
                    orderCmd.Parameters.AddWithValue("@DeliveryDate", (object?)manualOrder.DeliveryDate ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@DeliveryTime", (object?)manualOrder.DeliveryTime ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@OrderCustomerName", (object?)manualOrder.OrderCustomerName ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@OrderMobileNo", (object?)manualOrder.OrderMobileNo ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@OrderAlternativeNo", (object?)manualOrder.OrderAlternativeNo ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@OrderTakenById", (object?)manualOrder.OrderTakenById ?? DBNull.Value);

                    string orderTakenByName = "";
                    if (manualOrder.OrderTakenById.HasValue)
                    {
                        var att = Attenders.FirstOrDefault(a => a.Value == manualOrder.OrderTakenById.Value.ToString());
                        if (att != null) orderTakenByName = att.Text;
                    }
                    orderCmd.Parameters.AddWithValue("@OrderTakenBy", string.IsNullOrEmpty(orderTakenByName) ? (object)DBNull.Value : orderTakenByName);

                    orderCmd.Parameters.AddWithValue("@Address", (object?)manualOrder.Address ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@PickupLocation", (object?)manualOrder.PickupLocation ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Ceremonies", (object?)manualOrder.Ceremonies ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@PayType", (object?)manualOrder.PayType ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Advance", (object?)manualOrder.Advance ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@DiscountType", (object?)manualOrder.DiscountType ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@DiscountAmount", (object?)manualOrder.DiscountAmount ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@IPayMode", (object?)manualOrder.IPayMode ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Notes", (object?)manualOrder.Notes ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Message", (object?)manualOrder.Message ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Total", (object?)manualOrder.Total ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Balance", (object?)manualOrder.Balance ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@BalanceToBePaid", (object?)manualOrder.BalanceToBePaid ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Status", "Pending");
                    orderCmd.Parameters.AddWithValue("@BookNo", (object?)manualOrder.BookNo ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@BillNo", (object?)manualOrder.BillNo ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Cgst", (object?)manualOrder.Cgst ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@Sgst", (object?)manualOrder.Sgst ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@NetAmount", (object?)manualOrder.NetAmount ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@STotal", (object?)manualOrder.STotal ?? DBNull.Value);

                    orderCmd.Parameters.AddWithValue("@OrderNo", nextOrderNo);
                    orderCmd.Parameters.AddWithValue("@PBranch", (object?)manualOrder.PBranch ?? DBNull.Value);

                    if (manualOrder.Advance.HasValue && manualOrder.Advance.Value > 0)
                    {
                        orderCmd.Parameters.AddWithValue("@AdvanceDate", manualOrder.OrderDate);
                    }
                    else
                    {
                        orderCmd.Parameters.AddWithValue("@AdvanceDate", DBNull.Value);
                    }

                    int? contactId = await SaveContactAsync(manualOrder, con, transaction, gstNo);
                    orderCmd.Parameters.AddWithValue("@ContactId", (object?)contactId ?? DBNull.Value);
                    orderCmd.Parameters.AddWithValue("@IsSplit", manualOrder.IsSplit);

                    var orderIdObj = await orderCmd.ExecuteScalarAsync();
                    int orderId = Convert.ToInt32(orderIdObj);

                    await SaveVoiceAudioAsync(orderId);

                    if (isMultiPayment && !string.IsNullOrEmpty(splitDataJson))
                    {
                        var splits = JsonSerializer.Deserialize<List<PaymentSplitDto>>(splitDataJson);
                        if (splits != null)
                        {
                            foreach (var s in splits)
                            {
                                const string tSql = @"
                                    INSERT INTO public.tblorderpaymenttransaction 
                                    (orderid, billno, billdate, paytype, amount, paymodeid, transdate, createdby, ""CompanyId"", ""TenantId"")
                                    VALUES (@OrderId, @BillNo, @BillDate, @PayType, @Amount, @Pid, @TransDate, @User, @Cid, @Tid)";
                                using var tCmd = new NpgsqlCommand(tSql, con, transaction);
                                tCmd.Parameters.AddWithValue("@OrderId", orderId);
                                tCmd.Parameters.AddWithValue("@BillNo", (object?)manualOrder.BookNo ?? DBNull.Value);
                                tCmd.Parameters.AddWithValue("@BillDate", manualOrder.OrderDate);
                                tCmd.Parameters.AddWithValue("@PayType", "Advance");
                                tCmd.Parameters.AddWithValue("@Amount", s.Amount);
                                tCmd.Parameters.AddWithValue("@Pid", s.PaymentModeId);
                                tCmd.Parameters.AddWithValue("@TransDate", DateTime.Now);
                                tCmd.Parameters.AddWithValue("@User", User.Identity?.Name ?? "system");
                                tCmd.Parameters.AddWithValue("@Cid", companyId);
                                tCmd.Parameters.AddWithValue("@Tid", tenantId);
                                await tCmd.ExecuteNonQueryAsync();
                            }
                        }
                    }
                    else if (manualOrder.Advance.HasValue && manualOrder.Advance.Value > 0)
                    {
                        const string tSql = @"
                            INSERT INTO public.tblorderpaymenttransaction 
                            (orderid, billno, billdate, paytype, amount, paymodeid, transdate, createdby, ""CompanyId"", ""TenantId"")
                            VALUES (@OrderId, @BillNo, @BillDate, @PayType, @Amount, @Pid, @TransDate, @User, @Cid, @Tid)";
                        using var tCmd = new NpgsqlCommand(tSql, con, transaction);
                        tCmd.Parameters.AddWithValue("@OrderId", orderId);
                        tCmd.Parameters.AddWithValue("@BillNo", (object?)manualOrder.BookNo ?? DBNull.Value);
                        tCmd.Parameters.AddWithValue("@BillDate", manualOrder.OrderDate);
                        tCmd.Parameters.AddWithValue("@PayType", "Advance");
                        tCmd.Parameters.AddWithValue("@Amount", manualOrder.Advance.Value);
                        tCmd.Parameters.AddWithValue("@Pid", (object?)manualOrder.IPayMode ?? DBNull.Value);
                        tCmd.Parameters.AddWithValue("@TransDate", DateTime.Now);
                        tCmd.Parameters.AddWithValue("@User", User.Identity?.Name ?? "system");
                        tCmd.Parameters.AddWithValue("@Cid", companyId);
                        tCmd.Parameters.AddWithValue("@Tid", tenantId);
                        await tCmd.ExecuteNonQueryAsync();
                    }

                    if (isMultiPayment && !string.IsNullOrEmpty(splitDataJson))
                    {
                        var splits = JsonSerializer.Deserialize<List<PaymentSplitDto>>(splitDataJson);
                        if (splits != null)
                        {
                            foreach (var s in splits)
                            {
                                const string sSql = @"INSERT INTO tbltranspayment (orderid, paymentmodeid, amount, ""CompanyId"", ""TenantId"") 
                                                      VALUES (@OrderId, @Pid, @Amt, @Cid, @Tid)";
                                using var sCmd = new NpgsqlCommand(sSql, con, transaction);
                                sCmd.Parameters.AddWithValue("@OrderId", orderId);
                                sCmd.Parameters.AddWithValue("@Pid", s.PaymentModeId);
                                sCmd.Parameters.AddWithValue("@Amt", s.Amount);
                                sCmd.Parameters.AddWithValue("@Cid", companyId);
                                sCmd.Parameters.AddWithValue("@Tid", tenantId);
                                await sCmd.ExecuteNonQueryAsync();
                            }
                        }
                    }

                    const string transOrderSql = @"
                        INSERT INTO tbltransorder (
                            ""CompanyId"", ""TenantId"", orderid, cattype, itemtype, categoryid, subcategoryid, flavour, shapeid, shaperate, subshaperate, qty, rate, amount, setno, modelno, modelimgpath, messageoncake, splinstruction, uploadphoto, reference1, reference2, gst, unitmrp, mrpamount, itemsubamount, setnarration
                        ) VALUES (
                            @CompanyId, @TenantId, @OrderId, @CatType, @ItemType, @CategoryId, @SubCategoryId, @Flavour, @ShapeId, @ShapeRate, @SubShapeRate, @Qty, @Rate, @Amount, @SetId, @ModelNo, @ModelImgPath, @MessageOnCake, @SplInstruction, @UploadPhoto, @Reference1, @Reference2, @Gst, @UnitMrp, @MrpAmount, @ItemSubAmount, @SetNarration
                        );";

                    foreach (var transOrder in manualTransOrders)
                    {
                        if (transOrder.UnitMrp.HasValue && transOrder.Qty.HasValue)
                        {
                            var shapeRate = transOrder.ShapeRate ?? 0;
                            transOrder.MrpAmount = (transOrder.UnitMrp.Value * transOrder.Qty.Value) + (shapeRate * transOrder.Qty.Value);

                            decimal taxRate = transOrder.Gst ?? 0;
                            decimal taxFactor = 1 + (taxRate / 100);

                            transOrder.Rate = transOrder.UnitMrp / taxFactor;
                            transOrder.Amount = transOrder.MrpAmount / taxFactor;
                        }
                        transOrder.ItemSubAmount = transOrder.Rate;

                        await using var transOrderCmd = new NpgsqlCommand(transOrderSql, con, transaction);
                        transOrderCmd.Parameters.AddWithValue("@CompanyId", transOrder.CompanyId);
                        transOrderCmd.Parameters.AddWithValue("@TenantId", transOrder.TenantId);
                        transOrderCmd.Parameters.AddWithValue("@OrderId", orderId);
                        transOrderCmd.Parameters.AddWithValue("@CatType", (object?)transOrder.CatType ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ItemType", (object?)transOrder.ItemType ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@CategoryId", (object?)transOrder.CategoryId ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SubCategoryId", (object?)transOrder.SubCategoryId ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Flavour", (object?)transOrder.Flavour ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ShapeId", (object?)transOrder.ShapeId ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ShapeRate", (object?)transOrder.ShapeRate ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SubShapeRate", (object?)transOrder.SubShapeRate ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Qty", (object?)transOrder.Qty ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Rate", (object?)transOrder.Rate ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Amount", (object?)transOrder.Amount ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SetId", (object?)transOrder.SetId ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ModelNo", (object?)transOrder.ModelNo ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ModelImgPath", (object?)transOrder.ModelImgPath ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@MessageOnCake", (object?)transOrder.MessageOnCake ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SplInstruction", (object?)transOrder.SplInstruction ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@UploadPhoto", (object?)transOrder.UploadPhoto ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Reference1", (object?)transOrder.Reference1 ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Reference2", (object?)transOrder.Reference2 ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Gst", (object?)transOrder.Gst ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@UnitMrp", (object?)transOrder.UnitMrp ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@MrpAmount", (object?)transOrder.MrpAmount ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ItemSubAmount", (object?)transOrder.ItemSubAmount ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SetNarration", (object?)transOrder.SetNarration ?? DBNull.Value);

                        await transOrderCmd.ExecuteNonQueryAsync();
                    }

                    Guid? productionId = null;
                    Guid? icingId = null;
                    const string branchMappingSql = @"SELECT productionid, icingid FROM tblbranchmaster WHERE ""TenantId"" = @tid LIMIT 1";
                    using (var pCmd = new NpgsqlCommand(branchMappingSql, con, transaction))
                    {
                        pCmd.Parameters.AddWithValue("@tid", tenantId);
                        using var pReader = await pCmd.ExecuteReaderAsync();
                        if (await pReader.ReadAsync())
                        {
                            productionId = pReader.IsDBNull(0) ? null : pReader.GetGuid(0);
                            icingId = pReader.IsDBNull(1) ? null : pReader.GetGuid(1);
                        }
                    }

                    Guid targetProductionId = (manualOrder.PBranch == "I" ? icingId : productionId) ?? tenantId;

                    const string summarySql = @"
                        INSERT INTO tblordersummary (
                            ""CompanyId"", ""TenantId"", orderid, bookno, billno, orderdate, deliverydate,
                            deliverytime, deliverstatus, productionid
                        ) VALUES (
                            @CompanyId, @TenantId, @OrderId, @BookNo, @BillNo, @OrderDate, @DeliveryDate,
                            @DeliveryTime, @DeliverStatus, @ProductionId
                        );";

                    await using var summaryCmd = new NpgsqlCommand(summarySql, con, transaction);
                    summaryCmd.Parameters.AddWithValue("@CompanyId", manualOrder.CompanyId);
                    summaryCmd.Parameters.AddWithValue("@TenantId", manualOrder.TenantId);
                    summaryCmd.Parameters.AddWithValue("@OrderId", orderId);
                    summaryCmd.Parameters.AddWithValue("@BookNo", (object?)manualOrder.BookNo ?? DBNull.Value);
                    summaryCmd.Parameters.AddWithValue("@BillNo", (object?)manualOrder.BillNo ?? DBNull.Value);
                    summaryCmd.Parameters.AddWithValue("@OrderDate", manualOrder.OrderDate);
                    summaryCmd.Parameters.AddWithValue("@DeliveryDate", (object?)manualOrder.DeliveryDate ?? DBNull.Value);
                    summaryCmd.Parameters.AddWithValue("@DeliveryTime", (object?)manualOrder.DeliveryTime ?? DBNull.Value);
                    summaryCmd.Parameters.AddWithValue("@DeliverStatus", "Pending");
                    summaryCmd.Parameters.AddWithValue("@ProductionId", (object?)targetProductionId ?? DBNull.Value);

                    await summaryCmd.ExecuteNonQueryAsync();

                    await transaction.CommitAsync();

                    var printUrl = Url.Page("./OCPrint", new { id = orderId });
                    var redirectUrl = Url.Page("./OrderView_Sales");
                    return OpenPrintAndRedirect(printUrl, redirectUrl);
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Error saving order in transaction");
                    ErrorMessage = "Error saving order: " + ex.Message;
                    return Page();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving order");
                ErrorMessage = "Error saving order: " + ex.Message;
                return Page();
            }
        }

        public async Task<IActionResult> OnPostUpdateAsync()
        {
            _logger.LogInformation("OnPostUpdateAsync started for Order Update.");

            if (!await _permissionService.CanEditAsync(User, "/Orderform_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            try
            {
                var companyId = GetCompanyId();
                var tenantId = GetTenantId();
                var form = Request.Form;

                var manualOrder = new Order
                {
                    OrderId = int.TryParse(form["Order.OrderId"], out var oid) ? oid : 0,
                    CompanyId = companyId,
                    TenantId = tenantId,
                    OrderDate = DateTime.TryParse(form["Order.OrderDate"], out var od) ? od : DateTime.Now,
                    DeliveryDate = DateTime.TryParse(form["Order.DeliveryDate"], out var dd) ? dd : (DateTime?)null,
                    DeliveryTime = form["Order.DeliveryTime"],
                    OrderCustomerName = form["Order.OrderCustomerName"],
                    OrderMobileNo = form["Order.OrderMobileNo"],
                    OrderAlternativeNo = form["Order.OrderAlternativeNo"],
                    OrderTakenById = int.TryParse(form["Order.OrderTakenById"], out var otbid) ? otbid : (int?)null,
                    PickupLocation = form["Order.PickupLocation"].ToString(),
                    PBranch = form["Order.PBranch"],
                    Address = form["Order.Address"],
                    Ceremonies = int.TryParse(form["Order.Ceremonies"], out var cer) ? cer : (int?)null,
                    PayType = form["Order.PayType"],
                    Advance = decimal.TryParse(Regex.Replace(form["Order.Advance"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var adv) ? adv : (decimal?)null,
                    DiscountAmount = decimal.TryParse(Regex.Replace(form["Order.DiscountAmount"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var discAmt) ? discAmt : (decimal?)null,
                    IPayMode = int.TryParse(form["Order.IPayMode"], out var ipm) ? ipm : (int?)null,
                    Notes = form["Order.Notes"],
                    Message = form["Order.Message"],
                    Total = decimal.TryParse(Regex.Replace(form["Order.Total"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var total) ? total : (decimal?)null,
                    Balance = decimal.TryParse(Regex.Replace(form["Order.BalanceToBePaid"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var bal) ? bal : (decimal?)null,
                    BalanceToBePaid = decimal.TryParse(Regex.Replace(form["Order.BalanceToBePaid"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out bal) ? bal : (decimal?)null
                };

                await LoadBranchSettingsAsync(tenantId);
                if (string.Equals(PosAttenderCheck, "Yes", StringComparison.OrdinalIgnoreCase) && (!manualOrder.OrderTakenById.HasValue || manualOrder.OrderTakenById.Value <= 0))
                {
                    ErrorMessage = "Please select an Order Taken By (Attender).";
                    Order = manualOrder;
                    await LoadPaymentModes();
                    await LoadAttenders();
                    return Page();
                }

                string gstNo = form["gstNo"].ToString();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                    int? contactId = await SaveContactAsync(manualOrder, con, transaction, gstNo);

                    const string updateOrderSql = @"
                        UPDATE tblorder SET
                            orderdate = @OrderDate, deliverydate = @DeliveryDate, deliverytime = @DeliveryTime,
                            ordercustomername = @OrderCustomerName, ordermobileno = @OrderMobileNo, orderalternativeno = @OrderAlternativeNo,
                            address = @Address, pickuplocation = @PickupLocation, ceremonies = @Ceremonies,
                            paytype = @PayType, advance = @Advance, discountamount = @DiscountAmount, ipaymode = @IPayMode,
                            notes = @Notes, message = @Message, total = @Total, balance = @Balance, balancetobepaid = @BalanceToBePaid,
                            pbranch = @PBranch, ordertakenbyid = @OrderTakenById, contactid = COALESCE(@ContactId, contactid)
                        WHERE orderid = @OrderId AND ""CompanyId"" = @CompanyId;";

                    await using (var cmd = new NpgsqlCommand(updateOrderSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@ContactId", (object?)contactId ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@OrderDate", manualOrder.OrderDate);
                        cmd.Parameters.AddWithValue("@DeliveryDate", (object?)manualOrder.DeliveryDate ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@DeliveryTime", (object?)manualOrder.DeliveryTime ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@OrderCustomerName", (object?)manualOrder.OrderCustomerName ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@OrderMobileNo", (object?)manualOrder.OrderMobileNo ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@OrderAlternativeNo", (object?)manualOrder.OrderAlternativeNo ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Address", (object?)manualOrder.Address ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@PickupLocation", (object?)manualOrder.PickupLocation ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Ceremonies", (object?)manualOrder.Ceremonies ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@PayType", (object?)manualOrder.PayType ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Advance", (object?)manualOrder.Advance ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@DiscountAmount", (object?)manualOrder.DiscountAmount ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@IPayMode", (object?)manualOrder.IPayMode ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Notes", (object?)manualOrder.Notes ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Message", (object?)manualOrder.Message ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Total", (object?)manualOrder.Total ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Balance", (object?)manualOrder.Balance ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@BalanceToBePaid", (object?)manualOrder.BalanceToBePaid ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@PBranch", (object?)manualOrder.PBranch ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@OrderTakenById", (object?)manualOrder.OrderTakenById ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@OrderId", manualOrder.OrderId);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    await SaveVoiceAudioAsync(manualOrder.OrderId);

                    const string deleteTransOrderSql = "DELETE FROM tbltransorder WHERE orderid = @OrderId";
                    await using (var deleteCmd = new NpgsqlCommand(deleteTransOrderSql, con, transaction))
                    {
                        deleteCmd.Parameters.AddWithValue("@OrderId", manualOrder.OrderId);
                        await deleteCmd.ExecuteNonQueryAsync();
                    }

                    const string transOrderSql = @"
                        INSERT INTO tbltransorder (
                            ""CompanyId"", ""TenantId"", orderid, cattype, itemtype, categoryid, subcategoryid, flavour, shapeid, shaperate, subshaperate, qty, rate, amount, setno, modelno, modelimgpath, messageoncake, splinstruction, uploadphoto, reference1, reference2, gst, unitmrp, mrpamount, itemsubamount, setnarration
                        ) VALUES (
                            @CompanyId, @TenantId, @OrderId, @CatType, @ItemType, @CategoryId, @SubCategoryId, @Flavour, @ShapeId, @ShapeRate, @SubShapeRate, @Qty, @Rate, @Amount, @SetId, @ModelNo, @ModelImgPath, @MessageOnCake, @SplInstruction, @UploadPhoto, @Reference1, @Reference2, @Gst, @UnitMrp, @MrpAmount, @ItemSubAmount, @SetNarration
                        );";

                    var transOrderKeysUpdate = form.Keys.Where(k => k.StartsWith("Order.TransOrders[")).Select(k => k.Split('[', ']')[1]).Distinct();

                    foreach (var index in transOrderKeysUpdate)
                    {
                        var transOrder = new TransOrder
                        {
                            CompanyId = companyId,
                            TenantId = tenantId,
                            CatType = form[$"Order.TransOrders[{index}].CatType"],
                            ItemType = form[$"Order.TransOrders[{index}].ItemType"],
                            CategoryId = form[$"Order.TransOrders[{index}].CategoryId"],
                            SubCategoryId = form[$"Order.TransOrders[{index}].SubCategoryId"],
                            Flavour = int.TryParse(form[$"Order.TransOrders[{index}].Flavour"], out var flav) ? flav : (int?)null,
                            ShapeId = int.TryParse(form[$"Order.TransOrders[{index}].ShapeId"], out var sid) ? sid : (int?)null,
                            ShapeRate = decimal.TryParse(form[$"Order.TransOrders[{index}].ShapeRate"], out var sr) ? sr : (decimal?)null,
                            SubShapeRate = decimal.TryParse(form[$"Order.TransOrders[{index}].SubShapeRate"], out var ssr) ? ssr : (decimal?)null,
                            Qty = decimal.TryParse(form[$"Order.TransOrders[{index}].Qty"], NumberStyles.Any, CultureInfo.InvariantCulture, out var qty) ? qty : (decimal?)null,
                            Rate = decimal.TryParse(Regex.Replace(form[$"Order.TransOrders[{index}].Rate"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var rate) ? rate : (decimal?)null,
                            Amount = decimal.TryParse(Regex.Replace(form[$"Order.TransOrders[{index}].Amount"].ToString(), @"[^0-9.]", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) ? amount : (decimal?)null,
                            SetId = int.TryParse(form[$"Order.TransOrders[{index}].SetId"], out var setid) ? setid : (int?)null,
                            ModelNo = form[$"Order.TransOrders[{index}].ModelNo"],
                            ModelImgPath = form[$"Order.TransOrders[{index}].ModelImgPath"],
                            MessageOnCake = form[$"Order.TransOrders[{index}].MessageOnCake"],
                            SplInstruction = form[$"Order.TransOrders[{index}].SplInstruction"],
                            UploadPhoto = form[$"Order.TransOrders[{index}].UploadPhoto"],
                            Reference1 = form[$"Order.TransOrders[{index}].Reference1"],
                            Reference2 = form[$"Order.TransOrders[{index}].Reference2"],
                            Gst = decimal.TryParse(form[$"Order.TransOrders[{index}].Gst"], NumberStyles.Any, CultureInfo.InvariantCulture, out var gst) ? gst : (decimal?)null,
                            UnitMrp = decimal.TryParse(form[$"Order.TransOrders[{index}].UnitMrp"], NumberStyles.Any, CultureInfo.InvariantCulture, out var unitMrp) ? unitMrp : (decimal?)null
                        };

                        await using var transOrderCmd = new NpgsqlCommand(transOrderSql, con, transaction);
                        transOrderCmd.Parameters.AddWithValue("@CompanyId", transOrder.CompanyId);
                        transOrderCmd.Parameters.AddWithValue("@TenantId", transOrder.TenantId);
                        transOrderCmd.Parameters.AddWithValue("@OrderId", manualOrder.OrderId);
                        transOrderCmd.Parameters.AddWithValue("@CatType", (object?)transOrder.CatType ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ItemType", (object?)transOrder.ItemType ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@CategoryId", (object?)transOrder.CategoryId ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SubCategoryId", (object?)transOrder.SubCategoryId ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Flavour", (object?)transOrder.Flavour ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ShapeId", (object?)transOrder.ShapeId ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ShapeRate", (object?)transOrder.ShapeRate ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SubShapeRate", (object?)transOrder.SubShapeRate ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Qty", (object?)transOrder.Qty ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Rate", (object?)transOrder.Rate ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Amount", (object?)transOrder.Amount ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SetId", (object?)transOrder.SetId ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ModelNo", (object?)transOrder.ModelNo ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ModelImgPath", (object?)transOrder.ModelImgPath ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@MessageOnCake", (object?)transOrder.MessageOnCake ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SplInstruction", (object?)transOrder.SplInstruction ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@UploadPhoto", (object?)transOrder.UploadPhoto ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Reference1", (object?)transOrder.Reference1 ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Reference2", (object?)transOrder.Reference2 ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@Gst", (object?)transOrder.Gst ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@UnitMrp", (object?)transOrder.UnitMrp ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@MrpAmount", (object?)transOrder.MrpAmount ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@ItemSubAmount", (object?)transOrder.ItemSubAmount ?? DBNull.Value);
                        transOrderCmd.Parameters.AddWithValue("@SetNarration", (object?)transOrder.SetNarration ?? DBNull.Value);

                        await transOrderCmd.ExecuteNonQueryAsync();
                    }

                    await transaction.CommitAsync();
                    return RedirectToPage("./OrderView_Sales");
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Error updating order");
                    ErrorMessage = "Error updating order: " + ex.Message;
                    return Page();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating order");
                ErrorMessage = "Error updating order: " + ex.Message;
                return Page();
            }
        }

        public async Task<IActionResult> OnPostPayAsync()
        {
            if (!await _permissionService.CanEditAsync(User, "/Orderform_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            try
            {
                var companyId = GetCompanyId();
                var tenantId = GetTenantId();
                var form = Request.Form;
                int orderId = int.TryParse(form["Order.OrderId"], out var oid) ? oid : 0;
                decimal balanceToBePaid = decimal.TryParse(form["Order.BalanceToBePaid"], out var b) ? b : 0;
                int balancePayMode = int.TryParse(form["BalancePayMode"], out var bpm) ? bpm : 0;
                bool isDelivered = form["IsDelivered"].ToString().Contains("true");

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                    string bookNo = "";
                    const string bSql = "SELECT bookno FROM tblorder WHERE orderid = @OrderId";
                    using (var bCmd = new NpgsqlCommand(bSql, con, transaction))
                    {
                        bCmd.Parameters.AddWithValue("@OrderId", orderId);
                        var res = await bCmd.ExecuteScalarAsync();
                        if (res != null && res != DBNull.Value) bookNo = res.ToString();
                    }

                    if (balanceToBePaid > 0 && balancePayMode > 0)
                    {
                        const string tSql = @"
                            INSERT INTO public.tblorderpaymenttransaction 
                            (orderid, billno, billdate, paytype, amount, paymodeid, transdate, createdby, ""CompanyId"", ""TenantId"")
                            VALUES (@OrderId, @BillNo, @BillDate, @PayType, @Amount, @Pid, @TransDate, @User, @Cid, @Tid)";
                        using var tCmd = new NpgsqlCommand(tSql, con, transaction);
                        tCmd.Parameters.AddWithValue("@OrderId", orderId);
                        tCmd.Parameters.AddWithValue("@BillNo", (object?)bookNo ?? DBNull.Value);
                        tCmd.Parameters.AddWithValue("@BillDate", DateTime.Today);
                        tCmd.Parameters.AddWithValue("@PayType", "Balance");
                        tCmd.Parameters.AddWithValue("@Amount", balanceToBePaid);
                        tCmd.Parameters.AddWithValue("@Pid", balancePayMode);
                        tCmd.Parameters.AddWithValue("@TransDate", DateTime.Now);
                        tCmd.Parameters.AddWithValue("@User", User.Identity?.Name ?? "system");
                        tCmd.Parameters.AddWithValue("@Cid", companyId);
                        tCmd.Parameters.AddWithValue("@Tid", tenantId);
                        await tCmd.ExecuteNonQueryAsync();
                    }

                    const string sumSql = "SELECT COALESCE(SUM(amount), 0) FROM public.tblorderpaymenttransaction WHERE orderid = @OrderId";
                    using var sumCmd = new NpgsqlCommand(sumSql, con, transaction);
                    sumCmd.Parameters.AddWithValue("@OrderId", orderId);
                    var totalPaidAll = Convert.ToDecimal(await sumCmd.ExecuteScalarAsync());

                    const string totalSql = "SELECT COALESCE(total, 0) FROM tblorder WHERE orderid = @OrderId";
                    using var totalCmd = new NpgsqlCommand(totalSql, con, transaction);
                    totalCmd.Parameters.AddWithValue("@OrderId", orderId);
                    var totalAmt = Convert.ToDecimal(await totalCmd.ExecuteScalarAsync());

                    var newRemBalance = Math.Max(0, totalAmt - totalPaidAll);

                    const string updateSql = @"
                        UPDATE tblorder SET
                            balancetobepaid = @remBal, balance = @remBal
                        WHERE orderid = @OrderId AND ""CompanyId"" = @CompanyId;";
                    using (var cmd = new NpgsqlCommand(updateSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@remBal", newRemBalance);
                        cmd.Parameters.AddWithValue("@OrderId", orderId);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    if (isDelivered)
                    {
                        const string statusSql = @"
                            UPDATE tblordersummary SET
                                deliverstatus = 'Delivered'
                            WHERE orderid = @OrderId AND ""CompanyId"" = @CompanyId;";
                        using (var sCmd = new NpgsqlCommand(statusSql, con, transaction))
                        {
                            sCmd.Parameters.AddWithValue("@OrderId", orderId);
                            sCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            await sCmd.ExecuteNonQueryAsync();
                        }
                    }

                    await transaction.CommitAsync();

                    var printUrl = Url.Page("./OFPrint", new { orderId = orderId, balancePayMode = balancePayMode });
                    var redirectUrl = Url.Page("./OrderView_Sales");
                    return OpenPrintAndRedirect(printUrl, redirectUrl);
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Error processing balance payment");
                    ErrorMessage = "Error processing balance payment: " + ex.Message;
                    return Page();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing balance payment");
                ErrorMessage = "Error processing balance payment: " + ex.Message;
                return Page();
            }
        }

        private static int? GetSetNoFromReader(NpgsqlDataReader reader)
        {
            try
            {
                if (reader["setno"] != DBNull.Value)
                    return Convert.ToInt32(reader["setno"]);
            }
            catch { }

            try
            {
                if (reader["setid"] != DBNull.Value)
                    return Convert.ToInt32(reader["setid"]);
            }
            catch { }

            return null;
        }

        private async Task SaveVoiceAudioAsync(int orderId)
        {
            try
            {
                var uploadsFolder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "voicemsg");
                if (!Directory.Exists(uploadsFolder))
                {
                    Directory.CreateDirectory(uploadsFolder);
                }

                if (VoiceAudioFile != null && VoiceAudioFile.Length > 0)
                {
                    var ext = Path.GetExtension(VoiceAudioFile.FileName);
                    if (string.IsNullOrEmpty(ext)) ext = ".wav";
                    var filePath = Path.Combine(uploadsFolder, $"voice_{orderId}{ext}");
                    using var stream = new FileStream(filePath, FileMode.Create);
                    await VoiceAudioFile.CopyToAsync(stream);
                    _logger.LogInformation("Saved uploaded voice file to {FilePath}", filePath);
                }
                else if (!string.IsNullOrEmpty(VoiceAudioBase64))
                {
                    var base64Data = VoiceAudioBase64;
                    var ext = ".wav";
                    if (base64Data.Contains(","))
                    {
                        var header = base64Data.Split(',')[0];
                        if (header.Contains("mp3")) ext = ".mp3";
                        else if (header.Contains("wav")) ext = ".wav";
                        else if (header.Contains("ogg")) ext = ".ogg";
                        else if (header.Contains("m4a")) ext = ".m4a";
                        else if (header.Contains("webm")) ext = ".webm";
                        base64Data = base64Data.Split(',')[1];
                    }

                    var bytes = Convert.FromBase64String(base64Data);
                    var filePath = Path.Combine(uploadsFolder, $"voice_{orderId}{ext}");
                    await System.IO.File.WriteAllBytesAsync(filePath, bytes);
                    _logger.LogInformation("Saved base64 voice recording to {FilePath}", filePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving voice audio file for OrderId: {OrderId}", orderId);
            }
        }
    }
}
