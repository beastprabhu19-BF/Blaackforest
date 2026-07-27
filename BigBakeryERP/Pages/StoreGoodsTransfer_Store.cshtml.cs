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
using System.Security.Claims;
using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Pages
{
    public class StoreTransferRow
    {
        public int TransferId { get; set; }
        public string DCNo { get; set; }
        public DateTime DCDate { get; set; }
        public string FromStoreName { get; set; }
        public string ToStoreName { get; set; }
        public string SentBy { get; set; }
        public string Status { get; set; }
    }

    public class StoreTransferItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal Stock { get; set; }
        public string Unit { get; set; }
        public decimal TransferQty { get; set; }
    }

    public class StoreGoodsTransferStoreModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreGoodsTransferStoreModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> FromStoreList { get; set; }
        public List<SelectListItem> ToStoreList { get; set; }

        [BindProperty]
        public Guid? FromStoreId { get; set; }

        [BindProperty]
        public Guid ToStoreId { get; set; }

        [BindProperty]
        public string DCNo { get; set; }

        [BindProperty]
        public DateTime DCDate { get; set; } = DateTime.Now;

        [BindProperty]
        [Required(ErrorMessage = "Sent By field is required.")]
        public string SentBy { get; set; }
        
        [BindProperty]
        public List<StoreTransferItem> TransferItems { get; set; }

        // History & Filters
        public List<StoreTransferRow> RecentTransfers { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime? FilterFromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime? FilterToDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public Guid? FilterToStoreId { get; set; }

        [BindProperty(SupportsGet = true)]
        public string FilterDCNo { get; set; }

        public bool CanAdd { get; set; }

        public StoreGoodsTransferStoreModel(IConfiguration configuration, ILogger<StoreGoodsTransferStoreModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }


        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreGoodsTransfer_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";
            CanAdd = await _permissionService.CanAddAsync(User, "/StoreGoodsTransfer_Store");

            // Set default filter dates if not provided
            if (FilterFromDate == null) FilterFromDate = DateTime.Now;
            if (FilterToDate == null) FilterToDate = DateTime.Now;

            await Task.WhenAll(
                LoadCategoriesAsync(),
                LoadStoreListsAsync(),
                LoadNextDCNoAsync(),
                LoadRecentTransfersAsync()
            );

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
                const string sql = @"SELECT ""IngCatID"", ""IngreCategory"" FROM public.tblingridentscategory 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY ""IngreCategory"";";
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

        private async Task LoadStoreListsAsync()
        {
            FromStoreList = new List<SelectListItem>();
            ToStoreList = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- Select Destination --" } };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT storeid, storename FROM tblstore 
                                       WHERE companyid = @CompanyId ORDER BY storename;";
                
                var allStores = new List<dynamic>();
                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        allStores.Add(new
                        {
                            Id = reader.GetGuid(0),
                            Name = reader.GetString(1)
                        });
                    }
                }

                // Populate To List
                foreach(var s in allStores)
                {
                     ToStoreList.Add(new SelectListItem { Value = s.Id.ToString(), Text = s.Name });
                }

                // Populate From List logic
                if (IsAdmin)
                {
                    FromStoreList.Add(new SelectListItem { Value = "", Text = "-- Select Source --" });
                    foreach(var s in allStores)
                    {
                         FromStoreList.Add(new SelectListItem { Value = s.Id.ToString(), Text = s.Name });
                    }
                }
                else
                {
                    // Non-admin: Lock to their Store
                    var userStoreId = await GetUserStoreId();
                    if(userStoreId.HasValue)
                    {
                        var st = allStores.FirstOrDefault(s => s.Id == userStoreId.Value);
                        if(st != null)
                        {
                             FromStoreList.Add(new SelectListItem { Value = st.Id.ToString(), Text = st.Name, Selected = true });
                             FromStoreId = st.Id;
                        }
                    }
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading store lists."); }
        }

        private async Task<Guid?> GetUserStoreId()
        {
             var tenantId = _tenantAccessor.Current?.Id;
             if (tenantId == null) return null;

             try {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                var sql = @"SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@tid", tenantId);
                var res = await cmd.ExecuteScalarAsync();
                if (res != null && res != DBNull.Value) return (Guid)res;
             }
             catch(Exception ex) { _logger.LogError(ex, "Error getting user store ID"); }
             return null;
        }

        private async Task LoadNextDCNoAsync()
        {
             var companyId = GetCompanyId();
             try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                const string sql = @"
                    SELECT COALESCE(MAX(CAST(SUBSTRING(dc_no FROM '[0-9]+$') AS INTEGER)), 0) + 1 
                    FROM public.tblstoretransfer
                    WHERE ""CompanyId"" = @CompanyId;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await cmd.ExecuteScalarAsync();
                int nextNo = Convert.IsDBNull(result) ? 1 : Convert.ToInt32(result);
                DCNo = $"DC-{nextNo}";
            }
            catch (Exception ex) { 
                _logger.LogError(ex, "Error loading next DC."); 
                DCNo = "DC-1"; 
            }
        }

        private async Task LoadRecentTransfersAsync()
        {
            RecentTransfers.Clear();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder(@"
                    SELECT transfer_id, dc_no, dc_date, from_store_name, to_store_name, sent_by, status
                    FROM public.tblstoretransfer
                    WHERE ""CompanyId"" = @CompanyId");

                // If not admin, restrict to transfers from or to their store
                if (!IsAdmin)
                {
                    var userStoreId = await GetUserStoreId();
                    if (userStoreId.HasValue)
                    {
                        sqlBuilder.Append(" AND (from_storeid = @UserStoreId OR to_storeid = @UserStoreId)");
                    }
                }

                if (FilterFromDate.HasValue) sqlBuilder.Append(" AND dc_date >= @FromDate");
                if (FilterToDate.HasValue) sqlBuilder.Append(" AND dc_date <= @ToDate");
                if (FilterToStoreId.HasValue && FilterToStoreId.Value != Guid.Empty) sqlBuilder.Append(" AND to_storeid = @ToStoreId");
                if (!string.IsNullOrEmpty(FilterDCNo)) sqlBuilder.Append(" AND dc_no ILIKE @FilterDCNo");

                sqlBuilder.Append(" ORDER BY dc_date DESC, transfer_id DESC LIMIT 100;");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                
                if (!IsAdmin)
                {
                    var userStoreId = await GetUserStoreId();
                    if (userStoreId.HasValue) cmd.Parameters.AddWithValue("@UserStoreId", userStoreId.Value);
                }

                if (FilterFromDate.HasValue) cmd.Parameters.AddWithValue("@FromDate", FilterFromDate.Value.Date);
                if (FilterToDate.HasValue) cmd.Parameters.AddWithValue("@ToDate", FilterToDate.Value.Date.Date.AddDays(1).AddSeconds(-1));
                if (FilterToStoreId.HasValue && FilterToStoreId.Value != Guid.Empty) cmd.Parameters.AddWithValue("@ToStoreId", FilterToStoreId.Value);
                if (!string.IsNullOrEmpty(FilterDCNo)) cmd.Parameters.AddWithValue("@FilterDCNo", $"%{FilterDCNo}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    RecentTransfers.Add(new StoreTransferRow
                    {
                        TransferId = reader.GetInt32(0),
                        DCNo = reader.GetString(1),
                        DCDate = reader.GetDateTime(2),
                        FromStoreName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        ToStoreName = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        SentBy = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        Status = reader.IsDBNull(6) ? "" : reader.GetString(6)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading recent transfers.");
            }
        }

        public async Task<JsonResult> OnGetTransferDetailsAsync(int transferId)
        {
            var details = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT t.dc_no, i.""IngredientName"", c.""IngreCategory"", t.transfer_qty, t.unit
                    FROM public.tbltransstoretransfer t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    WHERE t.transfer_id = @TransferId
                    ORDER BY c.""IngreCategory"", i.""IngredientName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TransferId", transferId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new
                    {
                        DCNo = reader.GetString(0),
                        ItemName = reader.GetString(1),
                        Category = reader.GetString(2),
                        Qty = reader.GetDecimal(3),
                        Unit = reader.GetString(4)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading transfer details.");
            }
            return new JsonResult(details);
        }

        public async Task<JsonResult> OnGetItemsAsync(Guid fromStoreId, int categoryId)
        {
             var items = new List<StoreTransferItem>();
             var companyId = GetCompanyId();
             if(companyId == Guid.Empty || fromStoreId == Guid.Empty) return new JsonResult(items);

             try
             {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Query tblstoreqty + tblingridents
                // Fix: tblingridents uses "IngridID", not itemid
                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        c.""IngreCategory"" AS category, 
                        i.""IngredientName"" AS itemname, 
                        i.""IngridID"" AS itemid, 
                        i.""IngCatID"" AS categoryid, 
                        COALESCE(p.store_qty, 0) AS stock,
                        COALESCE(u.""UomName"", i.""Units"", 'Nos') AS unit
                    FROM public.tblstoreqty p
                    JOIN public.tblingridents i ON p.itemid = i.""IngridID""
                    LEFT JOIN public.tblingridentscategory c ON i.""IngCatID"" = c.""IngCatID""
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE i.""CompanyId"" = @CompanyId AND p.storeid = @StoreId");

                if (categoryId > 0) sqlBuilder.Append(@" AND i.""IngCatID"" = @CatId");

                sqlBuilder.Append(@" ORDER BY c.""IngreCategory"", i.""IngredientName""");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@StoreId", fromStoreId);
                if (categoryId > 0) cmd.Parameters.AddWithValue("@CatId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                 while (await reader.ReadAsync())
                {
                    items.Add(new StoreTransferItem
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
             catch(Exception ex) { _logger.LogError(ex, "Error fetching items for store."); }
             return new JsonResult(items);
        }

        public async Task<IActionResult> OnPostSubmitTransferAsync()
        {
            if (TransferItems == null || !TransferItems.Any()) return new JsonResult(new { success = false, message = "No items to transfer." });
            if (FromStoreId == null || FromStoreId == Guid.Empty) return new JsonResult(new { success = false, message = "Source Store invalid." });
            if (ToStoreId == Guid.Empty) return new JsonResult(new { success = false, message = "Select Destination Store." });
            if (FromStoreId == ToStoreId) return new JsonResult(new { success = false, message = "Source and Destination cannot be same." });
            if (string.IsNullOrWhiteSpace(SentBy)) return new JsonResult(new { success = false, message = "Sent By field is required." });

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Company invalid." });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var trans = await con.BeginTransactionAsync();

            try
            {
                // --- SERVER-SIDE STOCK VALIDATION ---
                foreach (var item in TransferItems)
                {
                    if (item.TransferQty > 0)
                    {
                        decimal availableStock = 0;
                        const string checkStockSql = @"
                            SELECT COALESCE(store_qty, 0) 
                            FROM public.tblstoreqty 
                            WHERE itemid = @ItemId 
                              AND ""CompanyId"" = @CompanyId 
                              AND storeid = @StoreId";

                        using (var stockCheckCmd = new NpgsqlCommand(checkStockSql, con, trans))
                        {
                            stockCheckCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            stockCheckCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            stockCheckCmd.Parameters.AddWithValue("@StoreId", FromStoreId.Value);
                            
                            var res = await stockCheckCmd.ExecuteScalarAsync();
                            availableStock = res != null ? Convert.ToDecimal(res) : 0;
                        }

                        if (item.TransferQty > availableStock)
                        {
                            await trans.RollbackAsync();
                            return new JsonResult(new { success = false, message = $"Transfer quantity for '{item.Item ?? "Item"}' ({item.TransferQty}) exceeds available Store Stock ({availableStock})." });
                        }
                    }
                }

                // Get Names for History
                string fromName = "", toName = "";
                using(var cmdInfo = new NpgsqlCommand("SELECT storename FROM tblstore WHERE storeid = @id", con, trans))
                {
                    cmdInfo.Parameters.AddWithValue("@id", FromStoreId.Value);
                    fromName = (string)await cmdInfo.ExecuteScalarAsync() ?? "";
                    
                    cmdInfo.Parameters.Clear();
                    cmdInfo.Parameters.AddWithValue("@id", ToStoreId);
                    toName = (string)await cmdInfo.ExecuteScalarAsync() ?? "";
                }

                // --- DISPATCH LOGIC ---
                string initialStatus = "Transferred";
                const string dispatchCheckSql = @"
                    SELECT ""IsDispatchEnabled"" 
                    FROM public.tbldispatchsetting 
                    WHERE ""CompanyId"" = @CompanyId 
                      AND ""UrlPath"" = '/StoreGoodsTransfer_Store' 
                    LIMIT 1;";
                
                await using (var dCmd = new NpgsqlCommand(dispatchCheckSql, con, trans))
                {
                    dCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var dResult = await dCmd.ExecuteScalarAsync();
                    if (dResult != null && dResult != DBNull.Value)
                    {
                        bool isDispatchEnabled = Convert.ToBoolean(dResult);
                        if (!isDispatchEnabled)
                        {
                            initialStatus = "Dispatched";
                        }
                    }
                }
                // --- END DISPATCH LOGIC ---

                // 1. Insert Header
                var sqlHeader = @"INSERT INTO public.tblstoretransfer 
                                (dc_no, dc_date, from_storeid, to_storeid, from_store_name, to_store_name, ""CompanyId"", ""TenantId"", status, sent_by)
                                VALUES 
                                (@dc, @date, @from, @to, @fromName, @toName, @cid, @tid, @status, @by)
                                RETURNING transfer_id";
                
                int transferId;
                using(var cmdH = new NpgsqlCommand(sqlHeader, con, trans))
                {
                    cmdH.Parameters.AddWithValue("@dc", DCNo);
                    cmdH.Parameters.AddWithValue("@date", DCDate);
                    cmdH.Parameters.AddWithValue("@from", FromStoreId.Value);
                    cmdH.Parameters.AddWithValue("@to", ToStoreId);
                    cmdH.Parameters.AddWithValue("@fromName", fromName);
                    cmdH.Parameters.AddWithValue("@toName", toName);
                    cmdH.Parameters.AddWithValue("@cid", companyId);
                    cmdH.Parameters.AddWithValue("@tid", _tenantAccessor.Current?.Id ?? (object)DBNull.Value);
                    cmdH.Parameters.AddWithValue("@status", initialStatus);
                    cmdH.Parameters.AddWithValue("@by", SentBy ?? "");
                    transferId = (int)await cmdH.ExecuteScalarAsync();
                }

                // 2. Loop Items
                var sqlDetail = @"INSERT INTO public.tbltransstoretransfer 
                                  (transfer_id, dc_no, itemid, categoryid, transfer_qty, unit, ""CompanyId"")
                                  VALUES (@tid, @dc, @iid, @cid, @qty, @unit, @compid)";

                var sqlDeduct = @"UPDATE public.tblstoreqty SET store_qty = store_qty - @qty 
                                  WHERE ""CompanyId"" = @cid AND storeid = @sid AND itemid = @iid";

                foreach(var item in TransferItems)
                {
                    if (item.TransferQty <= 0) continue;

                    // Detail Record
                    using(var cmdD = new NpgsqlCommand(sqlDetail, con, trans))
                    {
                        cmdD.Parameters.AddWithValue("@tid", transferId);
                        cmdD.Parameters.AddWithValue("@dc", DCNo);
                        cmdD.Parameters.AddWithValue("@iid", item.ItemId);
                        cmdD.Parameters.AddWithValue("@cid", item.CategoryId);
                        cmdD.Parameters.AddWithValue("@qty", item.TransferQty);
                        cmdD.Parameters.AddWithValue("@unit", item.Unit);
                        cmdD.Parameters.AddWithValue("@compid", companyId);
                        await cmdD.ExecuteNonQueryAsync();
                    }

                    // Deduct from Source
                    using(var cmdDed = new NpgsqlCommand(sqlDeduct, con, trans))
                    {
                        cmdDed.Parameters.AddWithValue("@qty", item.TransferQty);
                        cmdDed.Parameters.AddWithValue("@cid", companyId);
                        cmdDed.Parameters.AddWithValue("@sid", FromStoreId.Value);
                        cmdDed.Parameters.AddWithValue("@iid", item.ItemId);
                        int affected = await cmdDed.ExecuteNonQueryAsync();
                    }
                    
                    // Destination stock update removed - now handled by StoreGoodsReceivedEntry_Store
                }

                await trans.CommitAsync();
                return new JsonResult(new { success = true, message = "Transfer Successful!" });
            }
            catch(Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Transaction failed");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }
    }
}
