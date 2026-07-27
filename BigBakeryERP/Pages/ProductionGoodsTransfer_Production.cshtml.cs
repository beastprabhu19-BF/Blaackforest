using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class ProductionTransferItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal Stock { get; set; }
        public string Unit { get; set; }
        public decimal TransferQty { get; set; }
    }

    public class ProductionTransferHistory
    {
        public int Id { get; set; }
        public string DCNo { get; set; }
        public DateTime DCDate { get; set; }
        public string FromProduction { get; set; }
        public string ToProduction { get; set; }
        public string SentBy { get; set; }
        public string Status { get; set; }
    }

    public class ProductionGoodsTransferProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionGoodsTransferProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }
        public bool IsAdmin { get; set; }

        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> FromProductionList { get; set; }
        public List<SelectListItem> ToProductionList { get; set; }

        [BindProperty]
        public Guid FromProductionId { get; set; }

        [BindProperty]
        public Guid ToProductionId { get; set; }

        [BindProperty]
        public string DCNo { get; set; }

        [BindProperty]
        public DateTime DCDate { get; set; }

        [BindProperty]
        public string SentBy { get; set; }

        [BindProperty]
        public List<ProductionTransferItem> TransferItems { get; set; }

        public List<ProductionTransferHistory> TransferHistory { get; set; }

        public ProductionGoodsTransferProductionModel(IConfiguration configuration, ILogger<ProductionGoodsTransferProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            Categories = new List<SelectListItem>();
            FromProductionList = new List<SelectListItem>();
            ToProductionList = new List<SelectListItem>();
            TransferItems = new List<ProductionTransferItem>();
        }

        private Guid GetCompanyId()
        {
            var tenant = _tenantAccessor.Current;
            if (tenant != null) return tenant.CompanyId;
            
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out var id)) return id;

            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // Permission check
            if (!await _permissionService.CanViewAsync(User, "/ProductionGoodsTransfer_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Temporary bypass or assume permission similar to existing page until mapped
             CanAdd = true; // await _permissionService.CanAddAsync(User, "/ProductionGoodsTransfer_Production");
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin" || role == "SuperAdmin";

            await Task.WhenAll(
                LoadCategoriesAsync(),
                LoadProductionListsAsync(),
                LoadNextDCNoAsync(),
                LoadTransferHistoryAsync()
            );

            DCDate = DateTime.Now;

            return Page();
        }

        private async Task LoadCategoriesAsync()
        {
            Categories = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT categoryid, category FROM public.tblcategory 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY category;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading categories."); }
        }

        private async Task LoadProductionListsAsync()
        {
            FromProductionList = new List<SelectListItem>();
            ToProductionList = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- Select Destination --" } };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT productionid, productionname FROM tblproduction 
                                       WHERE companyid = @CompanyId ORDER BY productionname;";
                
                var allProductions = new List<dynamic>();
                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        allProductions.Add(new
                        {
                            Id = reader.GetGuid(0),
                            Name = reader.GetString(1)
                        });
                    }
                }

                // Populate To List
                foreach(var p in allProductions)
                {
                     ToProductionList.Add(new SelectListItem { Value = p.Id.ToString(), Text = p.Name });
                }

                // Populate From List logic
                if (IsAdmin)
                {
                    FromProductionList.Add(new SelectListItem { Value = "", Text = "-- Select Source --" });
                    foreach(var p in allProductions)
                    {
                         FromProductionList.Add(new SelectListItem { Value = p.Id.ToString(), Text = p.Name });
                    }
                }
                else
                {
                    // Non-admin: Lock to their production
                    var userProdId = await GetUserProductionId();
                    if(userProdId.HasValue)
                    {
                        var prod = allProductions.FirstOrDefault(p => p.Id == userProdId.Value);
                        if(prod != null)
                        {
                             FromProductionList.Add(new SelectListItem { Value = prod.Id.ToString(), Text = prod.Name, Selected = true });
                             FromProductionId = prod.Id;
                        }
                    }
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading production lists."); }
        }

        private async Task<Guid?> GetUserProductionId()
        {
             var tenantId = _tenantAccessor.Current?.Id;
             if (tenantId == null) return null;

             try {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                var sql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@tid", tenantId);
                var res = await cmd.ExecuteScalarAsync();
                if (res != null && res != DBNull.Value) return (Guid)res;
             }
             catch(Exception ex) { _logger.LogError(ex, "Error getting user production ID"); }
             return null;
        }

        private async Task LoadNextDCNoAsync()
        {
             var companyId = GetCompanyId();
             try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                // Check newly created table
                const string sql = @"
                    SELECT COALESCE(MAX(CAST(SUBSTRING(dc_no FROM '[0-9]+$') AS INTEGER)), 0) + 1 
                    FROM public.tblproductiontransfer
                    WHERE ""CompanyId"" = @CompanyId;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await cmd.ExecuteScalarAsync();
                int nextNo = Convert.IsDBNull(result) ? 1 : Convert.ToInt32(result);
                DCNo = $"DC-{nextNo}"; // P for Production-Production
            }
            catch (Exception ex) { 
                _logger.LogError(ex, "Error loading next DC, table might not exist."); 
                DCNo = "DC-1"; 
            }
        }

        public async Task<JsonResult> OnGetNextDCNoAsync()
        {
            await LoadNextDCNoAsync();
            return new JsonResult(new { dcNo = DCNo });
        }

        public async Task<JsonResult> OnGetTransferDetailsAsync(int transferId)
        {
            var companyId = GetCompanyId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Get Header Info
                string from = "", to = "";
                const string hSql = "SELECT from_production_name, to_production_name FROM tblproductiontransfer WHERE transfer_id = @id";
                using (var cmd = new NpgsqlCommand(hSql, con))
                {
                    cmd.Parameters.AddWithValue("@id", transferId);
                    using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        from = r.GetString(0);
                        to = r.GetString(1);
                    }
                }

                // Get Items
                var items = new List<dynamic>();
                const string iSql = @"
                    SELECT c.category, i.itemname, t.transfer_qty, COALESCE(u.""UomName"", i.uom, 'Nos')
                    FROM tbltransproductiontransfer t
                    JOIN tblitems i ON t.itemid = i.itemid
                    LEFT JOIN tblcategory c ON t.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId""
                         AND u.""CompanyId"" = i.""CompanyId""
                    WHERE t.transfer_id = @id";
                
                using (var cmd = new NpgsqlCommand(iSql, con))
                {
                    cmd.Parameters.AddWithValue("@id", transferId);
                    using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                    {
                        items.Add(new { 
                            category = r.IsDBNull(0) ? "" : r.GetString(0), 
                            item = r.GetString(1), 
                            qty = r.GetDecimal(2), 
                            unit = r.IsDBNull(3) ? "" : r.GetString(3) 
                        });
                    }
                }

                return new JsonResult(new { success = true, from, to, items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading transfer details.");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        private async Task LoadTransferHistoryAsync()
        {
            TransferHistory = new List<ProductionTransferHistory>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                var userProdId = await GetUserProductionId();
                if (IsAdmin) userProdId = null; // Admin sees all

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT transfer_id, dc_no, dc_date, from_production_name, to_production_name, sent_by, status
                    FROM public.tblproductiontransfer
                    WHERE ""CompanyId"" = @CompanyId AND (from_productionid = @ProdId OR @ProdId IS NULL)
                    ORDER BY dc_date DESC LIMIT 100;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@ProdId", userProdId ?? (object)DBNull.Value);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    TransferHistory.Add(new ProductionTransferHistory
                    {
                        Id = reader.GetInt32(0),
                        DCNo = reader.GetString(1),
                        DCDate = reader.GetDateTime(2),
                        FromProduction = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        ToProduction = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        SentBy = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        Status = reader.IsDBNull(6) ? "" : reader.GetString(6)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading production transfer history."); }
        }

        public async Task<JsonResult> OnGetItemsAsync(Guid fromProductionId, int categoryId)
        {
             var items = new List<ProductionTransferItem>();
             var companyId = GetCompanyId();
             if(companyId == Guid.Empty || fromProductionId == Guid.Empty) return new JsonResult(items);

             try
             {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // CHANGED: Use tblitems and tblcategory instead of ingredients
                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        c.category AS category, 
                        i.itemname AS itemname, 
                        i.itemid AS itemid, 
                        i.categoryid AS categoryid, 
                        COALESCE(p.prod_qty, 0) AS stock,
                        COALESCE(u.""UomName"", i.uom, 'Nos') AS unit
                    FROM public.tblproductionqty p
                    JOIN public.tblitems i ON p.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId""
                         AND u.""CompanyId"" = i.""CompanyId""
                    WHERE i.""CompanyId"" = @CompanyId AND p.productionid = @ProdId AND COALESCE(p.prod_qty, 0) > 0");

                if (categoryId > 0) sqlBuilder.Append(@" AND i.categoryid = @CatId");

                sqlBuilder.Append(@" ORDER BY c.category, i.itemname");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@ProdId", fromProductionId);
                if (categoryId > 0) cmd.Parameters.AddWithValue("@CatId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                 while (await reader.ReadAsync())
                {
                    items.Add(new ProductionTransferItem
                    {
                        CategoryId = reader.GetInt32(3),
                        ItemId = reader.GetInt32(2),
                        Category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        Item = reader.GetString(1),
                        Stock = reader.GetDecimal(4),
                        Unit = reader.IsDBNull(5) ? "Nos" : reader.GetString(5)
                    });
                }
             }
             catch(Exception ex) { _logger.LogError(ex, "Error fetching items for production."); }
             return new JsonResult(items);
        }

        public async Task<JsonResult> OnPostSubmitTransferAsync()
        {
            if (TransferItems == null || !TransferItems.Any())
                return new JsonResult(new { success = false, message = "No items to transfer." });
            
            if (FromProductionId == Guid.Empty || ToProductionId == Guid.Empty)
                 return new JsonResult(new { success = false, message = "Source and Destination are required." });

            if (FromProductionId == ToProductionId)
                 return new JsonResult(new { success = false, message = "Source and Destination cannot be the same." });

            var companyId = GetCompanyId();
             await using var con = new NpgsqlConnection(_conn);
             await con.OpenAsync();
             await using var transaction = await con.BeginTransactionAsync();

             try
             {
                  // --- SERVER-SIDE STOCK VALIDATION ---
                  foreach (var item in TransferItems)
                  {
                      if (item.TransferQty > 0)
                      {
                          decimal availableStock = 0;
                          const string checkStockSql = @"
                              SELECT COALESCE(prod_qty, 0) 
                              FROM public.tblproductionqty 
                              WHERE itemid = @ItemId 
                                AND ""CompanyId"" = @CompanyId 
                                AND (productionid = @ProductionId OR (productionid IS NULL AND @ProductionId IS NULL))";

                          using (var stockCheckCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                          {
                              stockCheckCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                              stockCheckCmd.Parameters.AddWithValue("@CompanyId", companyId);
                              stockCheckCmd.Parameters.AddWithValue("@ProductionId", (object)FromProductionId);
                              
                              var res = await stockCheckCmd.ExecuteScalarAsync();
                              availableStock = res != null ? Convert.ToDecimal(res) : 0;
                          }

                          if (item.TransferQty > availableStock)
                          {
                              await transaction.RollbackAsync();
                              return new JsonResult(new { success = false, message = $"Transfer quantity for '{item.Item}' ({item.TransferQty}) exceeds available Production Stock ({availableStock})." });
                          }
                      }
                  }

                  // Fetch names
                 string fromName = "", toName = "";
                 const string nameSql = "SELECT productionname FROM tblproduction WHERE productionid = @pid";
                 
                 // Get From Name
                 using(var cmd = new NpgsqlCommand(nameSql, con, transaction)){
                     cmd.Parameters.AddWithValue("@pid", FromProductionId);
                     fromName = (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
                 }
                 // Get To Name
                 using(var cmd = new NpgsqlCommand(nameSql, con, transaction)){
                     cmd.Parameters.AddWithValue("@pid", ToProductionId);
                     toName = (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
                 }

                 // --- DISPATCH LOGIC ---
                 bool dispatchRequired = true; // default
                 const string dispatchSettingSql = @"SELECT ""IsDispatchEnabled"" FROM tbldispatchsetting WHERE ""CompanyId"" = @CompanyId AND ""UrlPath"" = @UrlPath AND ""IsActive"" = TRUE LIMIT 1";
                 using (var dispCmd = new NpgsqlCommand(dispatchSettingSql, con, transaction))
                 {
                     dispCmd.Parameters.AddWithValue("@CompanyId", companyId);
                     dispCmd.Parameters.AddWithValue("@UrlPath", "/ProductionGoodsTransfer_Production");
                     var result = await dispCmd.ExecuteScalarAsync();
                     if (result != null && result != DBNull.Value && !(bool)result)
                     {
                         dispatchRequired = false;
                     }
                 }
                 string newStatus = dispatchRequired ? "Transferred" : "Dispatched";
                 // --- END DISPATCH LOGIC ---

                 // 1. Insert Header
                 const string headerSql = @"INSERT INTO public.tblproductiontransfer(
                                dc_no, dc_date, from_productionid, to_productionid, from_production_name, to_production_name, 
                                ""CompanyId"", ""TenantId"", status, sent_by)
                            VALUES (@DCNo, @DCDate, @FromId, @ToId, @FromName, @ToName, @CompanyId, @TenantId, @Status, @SentBy)
                            RETURNING transfer_id;";
                
                 int transferId;
                 using(var cmd = new NpgsqlCommand(headerSql, con, transaction))
                 {
                     cmd.Parameters.AddWithValue("@DCNo", DCNo);
                     cmd.Parameters.AddWithValue("@DCDate", DCDate);
                     cmd.Parameters.AddWithValue("@FromId", FromProductionId);
                     cmd.Parameters.AddWithValue("@ToId", ToProductionId);
                     cmd.Parameters.AddWithValue("@FromName", fromName);
                     cmd.Parameters.AddWithValue("@ToName", toName);
                     cmd.Parameters.AddWithValue("@CompanyId", companyId);
                     cmd.Parameters.AddWithValue("@TenantId", (object)_tenantAccessor.Current?.Id ?? DBNull.Value);
                     cmd.Parameters.AddWithValue("@Status", newStatus);
                     cmd.Parameters.AddWithValue("@SentBy", (object?)SentBy ?? DBNull.Value);
                     transferId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                 }

                 // 2. Process Items
                 const string itemSql = @"INSERT INTO public.tbltransproductiontransfer(
                                transfer_id, dc_no, itemid, categoryid, transfer_qty, unit, ""CompanyId"")
                            VALUES (@TId, @DCNo, @ItemId, @CatId, @Qty, @Unit, @CompanyId)";

                 const string deductSql = @"UPDATE tblproductionqty SET prod_qty = prod_qty - @Qty 
                                            WHERE itemid = @ItemId AND productionid = @ProdId";

                 // Upsert for Add (PostgreSQL 9.5+ ON CONFLICT, using standard insert/check for now to be safe)
                 const string checkDestSql = @"SELECT COUNT(1) FROM tblproductionqty WHERE itemid = @ItemId AND productionid = @ProdId";
                 const string updateDestSql = @"UPDATE tblproductionqty SET prod_qty = prod_qty + @Qty 
                                                WHERE itemid = @ItemId AND productionid = @ProdId";
                 const string insertDestSql = @"INSERT INTO tblproductionqty (itemid, prod_qty, categoryid, productionid, ""CompanyId"")
                                                VALUES (@ItemId, @Qty, @CatId, @ProdId, @CompanyId)";

                 foreach(var item in TransferItems)
                 {
                     if(item.TransferQty <= 0) continue;

                     // Insert Detail
                     using(var cmd = new NpgsqlCommand(itemSql, con, transaction))
                     {
                         cmd.Parameters.AddWithValue("@TId", transferId);
                         cmd.Parameters.AddWithValue("@DCNo", DCNo);
                         cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                         cmd.Parameters.AddWithValue("@CatId", item.CategoryId);
                         cmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                         cmd.Parameters.AddWithValue("@Unit", item.Unit ?? "");
                         cmd.Parameters.AddWithValue("@CompanyId", companyId);
                         await cmd.ExecuteNonQueryAsync();
                     }

                     // Deduct Source
                     using(var cmd = new NpgsqlCommand(deductSql, con, transaction))
                     {
                         cmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                         cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                         cmd.Parameters.AddWithValue("@ProdId", FromProductionId);
                         await cmd.ExecuteNonQueryAsync();
                     }

                     // NOTE: Destination stock addition is now handled by the Receiving module (ProductionGoodsReceived_Production)
                 }

                 await transaction.CommitAsync();
                 return new JsonResult(new { success = true, message = "Transfer successfully completed." });
             }
             catch(Exception ex)
             {
                 await transaction.RollbackAsync();
                 _logger.LogError(ex, "Error submitting production transfer.");
                 return new JsonResult(new { success = false, message = "Error: " + ex.Message });
             }
        }
    }
}
