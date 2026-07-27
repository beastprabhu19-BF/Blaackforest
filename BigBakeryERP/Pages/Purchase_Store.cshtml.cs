using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using BigBakeryERP.Services;
using Npgsql;
using NpgsqlTypes;

namespace BigBakeryERP.Pages
{
    public class PurchaseModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;

        public bool CanView { get; set; }
        public bool CanAdd { get; set; }

        public PurchaseModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        // -------------------------------------------------
        // Get CompanyId (from Claims or fixed for testing)
        // -------------------------------------------------
        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;

            return Guid.Empty;
        }

        // -------------------------------------------------
        // Page lists
        // -------------------------------------------------
        public List<PaymentMode> PaymentModeList { get; set; } = new();
        public List<Supplier> SupplierList { get; set; } = new();
        public List<PrimaryUom> PrimaryUomList { get; set; } = new();
        public List<IngredientMaster> IngredientList { get; set; } = new();
        public List<PurchaseOrder> OrderList { get; set; } = new();

        public async Task<IActionResult> OnGet()
        {
            CanView = await _permissionService.CanViewAsync(User, "/Purchase_Store");
            if (!CanView)
                return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/Purchase_Store");

            LoadPaymentModes();
            LoadIngredients();
            LoadSuppliers();
            LoadPrimaryUoms();
            await LoadOrdersAsync();

            if (TempData["EditPurchaseId"] != null)
            {
                ViewData["EditPurchaseId"] = TempData["EditPurchaseId"];
                TempData.Keep("EditPurchaseId"); // Keep it if needed for reload or just to be safe
            }

            return Page();
        }

        // -------------------------------------------------
        // Load dropdowns
        // -------------------------------------------------
        private void LoadPaymentModes()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT paymentid, paymentmode 
                             FROM tblpaymentmode 
                             WHERE ""CompanyId"" = @CompanyId
                             ORDER BY paymentmode;";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                PaymentModeList.Add(new PaymentMode
                {
                    PaymentId = rdr.GetInt32(0),
                    PaymentModeName = rdr.GetString(1)
                });
            }
        }

        private void LoadSuppliers()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT contactid, companyname, address 
                             FROM tblcontactmaster
                             WHERE ""CompanyId"" = @CompanyId AND isactive='Y' AND contactTypeId=2
                             ORDER BY companyname;";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                SupplierList.Add(new Supplier
                {
                    ContactId = rdr.GetInt32(0),
                    CompanyName = rdr.GetString(1),
                    Address = rdr.IsDBNull(2) ? "" : rdr.GetString(2)
                });
            }
        }

        private void LoadIngredients()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT ""IngridID"", ""IngredientName"", COALESCE(""LastPurRate"", 0), COALESCE(""CostPerKg"", 0) 
                              FROM tblingridents
                              WHERE ""CompanyId""=@CompanyId AND ""IsActive""='Yes'
                              ORDER BY ""IngredientName"";";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                IngredientList.Add(new IngredientMaster
                {
                    IngridID = rdr.GetInt32(0),
                    IngredientName = rdr.GetString(1),
                    LastPurRate = rdr.IsDBNull(2) ? 0 : Convert.ToDouble(rdr[2]),
                    CostPerKg = rdr.IsDBNull(3) ? 0 : Convert.ToDouble(rdr[3])
                });
            }
        }

        private void LoadPrimaryUoms()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT ""PrimaryUOMId"", ""PrimaryName"", ""PrimaryValue""
                             FROM tblprimaryuom
                             WHERE ""CompanyId""=@CompanyId
                             ORDER BY ""PrimaryName"";";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                PrimaryUomList.Add(new PrimaryUom
                {
                    PrimaryUomid = rdr.GetInt32(0),
                    PrimaryName = rdr.GetString(1),
                    PrimaryValue = rdr.IsDBNull(2) ? 0.0 : rdr.GetDouble(2)
                });
            }
        }

        private async Task LoadOrdersAsync()
        {
            var storeId = await GetStoreIdAsync();
            if (!storeId.HasValue)
                return; // No orders if StoreId cannot be determined

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string query = @"SELECT ""purchaseorderId"", ""OrderNo""
                             FROM tblkitchenpurchaseorder
                             WHERE ""CompanyId""=@CompanyId AND ""storeid""=@StoreId AND ""Status""='Pending' AND ""isapproved""=true
                             ORDER BY ""OrderNo"" DESC;";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());
            cmd.Parameters.AddWithValue("@StoreId", NpgsqlDbType.Uuid, storeId.Value);

            using var rdr = await cmd.ExecuteReaderAsync();
            while (await rdr.ReadAsync())
            {
                OrderList.Add(new PurchaseOrder
                {
                    PurchaseOrderId = rdr.GetInt32(0),
                    OrderNo = rdr.GetInt32(1)
                });
            }
        }

        public JsonResult OnGetIngredientsBySupplier(int supplierId)
        {
            var list = new List<object>();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            // Load from tblingridentsupplier (new mapping table)
            string sql = @"
                SELECT m.""IngredientId"", m.""IngredientName"",
                       COALESCE(m.""LastPurRate"", 0) AS Rate,
                       COALESCE(i.""CostPerKg"", 0) AS Cost
                FROM public.tblingridentsupplier m
                LEFT JOIN public.tblingridents i ON m.""IngredientId"" = i.""IngridID""
                WHERE m.""SupplierId"" = @sid
                  AND m.""CompanyId"" = @cid
                ORDER BY m.""IngredientName"";";

            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@cid", GetCompanyId());
            cmd.Parameters.AddWithValue("@sid", supplierId);

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                list.Add(new
                {
                    IngridID = rdr.GetInt32(0),
                    IngredientName = rdr.GetString(1),
                    Rate = rdr.IsDBNull(2) ? 0 : Convert.ToDouble(rdr[2]),
                    Cost = rdr.IsDBNull(3) ? 0 : Convert.ToDouble(rdr[3])
                });
            }
            return new JsonResult(list);
        }

        public async Task<JsonResult> OnGetOrderDetailsAsync(int id)
        {
            try 
            {
                var companyId = GetCompanyId();
                object header = null;
                int supplierId = 0;
                var items = new List<object>();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Header
                // tblkitchenpurchaseorder typically has lowercase 'purchaseorderId' if created via 'RETURNING "purchaseorderId"'.
                // Checking previous files, it seems consistent.
                string sqlHeader = @"
                    SELECT p.""SupplierId"", p.""Subtotal"", p.""CGST"", p.""SGST"", p.""IGST"", p.""Total"", 
                           c.""address"" as SupplierAddress
                    FROM ""tblkitchenpurchaseorder"" p
                    LEFT JOIN ""tblcontactmaster"" c ON p.""SupplierId"" = c.""contactid""
                    WHERE p.""purchaseorderId"" = @id AND p.""CompanyId"" = @cid";

                using (var cmd = new NpgsqlCommand(sqlHeader, con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    using var rdr = await cmd.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        supplierId = rdr.GetInt32(0);
                        header = new 
                        {
                            SupplierID = supplierId,
                            SubTotal = rdr.IsDBNull(1) ? 0 : Convert.ToDouble(rdr[1]),
                            CGST = rdr.IsDBNull(2) ? 0 : Convert.ToDouble(rdr[2]),
                            SGST = rdr.IsDBNull(3) ? 0 : Convert.ToDouble(rdr[3]),
                            IGST = rdr.IsDBNull(4) ? 0 : Convert.ToDouble(rdr[4]),
                            Total = rdr.IsDBNull(5) ? 0 : Convert.ToDouble(rdr[5]),
                        };
                    }
                }

                if (header == null) return new JsonResult(new { success = false, message = "Order not found" });

                // 2. Fetch Items
                // tbltranskitchenpurchaseorder was inserted with "PurchaseorderId" (PascalCase P).
                string sqlItems = @"
                    SELECT t.""IngredientId"", i.""IngredientName"", t.""Qty"", t.""Rate"", t.""Amount"", t.""Tax"", t.""Units"", 
                           t.""PunitsId"", t.""Pvalue"", t.""PQty"",
                           COALESCE((
                                SELECT SUM(tp.""Qty"")
                                FROM ""tbltranskitchenpurchase_prodcntrl"" tp
                                JOIN ""tblkitchenpurchase_prodcntrl"" hp ON tp.""PurchaseId"" = hp.""purchaseId""
                                WHERE hp.""PurchaseOrderId"" = @id AND tp.""IngredientId"" = t.""IngredientId""
                           )::numeric, 0) as ReceivedQty
                    FROM ""tbltranskitchenpurchaseorder"" t
                    LEFT JOIN ""tblingridents"" i ON t.""IngredientId"" = i.""IngridID""
                    WHERE t.""PurchaseorderId"" = @id AND t.""CompanyId"" = @cid";

                using (var cmd = new NpgsqlCommand(sqlItems, con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        double orderedQty = rdr.IsDBNull(2) ? 0 : Convert.ToDouble(rdr[2]);
                        double receivedQty = rdr.IsDBNull(10) ? 0 : Convert.ToDouble(rdr[10]);
                        double remainingQty = orderedQty - receivedQty;
                        
                        if (remainingQty > 0)
                        {
                            items.Add(new 
                            {
                                IngredientID = rdr.GetInt32(0),
                                IngredientName = rdr.IsDBNull(1) ? "" : rdr[1].ToString(), 
                                Qty = remainingQty,
                                Rate = rdr.IsDBNull(3) ? 0 : Convert.ToDouble(rdr[3]),
                                Amount = remainingQty * (rdr.IsDBNull(3) ? 0 : Convert.ToDouble(rdr[3])),
                                Tax = rdr.IsDBNull(5) ? 0 : Convert.ToDouble(rdr[5]),
                                Units = rdr.IsDBNull(6) ? "" : rdr[6].ToString(),
                                PUqty = rdr.IsDBNull(9) ? 0 : Convert.ToDouble(rdr[9])
                            });
                        }
                    }
                }

                // Get address
                string supplierAddress = "";
                if (supplierId > 0)
                {
                    using (var cmd = new NpgsqlCommand("SELECT \"address\" FROM \"tblcontactmaster\" WHERE \"contactid\"=@sid", con))
                    {
                        cmd.Parameters.AddWithValue("@sid", supplierId);
                        var obj = await cmd.ExecuteScalarAsync();
                        supplierAddress = obj?.ToString() ?? "";
                    }
                }

                return new JsonResult(new
                {
                    success = true,
                    header = header,
                    address = supplierAddress,
                    items = items
                        });
            }
            catch(Exception ex)
            {
                return new JsonResult(new { success = false, message = "Server Error: " + ex.Message });
            }
        }

        public async Task<JsonResult> OnGetPurchaseDetailsAsync(int id)
        {
            try 
            {
                var companyId = GetCompanyId();
                object header = null;
                int supplierId = 0;
                var items = new List<object>();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Header from tblkitchenpurchase_prodcntrl
                string sqlHeader = @"
                    SELECT p.""SupplierId"", p.""Subtotal"", p.""CGST"", p.""SGST"", p.""IGST"", p.""Total"", 
                           c.""address"" as SupplierAddress, p.""BillNo"", p.""BillDate"", p.""Paymode"",
                           p.""FreightCharge"", p.""DiscountAmount"", p.""RoundOff"", p.""PurchaseOrderId""
                    FROM ""tblkitchenpurchase_prodcntrl"" p
                    LEFT JOIN ""tblcontactmaster"" c ON p.""SupplierId"" = c.""contactid""
                    WHERE p.""purchaseId"" = @id AND p.""CompanyId"" = @cid";

                using (var cmd = new NpgsqlCommand(sqlHeader, con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    using var rdr = await cmd.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        supplierId = rdr.GetInt32(0);
                        header = new 
                        {
                            SupplierID = supplierId,
                            SubTotal = rdr.IsDBNull(1) ? 0 : Convert.ToDouble(rdr[1]),
                            CGST = rdr.IsDBNull(2) ? 0 : Convert.ToDouble(rdr[2]),
                            SGST = rdr.IsDBNull(3) ? 0 : Convert.ToDouble(rdr[3]),
                            IGST = rdr.IsDBNull(4) ? 0 : Convert.ToDouble(rdr[4]),
                            Total = rdr.IsDBNull(5) ? 0 : Convert.ToDouble(rdr[5]),
                            BillNo = rdr.IsDBNull(7) ? "" : rdr.GetValue(7).ToString(),
                            BillDate = rdr.IsDBNull(8) ? (DateTime?)null : rdr.GetDateTime(8),
                            PaymentId = rdr.IsDBNull(9) ? 0 : rdr.GetInt32(9),
                            FreightCharge = rdr.IsDBNull(10) ? 0 : Convert.ToDouble(rdr[10]),
                            Discount = rdr.IsDBNull(11) ? 0 : Convert.ToDouble(rdr[11]),
                            RoundOff = rdr.IsDBNull(12) ? 0 : Convert.ToDouble(rdr[12]),
                            PurchaseOrderId = rdr.IsDBNull(13) ? 0 : rdr.GetInt32(13)
                        };
                    }
                }

                if (header == null) return new JsonResult(new { success = false, message = "Purchase not found" });

                // 2. Fetch Items from tbltranskitchenpurchase_prodcntrl
                string sqlItems = @"
                    SELECT t.""IngredientId"", i.""IngredientName"", t.""Qty"", t.""Rate"", t.""Amount"", t.""Tax"", t.""Units"", 
                           t.""Punitsid"", t.""Pvalue"", t.""PUqty"", t.""PerKgRate"", t.""ExpiryDate"", t.""Narrations"", t.""Disc"", t.""DiscountAmnt""
                    FROM ""tbltranskitchenpurchase_prodcntrl"" t
                    LEFT JOIN ""tblingridents"" i ON t.""IngredientId"" = i.""IngridID""
                    WHERE t.""PurchaseId"" = @id AND t.""CompanyId"" = @cid";

                using (var cmd = new NpgsqlCommand(sqlItems, con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                         items.Add(new 
                         {
                            IngredientID = rdr.GetInt32(0),
                            IngredientName = rdr.IsDBNull(1) ? "" : rdr[1].ToString(), 
                            Qty = rdr.IsDBNull(9) ? 0 : Convert.ToDouble(rdr[9]), // Use PUqty as displayed Qty
                            Rate = rdr.IsDBNull(3) ? 0 : Convert.ToDouble(rdr[3]),
                            Amount = rdr.IsDBNull(4) ? 0 : Convert.ToDouble(rdr[4]),
                            Tax = rdr.IsDBNull(5) ? 0 : Convert.ToDouble(rdr[5]),
                            Units = rdr.IsDBNull(6) ? "" : rdr[6].ToString(),
                            PUqty = rdr.IsDBNull(9) ? 0 : Convert.ToDouble(rdr[9]),
                            PerKgRate = rdr.IsDBNull(10) ? 0 : Convert.ToDouble(rdr[10]),
                            ExpiryDate = rdr.IsDBNull(11) ? (string?)null : rdr.GetDateTime(11).ToString("yyyy-MM-dd"),
                            Narrations = rdr.IsDBNull(12) ? "" : rdr.GetString(12),
                            Disc = rdr.IsDBNull(13) ? 0 : Convert.ToDouble(rdr[13]),
                            DiscountAmnt = rdr.IsDBNull(14) ? 0 : Convert.ToDouble(rdr[14])
                        });
                    }
                }

                // Get address
                string supplierAddress = "";
                if (supplierId > 0)
                {
                    using (var cmd = new NpgsqlCommand("SELECT \"address\" FROM \"tblcontactmaster\" WHERE \"contactid\"=@sid", con))
                    {
                        cmd.Parameters.AddWithValue("@sid", supplierId);
                        var obj = await cmd.ExecuteScalarAsync();
                        supplierAddress = obj?.ToString() ?? "";
                    }
                }

                return new JsonResult(new
                {
                    success = true,
                    header = new 
                    {
                        supplierId = header.GetType().GetProperty("SupplierID").GetValue(header, null),
                        subTotal = header.GetType().GetProperty("SubTotal").GetValue(header, null),
                        cgst = header.GetType().GetProperty("CGST").GetValue(header, null),
                        sgst = header.GetType().GetProperty("SGST").GetValue(header, null),
                        igst = header.GetType().GetProperty("IGST").GetValue(header, null),
                        total = header.GetType().GetProperty("Total").GetValue(header, null),
                        billNo = header.GetType().GetProperty("BillNo").GetValue(header, null),
                        billDate = header.GetType().GetProperty("BillDate").GetValue(header, null),
                        paymentId = header.GetType().GetProperty("PaymentId").GetValue(header, null),
                        freightCharge = header.GetType().GetProperty("FreightCharge").GetValue(header, null),
                        discount = header.GetType().GetProperty("Discount").GetValue(header, null),
                        roundOff = header.GetType().GetProperty("RoundOff").GetValue(header, null),
                        purchaseOrderId = header.GetType().GetProperty("PurchaseOrderId").GetValue(header, null)
                    },
                    address = supplierAddress,
                    items = items.Select(i => new 
                    {
                        ingredientID = i.GetType().GetProperty("IngredientID").GetValue(i, null),
                        ingredientName = i.GetType().GetProperty("IngredientName").GetValue(i, null),
                        qty = i.GetType().GetProperty("Qty").GetValue(i, null),
                        rate = i.GetType().GetProperty("Rate").GetValue(i, null),
                        amount = i.GetType().GetProperty("Amount").GetValue(i, null),
                        tax = i.GetType().GetProperty("Tax").GetValue(i, null),
                        units = i.GetType().GetProperty("Units").GetValue(i, null),
                        pUqty = i.GetType().GetProperty("PUqty").GetValue(i, null),
                        perKgRate = i.GetType().GetProperty("PerKgRate").GetValue(i, null),
                        expiryDate = i.GetType().GetProperty("ExpiryDate").GetValue(i, null),
                        narrations = i.GetType().GetProperty("Narrations").GetValue(i, null),
                        disc = i.GetType().GetProperty("Disc").GetValue(i, null),
                        discountAmnt = i.GetType().GetProperty("DiscountAmnt").GetValue(i, null)
                    }).ToList()
                });
            }
            catch(Exception ex)
            {
                return new JsonResult(new { success = false, message = "Server Error: " + ex.Message });
            }
        }

        public JsonResult OnGetIngredientUnit(int id)
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string sql = @"
                SELECT COALESCE(u.""UomName"", i.""Units"", '') 
                FROM ""tblingridents"" i
                LEFT JOIN ""tbluom"" u ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                WHERE i.""IngridID"" = @id AND i.""CompanyId"" = @cid";

            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@cid", GetCompanyId());
            var result = cmd.ExecuteScalar();
            return new JsonResult(new { unit = result?.ToString() ?? "" });
        }

        public async Task<JsonResult> OnGetNextBillNoAsync()
        {
            var companyId = GetCompanyId();
            var storeId = await GetStoreIdAsync();
            if (!storeId.HasValue) return new JsonResult(new { success = false, nextBillNo = "" });

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Get the next purchaseId from the sequence to use as the suffix
            long nextId = 1;
            try
            {
                using var cmdSeq = new NpgsqlCommand("SELECT nextval(pg_get_serial_sequence('tblkitchenpurchase_prodcntrl', 'purchaseId'))", con);
                nextId = Convert.ToInt64(await cmdSeq.ExecuteScalarAsync());
                
                // Rollback the sequence increment since we are only peeking (optional, but nextval is safer if we want to guarantee unique)
                // Actually, let's keep it to ensure if multiple users open the page, they see different IDs.
            }
            catch { }

            // We don't need the max BillNo anymore since it's manually entered
            return new JsonResult(new { success = true, nextId = nextId });
        }

        // -------------------------------------------------
        // Get StoreId from Tenant -> Production -> Store
        // -------------------------------------------------
        private async Task<Guid?> GetStoreIdAsync()
        {
            var tenantIdClaim = User.FindFirst("TenantId");
            if (tenantIdClaim == null || !Guid.TryParse(tenantIdClaim.Value, out Guid tenantId))
                return null;

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            
            // Logic: tblbranchmaster (TenantId) -> tblproduction (ProductionId) -> storeid
            string sql = @"
                SELECT p.storeid 
                FROM tblbranchmaster b
                JOIN tblproduction p ON b.productionid = p.productionid
                WHERE b.""TenantId"" = @tid";
                
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@tid", tenantId);
            
            var result = await cmd.ExecuteScalarAsync();
            if (result != null && result != DBNull.Value)
            {
                if (result is Guid g) return g;
                if (Guid.TryParse(result.ToString(), out Guid parsed)) return parsed;
            }
            return null;
        }

        // -------------------------------------------------
        // ? Save Purchase (called on Save click)
        // -------------------------------------------------
        [IgnoreAntiforgeryToken]
        public async Task<JsonResult> OnPostSubmitAsync([FromBody] SaveRequest request)
        {
            if (request == null || request.header == null)
            {
                var errors = string.Join("; ", ModelState.Values
                                        .SelectMany(v => v.Errors)
                                        .Select(e => e.ErrorMessage + " " + e.Exception?.Message));
                return new JsonResult(new { success = false, message = "Invalid data: " + errors });
            }

            // Check Permissions
            if (request.header.PurchaseId > 0)
            {
                 if (!await _permissionService.CanEditAsync(User, "/Purchase_Store"))
                    return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to edit purchases." });
            }
            else
            {
                 if (!await _permissionService.CanAddAsync(User, "/Purchase_Store"))
                    return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to add purchases." });
            }

            if (request == null || request.items == null || !request.items.Any())
                return new JsonResult(new { success = false, message = "No data received" });

            var companyId = GetCompanyId();
            var storeId = await GetStoreIdAsync(); // Fetch StoreId before transaction

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var tx = await con.BeginTransactionAsync();

            try
            {
                int purchaseId = request.header.PurchaseId;

                // ==========================================
                // UPDATE MODE
                // ==========================================
                if (purchaseId > 0)
                {
                    // 1. Reverse Stock for Existing Items
                    // Fetch existing items to know what to subtract
                    var oldItems = new List<(int IngredientId, double PUqty)>();
                    string fetchOldSql = @"SELECT ""IngredientId"", ""PUqty"" 
                                           FROM ""tbltranskitchenpurchase_prodcntrl"" 
                                           WHERE ""PurchaseId"" = @pid";
                    using (var cmdFetch = new NpgsqlCommand(fetchOldSql, con, tx))
                    {
                        cmdFetch.Parameters.AddWithValue("@pid", purchaseId);
                        using var rdr = await cmdFetch.ExecuteReaderAsync();
                        while (await rdr.ReadAsync())
                        {
                            oldItems.Add((rdr.GetInt32(0), rdr.GetDouble(1)));
                        }
                    }

                    if (storeId.HasValue)
                    {
                        string reverseStockSql = @"UPDATE tblstoreqty 
                                                   SET store_qty = store_qty - @Qty 
                                                   WHERE itemid = @ItemId AND storeid = @StoreId";
                        foreach (var old in oldItems)
                        {
                            using var cmdRev = new NpgsqlCommand(reverseStockSql, con, tx);
                            cmdRev.Parameters.AddWithValue("@Qty", old.PUqty);
                            cmdRev.Parameters.AddWithValue("@ItemId", old.IngredientId);
                            cmdRev.Parameters.AddWithValue("@StoreId", storeId.Value);
                            await cmdRev.ExecuteNonQueryAsync();
                        }
                    }

                    // 2. Delete Existing Trans Items
                    string deleteSql = @"DELETE FROM ""tbltranskitchenpurchase_prodcntrl"" WHERE ""PurchaseId"" = @pid";
                    using (var cmdDel = new NpgsqlCommand(deleteSql, con, tx))
                    {
                        cmdDel.Parameters.AddWithValue("@pid", purchaseId);
                        await cmdDel.ExecuteNonQueryAsync();
                    }

                    // 3. Update Header
                    string updateHeaderSql = @"
                        UPDATE ""tblkitchenpurchase_prodcntrl""
                        SET ""BillNo""=@BillNo, ""BillDate""=@BillDate, ""SupplierId""=@SupplierId, 
                            ""Subtotal""=@Subtotal, ""Tax""=@Tax, ""Total""=@Total, ""Paymode""=@Paymode, 
                            ""CGST""=@CGST, ""SGST""=@SGST, ""IGST""=@IGST, ""DiscountAmount""=@DiscountAmount, 
                            ""FreightCharge""=@FreightCharge, ""RoundOff""=@RoundOff, ""PurchaseOrderId""=@PurchaseOrderId
                        WHERE ""purchaseId""=@PurchaseId AND ""CompanyId""=@CompanyId";

                    using (var cmdUpd = new NpgsqlCommand(updateHeaderSql, con, tx))
                    {
                        cmdUpd.Parameters.AddWithValue("@BillNo", !string.IsNullOrEmpty(request.header.BillNo) ? request.header.BillNo : (object)DBNull.Value);
                        cmdUpd.Parameters.AddWithValue("@BillDate", request.header.BillDate ?? (object)DBNull.Value);
                        cmdUpd.Parameters.AddWithValue("@SupplierId", request.header.SupplierID);
                        cmdUpd.Parameters.AddWithValue("@Subtotal", request.header.SubTotal);
                        cmdUpd.Parameters.AddWithValue("@Tax", request.header.Tax);
                        cmdUpd.Parameters.AddWithValue("@Total", request.header.Total);
                        cmdUpd.Parameters.AddWithValue("@Paymode", request.header.PaymentId);
                        cmdUpd.Parameters.AddWithValue("@CGST", request.header.CGST);
                        cmdUpd.Parameters.AddWithValue("@SGST", request.header.SGST);
                        cmdUpd.Parameters.AddWithValue("@IGST", request.header.IGST);
                        cmdUpd.Parameters.AddWithValue("@DiscountAmount", request.header.Discount);
                        cmdUpd.Parameters.AddWithValue("@FreightCharge", request.header.FreightCharge);
                        cmdUpd.Parameters.AddWithValue("@RoundOff", request.header.RoundOff);
                        cmdUpd.Parameters.AddWithValue("@PurchaseOrderId", request.header.PurchaseOrderId);
                        cmdUpd.Parameters.AddWithValue("@PurchaseId", purchaseId);
                        cmdUpd.Parameters.AddWithValue("@CompanyId", companyId);
                        await cmdUpd.ExecuteNonQueryAsync();

                        // Sync BillNo suffix after update
                        string billNo = request.header.BillNo;
                        if (!string.IsNullOrEmpty(billNo))
                        {
                            string prefix = billNo.Contains("/") ? billNo.Split('/')[0] : billNo;
                            string correctBillNo = $"{prefix}/{purchaseId}";
                            if (correctBillNo != billNo)
                            {
                                using var cmdFix = new NpgsqlCommand("UPDATE \"tblkitchenpurchase_prodcntrl\" SET \"BillNo\" = @bn WHERE \"purchaseId\" = @pid", con, tx);
                                cmdFix.Parameters.AddWithValue("@bn", correctBillNo);
                                cmdFix.Parameters.AddWithValue("@pid", purchaseId);
                                await cmdFix.ExecuteNonQueryAsync();
                            }
                        }
                    }
                }
                // ==========================================
                // INSERT MODE
                // ==========================================
                else
                {
                     string headerSql = @"
                        INSERT INTO ""tblkitchenpurchase_prodcntrl""
                        (""BillNo"", ""BillDate"", ""SupplierId"", ""EntryDate"", ""Subtotal"", ""Tax"", ""Total"",
                         ""Paymode"", ""CGST"", ""SGST"", ""IGST"", ""DiscountAmount"", ""FreightCharge"",
                         ""Status"", ""RoundOff"", ""CompanyId"", ""PurchaseOrderId"", ""storeid"")
                        VALUES
                        (@BillNo, @BillDate, @SupplierId, @EntryDate, @Subtotal, @Tax, @Total,
                         @Paymode, @CGST, @SGST, @IGST, @DiscountAmount, @FreightCharge,
                         'Active', @RoundOff, @CompanyId, @PurchaseOrderId, @StoreId)
                        RETURNING ""purchaseId"";";

                    using var cmdHeader = new NpgsqlCommand(headerSql, con, tx);
                    cmdHeader.Parameters.AddWithValue("@BillNo", !string.IsNullOrEmpty(request.header.BillNo) ? (object)request.header.BillNo : DBNull.Value);
                    cmdHeader.Parameters.AddWithValue("@BillDate", request.header.BillDate ?? (object)DBNull.Value);
                    cmdHeader.Parameters.AddWithValue("@SupplierId", request.header.SupplierID);
                    cmdHeader.Parameters.AddWithValue("@EntryDate", DateTime.UtcNow);
                    cmdHeader.Parameters.AddWithValue("@Subtotal", request.header.SubTotal);
                    cmdHeader.Parameters.AddWithValue("@Tax", request.header.Tax);
                    cmdHeader.Parameters.AddWithValue("@Total", request.header.Total);
                    cmdHeader.Parameters.AddWithValue("@Paymode", request.header.PaymentId);
                    cmdHeader.Parameters.AddWithValue("@CGST", request.header.CGST);
                    cmdHeader.Parameters.AddWithValue("@SGST", request.header.SGST);
                    cmdHeader.Parameters.AddWithValue("@IGST", request.header.IGST);
                    cmdHeader.Parameters.AddWithValue("@DiscountAmount", request.header.Discount);
                    cmdHeader.Parameters.AddWithValue("@FreightCharge", request.header.FreightCharge);
                    cmdHeader.Parameters.AddWithValue("@RoundOff", request.header.RoundOff);
                    cmdHeader.Parameters.AddWithValue("@CompanyId", companyId);
                    cmdHeader.Parameters.AddWithValue("@PurchaseOrderId", request.header.PurchaseOrderId);
                    cmdHeader.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);

                    purchaseId = Convert.ToInt32(await cmdHeader.ExecuteScalarAsync());

                    // Ensure the BillNo suffix matches the actual purchaseId assigned by the database
                    string finalBillNo = request.header.BillNo;
                    if (!string.IsNullOrEmpty(finalBillNo))
                    {
                        string prefix = finalBillNo.Contains("/") ? finalBillNo.Split('/')[0] : finalBillNo;
                        finalBillNo = $"{prefix}/{purchaseId}";
                        
                        using (var cmdUpdateBillNo = new NpgsqlCommand("UPDATE \"tblkitchenpurchase_prodcntrl\" SET \"BillNo\" = @bn WHERE \"purchaseId\" = @pid", con, tx))
                        {
                            cmdUpdateBillNo.Parameters.AddWithValue("@bn", finalBillNo);
                            cmdUpdateBillNo.Parameters.AddWithValue("@pid", purchaseId);
                            await cmdUpdateBillNo.ExecuteNonQueryAsync();
                        }
                    }
                }

                // ==========================================
                // INSERT ITEMS & UPDATE STOCK (Common)
                // ==========================================
                string itemSql = @"
                    INSERT INTO ""tbltranskitchenpurchase_prodcntrl""
                    (""PurchaseId"", ""IngredientId"", ""Qty"", ""Rate"", ""Amount"", ""Tax"", ""Units"",
                     ""Disc"", ""DiscountAmnt"", ""ExpiryDate"", ""Narrations"", ""PUqty"", ""PerKgRate"",
                     ""Punitsid"", ""Pvalue"", ""BrandId"", ""Status"", ""RQty"", ""RPUQTY"",
                     ""stckmaintain"", ""CompanyId"")
                    VALUES
                    (@PurchaseId, @IngredientId, @Qty, @Rate, @Amount, @Tax, @Units,
                     @Disc, @DiscountAmnt, @ExpiryDate, @Narrations, @PUqty, @PerKgRate,
                     @Punitsid, @Pvalue, @BrandId, 'Active', 0.0, 0.0, 'Yes', @CompanyId);";

                foreach (var item in request.items)
                {
                    using var cmdItem = new NpgsqlCommand(itemSql, con, tx);
                    cmdItem.Parameters.AddWithValue("@PurchaseId", purchaseId);
                    cmdItem.Parameters.AddWithValue("@IngredientId", item.IngredientID);
                    cmdItem.Parameters.AddWithValue("@Qty", item.Qty);
                    cmdItem.Parameters.AddWithValue("@Rate", item.Rate);
                    cmdItem.Parameters.AddWithValue("@Amount", item.Amount);
                    cmdItem.Parameters.AddWithValue("@Tax", item.Tax);
                    cmdItem.Parameters.AddWithValue("@Units", item.Units ?? (object)DBNull.Value);
                    cmdItem.Parameters.AddWithValue("@Disc", item.Disc);
                    cmdItem.Parameters.AddWithValue("@DiscountAmnt", item.DiscountAmnt);
                    cmdItem.Parameters.AddWithValue("@ExpiryDate", item.ExpiryDate ?? (object)DBNull.Value);
                    cmdItem.Parameters.AddWithValue("@Narrations", item.Narrations ?? (object)DBNull.Value);
                    cmdItem.Parameters.AddWithValue("@PUqty", item.PUqty);
                    cmdItem.Parameters.AddWithValue("@PerKgRate", item.PerKgRate);
                    cmdItem.Parameters.AddWithValue("@Punitsid", 0);
                    cmdItem.Parameters.AddWithValue("@Pvalue", 0.0);
                    cmdItem.Parameters.AddWithValue("@BrandId", 0);
                    cmdItem.Parameters.AddWithValue("@CompanyId", companyId);
                    await cmdItem.ExecuteNonQueryAsync();

                    // --- Update Stock in tblstoreqty ---
                    // Check if stock record exists for this ingredient and store
                    string checkStockSql = @"SELECT COUNT(1) 
                                             FROM tblstoreqty 
                                             WHERE itemid = @ItemId 
                                               AND ""CompanyId"" = @CompanyId 
                                               AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";
                    
                    using var checkCmd = new NpgsqlCommand(checkStockSql, con, tx);
                    checkCmd.Parameters.AddWithValue("@ItemId", item.IngredientID);
                    checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    checkCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                    
                    long stockExists = (long)await checkCmd.ExecuteScalarAsync();

                    if (stockExists > 0)
                    {
                        // Update existing stock - add the purchased quantity
                        string updateStockSql = @"UPDATE tblstoreqty 
                                                  SET store_qty = store_qty + @Qty 
                                                  WHERE itemid = @ItemId 
                                                    AND ""CompanyId"" = @CompanyId 
                                                    AND (storeid = @StoreId OR (storeid IS NULL AND @StoreId IS NULL))";
                        
                        using var updateCmd = new NpgsqlCommand(updateStockSql, con, tx);
                        updateCmd.Parameters.AddWithValue("@ItemId", item.IngredientID);
                        updateCmd.Parameters.AddWithValue("@Qty", item.PUqty);
                        updateCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        updateCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        await updateCmd.ExecuteNonQueryAsync();
                    }
                    else
                    {
                        // Insert new stock record
                        // Get ingredient category for the insert
                        string getCategorySql = @"SELECT ""IngCatID"" FROM tblingridents WHERE ""IngridID"" = @IngredientId";
                        using var catCmd = new NpgsqlCommand(getCategorySql, con, tx);
                        catCmd.Parameters.AddWithValue("@IngredientId", item.IngredientID);
                        var categoryResult = await catCmd.ExecuteScalarAsync();
                        int categoryId = categoryResult != null && categoryResult != DBNull.Value ? Convert.ToInt32(categoryResult) : 0;

                        string insertStockSql = @"INSERT INTO tblstoreqty 
                                                  (itemid, store_qty, categoryid, storeid, ""CompanyId"") 
                                                  VALUES 
                                                  (@ItemId, @Qty, @CategoryId, @StoreId, @CompanyId)";
                        
                        using var insertCmd = new NpgsqlCommand(insertStockSql, con, tx);
                        insertCmd.Parameters.AddWithValue("@ItemId", item.IngredientID);
                        insertCmd.Parameters.AddWithValue("@Qty", item.PUqty);
                        insertCmd.Parameters.AddWithValue("@CategoryId", categoryId);
                        insertCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                        insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await insertCmd.ExecuteNonQueryAsync();
                    }
                }

                // --- Check if Purchase Order is Fully Received ---
                if (request.header.PurchaseOrderId > 0)
                {
                    // Check if all items from the purchase order have been fully received
                    string checkOrderCompletionSql = @"
                        SELECT COUNT(*) 
                        FROM tbltranskitchenpurchaseorder po
                        WHERE po.""PurchaseorderId"" = @PurchaseOrderId
                          AND po.""Qty"" > COALESCE((
                              SELECT SUM(p.""Qty"")::numeric
                              FROM tbltranskitchenpurchase_prodcntrl p
                              JOIN tblkitchenpurchase_prodcntrl h ON p.""PurchaseId"" = h.""purchaseId""
                              WHERE h.""PurchaseOrderId"" = @PurchaseOrderId
                                AND p.""IngredientId"" = po.""IngredientId""
                          ), 0.0)";

                    using var checkCmd = new NpgsqlCommand(checkOrderCompletionSql, con, tx);
                    checkCmd.Parameters.AddWithValue("@PurchaseOrderId", request.header.PurchaseOrderId);
                    
                    long pendingItems = (long)await checkCmd.ExecuteScalarAsync();

                    // If no pending items (all quantities fully received), mark order as Completed
                    if (pendingItems == 0)
                    {
                        string updateOrderStatusSql = @"
                            UPDATE tblkitchenpurchaseorder 
                            SET ""Status"" = 'Completed' 
                            WHERE ""purchaseorderId"" = @PurchaseOrderId";

                        using var updateStatusCmd = new NpgsqlCommand(updateOrderStatusSql, con, tx);
                        updateStatusCmd.Parameters.AddWithValue("@PurchaseOrderId", request.header.PurchaseOrderId);
                        await updateStatusCmd.ExecuteNonQueryAsync();
                    }
                }

                await tx.CommitAsync();
                return new JsonResult(new { success = true, purchaseId, message = "Purchase saved successfully!" });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // -------------------------------------------------
        // DTO Classes
        // -------------------------------------------------
        public class SaveRequest
        {
            public PurchaseHeader header { get; set; }
            public List<PurchaseItem> items { get; set; }
        }

     
       
        public class PaymentMode { public int PaymentId { get; set; } public string PaymentModeName { get; set; } }
        public class PurchaseOrder { public int PurchaseOrderId { get; set; } public int OrderNo { get; set; } }
    }
}
