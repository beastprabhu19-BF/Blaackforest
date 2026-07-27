using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Rendering;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class PurchaseGridItem
    {
        public int PurchaseId { get; set; }
        public string PurchaseNo { get; set; } = string.Empty;
        public DateTime PurchaseDate { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public decimal Subtotal { get; set; }
        public decimal CGST { get; set; }
        public decimal SGST { get; set; }
        public decimal IGST { get; set; }
        public decimal Total { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime EntryDate { get; set; }
    }

    [IgnoreAntiforgeryToken]
    public class PurchaseGridStoreModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<PurchaseGridStoreModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<PurchaseGridItem> PurchaseList { get; set; } = new();
        public List<SelectListItem> SupplierList { get; set; } = new();
        
        [BindProperty(SupportsGet = true)]
        public int? SupplierId { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public DateTime? FromDate { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public DateTime? ToDate { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public string SearchType { get; set; } = "All";
        
        [BindProperty(SupportsGet = true)]
        public string SearchText { get; set; } = string.Empty;

        [BindProperty(SupportsGet = true)]
        public string DateType { get; set; } = "BillDate";

        public bool CanAdd { get; set; }

        public PurchaseGridStoreModel(IConfiguration configuration, ILogger<PurchaseGridStoreModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private async Task<Guid?> GetStoreIdAsync()
        {
            var tenantIdClaim = User.FindFirst("TenantId");
            if (tenantIdClaim == null || !Guid.TryParse(tenantIdClaim.Value, out Guid tenantId))
                return null;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT p.storeid 
                    FROM tblbranchmaster b
                    JOIN tblproduction p ON b.productionid = p.productionid
                    WHERE b.""TenantId"" = @tid";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@tid", tenantId);

                var result = await cmd.ExecuteScalarAsync();
                if (result != null && result != DBNull.Value)
                {
                    if (result is Guid g) return g;
                    if (Guid.TryParse(result.ToString(), out Guid parsed)) return parsed;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting store ID");
            }
            return null;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/PurchaseGrid_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/PurchaseGrid_Store");
            CanEdit = await _permissionService.CanEditAsync(User, "/PurchaseGrid_Store");

            // Default dates to Today if not provided
            if (!FromDate.HasValue) FromDate = DateTime.Today;
            if (!ToDate.HasValue) ToDate = DateTime.Today;

            await LoadSuppliersAsync();
            await LoadPurchasesAsync();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/PurchaseGrid_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/PurchaseGrid_Store");
            CanEdit = await _permissionService.CanEditAsync(User, "/PurchaseGrid_Store");

            // Dates are already bound from POST
            await LoadSuppliersAsync();
            await LoadPurchasesAsync();
            return Page();
        }

        private async Task LoadSuppliersAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                // Fetch contacts that are marked as suppliers (contactTypeId=2)
                const string sql = @"SELECT contactid, companyname FROM tblcontactmaster WHERE ""CompanyId"" = @cid AND isactive='Y' AND contactTypeId=2 ORDER BY companyname";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);
                
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    SupplierList.Add(new SelectListItem
                    {
                        Value = reader["contactid"].ToString(),
                        Text = reader["companyname"].ToString()
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading suppliers list");
            }
        }

        public IActionResult OnPostEdit(int id)
        {
            TempData["EditPurchaseId"] = id;
            return RedirectToPage("/Purchase_Store");
        }

        public bool CanEdit { get; set; }

        private async Task LoadPurchasesAsync()
        {
            var companyId = GetCompanyId();
            var storeId = await GetStoreIdAsync();

            if (companyId == Guid.Empty || storeId == null)
            {
                _logger.LogWarning("Cannot load purchases: CompanyId or StoreId is missing");
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        p.""purchaseId"",
                        p.""BillNo"" as purchaseno,
                        p.""BillDate"" as purchasedate,
                        COALESCE(c.companyname, 'N/A') as suppliername,
                        p.""Subtotal"" as subtotal,
                        p.""CGST"" as cgst,
                        p.""SGST"" as sgst,
                        p.""IGST"" as igst,
                        p.""Total"" as total,
                        COALESCE(p.""Status"", 'Completed') as status,
                        p.""EntryDate"" as entrytime
                    FROM ""tblkitchenpurchase_prodcntrl"" p
                    LEFT JOIN tblcontactmaster c ON p.""SupplierId"" = c.contactid
                    WHERE p.""CompanyId"" = @CompanyId 
                      AND p.storeid = @StoreId";

                if (SupplierId.HasValue && SupplierId > 0)
                    sql += " AND p.\"SupplierId\" = @SupplierId";
                
                string dateColumn = DateType == "EntryDate" ? "p.\"EntryDate\"" : "p.\"BillDate\"";

                if (FromDate.HasValue)
                    sql += $" AND {dateColumn}::date >= @FromDate";
                
                if (ToDate.HasValue)
                    sql += $" AND {dateColumn}::date <= @ToDate";

                if (!string.IsNullOrEmpty(SearchText))
                {
                    var search = $"%{SearchText}%";
                    if (SearchType == "PurchaseNo")
                        sql += " AND p.\"BillNo\" ILIKE @SearchText";
                    else if (SearchType == "SupplierName")
                        sql += " AND c.companyname ILIKE @SearchText";
                    else // All
                        sql += " AND (p.\"BillNo\" ILIKE @SearchText OR c.companyname ILIKE @SearchText)";
                }

                sql += $" ORDER BY {dateColumn} DESC, p.\"BillNo\" DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@StoreId", storeId.Value);

                if (SupplierId.HasValue && SupplierId > 0)
                    cmd.Parameters.AddWithValue("@SupplierId", SupplierId.Value);
                if (FromDate.HasValue)
                    cmd.Parameters.AddWithValue("@FromDate", FromDate.Value.Date);
                if (ToDate.HasValue)
                    cmd.Parameters.AddWithValue("@ToDate", ToDate.Value.Date);
                if (!string.IsNullOrEmpty(SearchText))
                    cmd.Parameters.AddWithValue("@SearchText", $"%{SearchText}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    PurchaseList.Add(new PurchaseGridItem
                    {
                        PurchaseId = reader.GetInt32(reader.GetOrdinal("purchaseId")),
                        PurchaseNo = reader.IsDBNull(reader.GetOrdinal("purchaseno")) ? "" : reader.GetValue(reader.GetOrdinal("purchaseno")).ToString(),
                        PurchaseDate = reader.GetDateTime(reader.GetOrdinal("purchasedate")),
                        SupplierName = reader.GetString(reader.GetOrdinal("suppliername")),
                        Subtotal = reader.GetDecimal(reader.GetOrdinal("subtotal")),
                        CGST = reader.GetDecimal(reader.GetOrdinal("cgst")),
                        SGST = reader.GetDecimal(reader.GetOrdinal("sgst")),
                        IGST = reader.GetDecimal(reader.GetOrdinal("igst")),
                        Total = reader.GetDecimal(reader.GetOrdinal("total")),
                        Status = reader.GetString(reader.GetOrdinal("status")),
                        EntryDate = reader.GetDateTime(reader.GetOrdinal("entrytime"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading purchases");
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

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Header from tblkitchenpurchase_prodcntrl
                string sqlHeader = @"
                    SELECT p.""SupplierId"", p.""Subtotal"", p.""CGST"", p.""SGST"", p.""IGST"", p.""Total"", 
                           c.""companyname"" as SupplierName, c.""address"" as SupplierAddress, p.""BillNo"", p.""BillDate"",
                           p.""FreightCharge"", p.""DiscountAmount"", p.""RoundOff""
                    FROM ""tblkitchenpurchase_prodcntrl"" p
                    LEFT JOIN ""tblcontactmaster"" c ON p.""SupplierId"" = c.""contactid""
                    WHERE p.""purchaseId"" = @id AND p.""CompanyId"" = @cid";

                await using (var cmd = new NpgsqlCommand(sqlHeader, con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    if (await rdr.ReadAsync())
                    {
                        supplierId = rdr.GetInt32(0);
                        header = new
                        {
                            BillNo = rdr["BillNo"].ToString(),
                            BillDate = Convert.ToDateTime(rdr["BillDate"]).ToString("dd/MM/yyyy"),
                            SupplierName = rdr["SupplierName"].ToString(),
                            SupplierAddress = rdr["SupplierAddress"].ToString(),
                            SubTotal = Convert.ToDecimal(rdr["Subtotal"]),
                            CGST = Convert.ToDecimal(rdr["CGST"]),
                            SGST = Convert.ToDecimal(rdr["SGST"]),
                            IGST = Convert.ToDecimal(rdr["IGST"]),
                            Total = Convert.ToDecimal(rdr["Total"]),
                            FreightCharge = Convert.ToDecimal(rdr["FreightCharge"]),
                            Discount = Convert.ToDecimal(rdr["DiscountAmount"]),
                            RoundOff = Convert.ToDecimal(rdr["RoundOff"])
                        };
                    }
                }

                if (header == null) return new JsonResult(new { success = false, message = "Purchase not found" });

                // 2. Fetch Items from tbltranskitchenpurchase_prodcntrl
                string sqlItems = @"
                    SELECT i.""IngredientName"", t.""Qty"", t.""Rate"", t.""Amount"", t.""Tax"", t.""Units"", t.""PUqty""
                    FROM ""tbltranskitchenpurchase_prodcntrl"" t
                    LEFT JOIN ""tblingridents"" i ON t.""IngredientId"" = i.""IngridID""
                    WHERE t.""PurchaseId"" = @id AND t.""CompanyId"" = @cid";

                await using (var cmd = new NpgsqlCommand(sqlItems, con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        items.Add(new
                        {
                            IngredientName = rdr["IngredientName"].ToString(),
                            Qty = Convert.ToDecimal(rdr["PUqty"]), // Use PUqty as primary display qty
                            Rate = Convert.ToDecimal(rdr["Rate"]),
                            Amount = Convert.ToDecimal(rdr["Amount"]),
                            Tax = Convert.ToDecimal(rdr["Tax"]),
                            Units = rdr["Units"].ToString()
                        });
                    }
                }

                return new JsonResult(new { success = true, header = header, items = items });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }
}
