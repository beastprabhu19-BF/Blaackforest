using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using BigBakeryERP.Api.Models;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using BigBakeryERP.Services;
using BigBakeryERP.Services.ERP;
using Npgsql;
using NpgsqlTypes;

namespace BigBakeryERP.Pages
{
    [IgnoreAntiforgeryToken]
    public class PurchaseOrderModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;
        private readonly ILogger<PurchaseOrderModel> _logger;
        private readonly OcpPlanningService _ocpPlanningService;

        public bool CanView { get; set; }
        public bool CanAdd { get; set; }

        public PurchaseOrderModel(
            IConfiguration configuration, 
            IPermissionService permissionService,
            ILogger<PurchaseOrderModel> logger,
            OcpPlanningService ocpPlanningService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
            _logger = logger;
            _ocpPlanningService = ocpPlanningService;
        }

        // -------------------------------------------------
        // Company ID (fixed or from claims)
        // -------------------------------------------------
        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out Guid id))
                return id;
            return Guid.Empty;
        }

        // -------------------------------------------------
        // Dropdown data
        // -------------------------------------------------
        public List<Supplier> SupplierList { get; set; } = new();
        public List<IngredientMaster> IngredientList { get; set; } = new();
        public List<PrimaryUom> PrimaryUomList { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            var userId = User.FindFirst("UserId")?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return RedirectToPage("/Login");
            }

            CanView = await _permissionService.CanViewAsync(User, "/PurchaseOrder_Store");
            if (!CanView)
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/PurchaseOrder_Store");

            LoadSuppliers();
            LoadIngredients();
            LoadPrimaryUoms();

            return Page();
        }

        private void LoadSuppliers()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string sql = @"SELECT contactid, companyname, address
                           FROM tblcontactmaster 
                           WHERE ""CompanyId""=@cid AND isactive='Y' AND contactTypeId=2
                           ORDER BY companyname;";
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@cid", NpgsqlDbType.Uuid, GetCompanyId());
            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                SupplierList.Add(new Supplier
                {
                    ContactId = rdr.GetInt32(0),
                    CompanyName = rdr.GetString(1),
                    Address = rdr.IsDBNull(2) ? "" : rdr.GetString(2),
                    
                });
            }
        }

        private void LoadIngredients()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string sql = @"SELECT ""IngridID"", ""IngredientName"" 
                           FROM tblingridents 
                           WHERE ""CompanyId""=@cid AND ""IsActive""='Yes'
                           ORDER BY ""IngredientName"";";
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@cid", NpgsqlDbType.Uuid, GetCompanyId());
            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                IngredientList.Add(new IngredientMaster
                {
                    IngridID = rdr.GetInt32(0),
                    IngredientName = rdr.GetString(1)
                });
            }
        }

        private void LoadPrimaryUoms()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string sql = @"SELECT ""PrimaryUOMId"", ""PrimaryName"", ""PrimaryValue"" 
                           FROM tblprimaryuom 
                           WHERE ""CompanyId""=@cid
                           ORDER BY ""PrimaryName"";";
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@cid", NpgsqlDbType.Uuid, GetCompanyId());
            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                PrimaryUomList.Add(new PrimaryUom
                {
                    PrimaryUomid = rdr.GetInt32(0),
                    PrimaryName = rdr.GetString(1),
                    PrimaryValue = rdr.IsDBNull(2) ? 0 : rdr.GetDouble(2)
                });
            }
        }

        // -------------------------------------------------
        // Fetch Unit for Ingredient
        // -------------------------------------------------
        public async Task<JsonResult> OnGetIngredientUnitAsync(int id)
        {
            var storeId = await GetStoreIdAsync();
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            string sql = @"
                SELECT COALESCE(u.""UomName"", i.""Units"", '') as Unit,
                       i.""StoreMinQty"",
                       i.""StoreBufferQty"",
                       COALESCE(s.store_qty, 0) as CurrentQty,
                       COALESCE(p.pending_qty, 0) as PendingQty
                FROM ""tblingridents"" i
                LEFT JOIN ""tbluom"" u ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                LEFT JOIN ""tblstoreqty"" s ON i.""IngridID"" = s.itemid AND s.storeid = @storeid
                LEFT JOIN (
                    SELECT t.""IngredientId"", SUM(t.""Qty"") as pending_qty
                    FROM ""tbltranskitchenpurchaseorder"" t
                    JOIN ""tblkitchenpurchaseorder"" k ON t.""PurchaseorderId"" = k.""purchaseorderId""
                    WHERE k.""Status"" = 'Pending' AND k.""CompanyId"" = @cid AND k.""storeid"" = @storeid
                    GROUP BY t.""IngredientId""
                ) p ON i.""IngridID"" = p.""IngredientId""
                WHERE i.""IngridID"" = @id AND i.""CompanyId"" = @cid";

            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@cid", GetCompanyId());
            cmd.Parameters.AddWithValue("@storeid", storeId ?? Guid.Empty);
            
            string unit = "";
            double minQty = 0;
            double bufferQty = 0;
            double currentQty = 0;
            double pendingQty = 0;

            using (var rdr = await cmd.ExecuteReaderAsync())
            {
                if (await rdr.ReadAsync())
                {
                    unit = rdr["Unit"]?.ToString() ?? "";
                    minQty = rdr["StoreMinQty"] != DBNull.Value ? Convert.ToDouble(rdr["StoreMinQty"]) : 0;
                    bufferQty = rdr["StoreBufferQty"] != DBNull.Value ? Convert.ToDouble(rdr["StoreBufferQty"]) : 0;
                    currentQty = rdr["CurrentQty"] != DBNull.Value ? Convert.ToDouble(rdr["CurrentQty"]) : 0;
                    pendingQty = rdr["PendingQty"] != DBNull.Value ? Convert.ToDouble(rdr["PendingQty"]) : 0;
                }
            }
            return new JsonResult(new { unit = unit, minQty = minQty, bufferQty = bufferQty, currentQty = currentQty, pendingQty = pendingQty });
        }

        // -------------------------------------------------
        // Fetch Ingredients by Supplier
        // -------------------------------------------------
        public JsonResult OnGetIngredientsBySupplier(int supplierId)
        {
            var list = new List<object>();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            // Load from tblingridentsupplier (new mapping table)
            string sql = @"
                SELECT m.""IngredientId"", m.""IngredientName""
                FROM public.tblingridentsupplier m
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
                    IngredientName = rdr.GetString(1)
                });
            }
            return new JsonResult(list);
        }

        // -------------------------------------------------
        // Fetch Purchase History
        // -------------------------------------------------
        public JsonResult OnGetPurchaseHistory(int ingredientId)
        {
            var history = new List<object>();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            // Fetch last 3 purchases for this ingredient
            string sql = @"
                SELECT k.""OrderDate"", c.""companyname"", t.""Rate""
                FROM ""tbltranskitchenpurchaseorder"" t
                JOIN ""tblkitchenpurchaseorder"" k ON t.""PurchaseorderId"" = k.""purchaseorderId""
                LEFT JOIN ""tblcontactmaster"" c ON k.""SupplierId"" = c.""contactid""
                WHERE t.""IngredientId"" = @iid AND k.""CompanyId"" = @cid AND k.""Status"" != 'Cancelled'
                ORDER BY k.""OrderDate"" DESC, k.""purchaseorderId"" DESC
                LIMIT 3";

            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@iid", ingredientId);
            cmd.Parameters.AddWithValue("@cid", GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                history.Add(new
                {
                    OrderDate = rdr.IsDBNull(0) ? "N/A" : rdr.GetDateTime(0).ToString("dd-MM-yyyy"),
                    SupplierName = rdr.IsDBNull(1) ? "Unknown" : rdr.GetString(1),
                    Rate = rdr.IsDBNull(2) ? 0 : rdr.GetDouble(2)
                });
            }
            return new JsonResult(history);
        }

        // -------------------------------------------------
        // Fetch OCP Recommendations for Auto-fill
        // -------------------------------------------------
        public async Task<JsonResult> OnGetOcpRecommendationsAsync(int supplierId, string requestDate, string sourceStoreId)
        {
            try
            {
                var companyId = GetCompanyId();
                var storeId = await GetStoreIdAsync();
                if (companyId == Guid.Empty || !storeId.HasValue)
                {
                    return new JsonResult(new { success = false, message = "Store or Company context missing." });
                }

                if (!DateTime.TryParse(requestDate, out DateTime rDate))
                {
                    return new JsonResult(new { success = false, message = "Invalid request date." });
                }

                Guid? filterId = null;
                if (!string.IsNullOrWhiteSpace(sourceStoreId) && Guid.TryParse(sourceStoreId, out Guid parsedSid)) 
                {
                    filterId = parsedSid;
                }

                _logger.LogInformation("Fetching OCP recommendations for Supplier: {SupplierId}, Store: {StoreId}, Date: {Date}, Filter: {FilterId}", 
                    supplierId, storeId.Value, rDate, filterId);

                // Load from persistence table
                var recommendations = await _ocpPlanningService.GetPurchaseRecommendationsAsync(
                    companyId,
                    storeId.Value,
                    rDate,
                    filterId
                );

                // Filter by the selected supplier
                var filtered = recommendations.Where(r => r.SupplierId == supplierId).ToList();
                _logger.LogInformation("Found {Count} items for auto-fill.", filtered.Count);

                return new JsonResult(new { success = true, items = filtered });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching OCP recommendations for auto-fill (Supplier: {SupplierId}, Date: {Date}, Store: {Store})", supplierId, requestDate, sourceStoreId);
                return new JsonResult(new { success = false, message = "Error loading OCP data: " + ex.Message });
            }
        }

        // -------------------------------------------------
        // Auto-generate next order number
        // -------------------------------------------------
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
            
            // Logic: tblbranchmaster (TenantId) -> storeid
            string sql = @"
                SELECT storeid 
                FROM tblbranchmaster
                WHERE ""TenantId"" = @tid";
                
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

        public IActionResult OnGetNextOrderNo()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string sql = @"SELECT COALESCE(MAX(""OrderNo""),0)+1 FROM tblkitchenpurchaseorder WHERE ""CompanyId""=@cid;";
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@cid", NpgsqlDbType.Uuid, GetCompanyId());
            var result = cmd.ExecuteScalar();
            return Content(result?.ToString() ?? "1");
        }

        // -------------------------------------------------
        // Save Purchase Order
        // -------------------------------------------------
        [HttpPost]
        public async Task<JsonResult> OnPostSavePurchaseOrderAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/PurchaseOrder_Store"))
            {
                return new JsonResult(new { success = false, message = "❌ You do not have permission to add purchase orders." });
            }

            PurchaseOrderData order = null;
            
            // Read request body manually for better control
            try
            {
                Request.EnableBuffering();
                Request.Body.Position = 0;
                using var reader = new StreamReader(Request.Body, leaveOpen: true);
                var rawBody = await reader.ReadToEndAsync();
                Request.Body.Position = 0;

                if (!string.IsNullOrWhiteSpace(rawBody))
                {
                    var options = new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    };
                    order = JsonSerializer.Deserialize<PurchaseOrderData>(rawBody, options);
                }
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = $"❌ Error parsing JSON: {ex.Message}" });
            }

            if (order == null)
                return new JsonResult(new { success = false, message = "❌ Payload missing or invalid JSON" });

            if (order.Items == null || order.Items.Count == 0)
                return new JsonResult(new { success = false, message = "⚠️ No items found" });

            if (order.SupplierId <= 0)
                return new JsonResult(new { success = false, message = "⚠️ Please select a supplier" });

            // Get or generate OrderNo
            int orderNo = order.OrderNo ?? 0;
            if (orderNo <= 0)
            {
                using var conCheck = new NpgsqlConnection(_conn);
                await conCheck.OpenAsync();
                string sqlMax = @"SELECT COALESCE(MAX(""OrderNo""), 0) + 1 FROM ""tblkitchenpurchaseorder"" WHERE ""CompanyId"" = @cid;";
                using var cmdMax = new NpgsqlCommand(sqlMax, conCheck);
                cmdMax.Parameters.AddWithValue("@cid", NpgsqlDbType.Uuid, GetCompanyId());
                orderNo = Convert.ToInt32(await cmdMax.ExecuteScalarAsync());
            }

            var totals = CalculateTotals(order.Items);
            order.Subtotal = totals.Subtotal;
            order.CGST = totals.CGST;
            order.SGST = totals.SGST;
            order.IGST = totals.IGST;
            order.Total = totals.Total;

            var companyId = order.CompanyId ?? GetCompanyId();

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var tx = await con.BeginTransactionAsync();

            try
            {
                string sqlOrder = @"
                    INSERT INTO ""tblkitchenpurchaseorder""
                    (""OrderNo"", ""OrderDate"", ""SupplierId"", ""Subtotal"", ""CGST"", ""SGST"", ""IGST"", ""Total"", ""CompanyId"", ""EntryDate"", ""storeid"", ""Status"")
                    VALUES(@OrderNo, @OrderDate, @SupplierId, @Subtotal, @CGST, @SGST, @IGST, @Total, @CompanyId, CURRENT_TIMESTAMP, @StoreId, 'Pending')
                    RETURNING ""purchaseorderId"";";

                int orderId;
                using (var cmd = new NpgsqlCommand(sqlOrder, con, tx))
                {
                    cmd.Parameters.AddWithValue("@OrderNo", orderNo);
                    cmd.Parameters.AddWithValue("@OrderDate", order.OrderDate ?? DateTime.UtcNow);
                    cmd.Parameters.AddWithValue("@SupplierId", order.SupplierId);
                
                    cmd.Parameters.AddWithValue("@Subtotal", order.Subtotal);
                    cmd.Parameters.AddWithValue("@CGST", order.CGST);
                    cmd.Parameters.AddWithValue("@SGST", order.SGST);
                    cmd.Parameters.AddWithValue("@IGST", order.IGST);
                    cmd.Parameters.AddWithValue("@Total", order.Total);
                    cmd.Parameters.AddWithValue("@CompanyId", order.CompanyId ?? GetCompanyId());

                    // Fetch and save StoreId
                    var storeId = await GetStoreIdAsync();
                    cmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);

                    orderId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                }

                string sqlItem = @"
                    INSERT INTO ""tbltranskitchenpurchaseorder""
                    (""PurchaseorderId"", ""IngredientId"", ""Qty"", ""Rate"", ""Amount"", ""Tax"", ""Units"", ""PQty"", ""PunitsId"", ""Pvalue"", ""CompanyId"")
                    VALUES(@poid, @iid, @qty, @rate, @amt, @tax, @units, @pqty, @punits, @pval, @cid);";

                foreach (var item in order.Items)
                {
                    using var cmd = new NpgsqlCommand(sqlItem, con, tx);
                    cmd.Parameters.AddWithValue("@poid", orderId);
                    cmd.Parameters.AddWithValue("@iid", item.IngredientId);
                    cmd.Parameters.AddWithValue("@qty", item.Qty);
                    cmd.Parameters.AddWithValue("@rate", item.Rate);
                    cmd.Parameters.AddWithValue("@amt", item.Amount);
                    cmd.Parameters.AddWithValue("@tax", item.Tax);
                    cmd.Parameters.AddWithValue("@units", item.Units ?? "");
                    cmd.Parameters.AddWithValue("@pqty", item.PQty);
                    cmd.Parameters.AddWithValue("@punits", item.PunitsId);
                    cmd.Parameters.AddWithValue("@pval", item.Pvalue);
                    cmd.Parameters.AddWithValue("@cid", GetCompanyId());
                    await cmd.ExecuteNonQueryAsync();
                }

                await tx.CommitAsync();
                return new JsonResult(new { success = true, message = "✅ Purchase Order saved successfully!", purchaseOrderId = orderId });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                return new JsonResult(new { success = false, message = $"❌ Error saving order: {ex.Message}" });
            }
        }

        // -------------------------------------------------
        // Calculate Totals
        // -------------------------------------------------
        private (double Subtotal, double CGST, double SGST, double IGST, double Total)
        CalculateTotals(List<PurchaseOrderItem> items)
        {
            double subtotal = 0, gstTotal = 0;
            foreach (var item in items)
            {
                double baseAmt = item.Qty * item.Rate;
                double gstAmt = (baseAmt * item.Tax) / 100;
                subtotal += baseAmt;
                gstTotal += gstAmt;
            }
            // Always use CGST/SGST (split GST equally)
            double cgst = gstTotal / 2;
            double sgst = gstTotal / 2;
            double igst = 0;
            double total = subtotal + gstTotal;
            return (subtotal, cgst, sgst, igst, total);
        }

        // -------------------------------------------------
        // DTOs
        // -------------------------------------------------
        public class PurchaseOrderData
        {
            public int? OrderNo { get; set; }
            public DateTime? OrderDate { get; set; }
            public int SupplierId { get; set; }
            public double Subtotal { get; set; }
            public double CGST { get; set; }
            public double SGST { get; set; }
            public double IGST { get; set; }
            public double Total { get; set; }
            public Guid? CompanyId { get; set; }
            public List<PurchaseOrderItem> Items { get; set; } = new();
        }

        public class PurchaseOrderItem
        {
            public int IngredientId { get; set; }
            public double Qty { get; set; }
            public double Rate { get; set; }
            public double Amount { get; set; }
            public double Tax { get; set; }
            public string Units { get; set; }
            public double PQty { get; set; }
            public int PunitsId { get; set; }
            public double Pvalue { get; set; }
        }

        public class Supplier
        {
            public int ContactId { get; set; }
            public string CompanyName { get; set; }
            public string Address { get; set; }
        }

        public class IngredientMaster
        {
            public int IngridID { get; set; }
            public string IngredientName { get; set; }
        }

        public class PrimaryUom
        {
            public int PrimaryUomid { get; set; }
            public string PrimaryName { get; set; }
            public double PrimaryValue { get; set; }
        }
    }
}
