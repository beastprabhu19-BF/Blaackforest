using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class StoreReceivedEntryItem
    {
        public int TransferId { get; set; }
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string ItemName { get; set; }
        public string Category { get; set; }
        public decimal TransferQty { get; set; }
        public string Unit { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal DamageQty { get; set; }
        public decimal MissingQty { get; set; }
    }

    public class StoreGoodsReceivedEntryStoreModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreGoodsReceivedEntryStoreModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        [BindProperty]
        public string DCNo { get; set; }

        [BindProperty]
        public DateTime DCDate { get; set; }

        [BindProperty]
        public string FromStoreName { get; set; }

        [BindProperty]
        public string SentBy { get; set; }

        [BindProperty]
        public string ReceivedBy { get; set; }

        [BindProperty]
        public List<StoreReceivedEntryItem> Items { get; set; }

        public StoreGoodsReceivedEntryStoreModel(IConfiguration configuration, ILogger<StoreGoodsReceivedEntryStoreModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            Items = new List<StoreReceivedEntryItem>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        
        private async Task<Guid?> GetUserStoreIdAsync(NpgsqlConnection con)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null || tenantId == Guid.Empty) return null;

            const string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
            await using var storeCmd = new NpgsqlCommand(storeSql, con);
            storeCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
            var result = await storeCmd.ExecuteScalarAsync();
            if (result != null && result != DBNull.Value)
            {
                return (Guid)result;
            }
            return null;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreGoodsReceived_Store"))
                return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/StoreGoodsReceived_Store");

            // Retrieve the DC No from TempData (from the Master Page redirect)
            var dcNo = TempData["SecureDcNo"]?.ToString();
            if (string.IsNullOrEmpty(dcNo))
            {
                return RedirectToPage("/StoreGoodsReceived_Store"); // Invalid access, kick back
            }

            DCNo = dcNo;
            await LoadDCDetailsAsync(DCNo);

            if (!Items.Any())
            {
                // DC not found or empty
                return RedirectToPage("/StoreGoodsReceived_Store");
            }

            return Page();
        }

        private async Task LoadDCDetailsAsync(string dcNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Load Header
                const string headerSql = @"
                    SELECT dc_date, from_store_name, sent_by
                    FROM public.tblstoretransfer
                    WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId LIMIT 1";

                await using (var hCmd = new NpgsqlCommand(headerSql, con))
                {
                    hCmd.Parameters.AddWithValue("@DcNo", dcNo);
                    hCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var hReader = await hCmd.ExecuteReaderAsync();
                    if (await hReader.ReadAsync())
                    {
                        DCDate = hReader.GetDateTime(0);
                        FromStoreName = hReader.IsDBNull(1) ? "" : hReader.GetString(1);
                        SentBy = hReader.IsDBNull(2) ? "" : hReader.GetString(2);
                    }
                }

                // 2. Load Details
                const string detailSql = @"
                    SELECT 
                        t.transfer_id,
                        t.itemid,
                        t.categoryid,
                        i.""IngredientName"",
                        c.""IngreCategory"",
                        t.transfer_qty,
                        t.unit
                    FROM public.tbltransstoretransfer t
                    JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                    WHERE t.dc_no = @DcNo AND t.""CompanyId"" = @CompanyId
                    ORDER BY c.""IngreCategory"", i.""IngredientName""";

                await using (var dCmd = new NpgsqlCommand(detailSql, con))
                {
                    dCmd.Parameters.AddWithValue("@DcNo", dcNo);
                    dCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var dReader = await dCmd.ExecuteReaderAsync();
                    while (await dReader.ReadAsync())
                    {
                        var transferQty = dReader.GetDecimal(5);
                        Items.Add(new StoreReceivedEntryItem
                        {
                            TransferId = dReader.GetInt32(0),
                            ItemId = dReader.GetInt32(1),
                            CategoryId = dReader.GetInt32(2),
                            ItemName = dReader.GetString(3),
                            Category = dReader.GetString(4),
                            TransferQty = transferQty,
                            Unit = dReader.IsDBNull(6) ? "Nos" : dReader.GetString(6),
                            ReceivedQty = transferQty, // Default to receiving all
                            DamageQty = 0,
                            MissingQty = 0
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading DC Details for receiving");
            }
        }

        public async Task<JsonResult> OnPostSubmitReceivedAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/StoreGoodsReceived_Store"))
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to receive goods." });

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new { success = false, message = "Company context not found." });

            if (Items == null || !Items.Any())
                return new JsonResult(new { success = false, message = "No items submitted." });

            // Server-side validation
            foreach (var item in Items)
            {
                decimal total = item.ReceivedQty + item.DamageQty + item.MissingQty;
                if (item.TransferQty != total)
                {
                    return new JsonResult(new { success = false, message = $"Error: Item {item.ItemName} mismatch. Sent: {item.TransferQty}, Accounted: {total}" });
                }
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();
                
                var storeId = await GetUserStoreIdAsync(con);

                // 1. Update Header to Received
                const string updateHeaderSql = @"
                    UPDATE public.tblstoretransfer 
                    SET status = 'Received'
                    WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId";

                await using (var hCmd = new NpgsqlCommand(updateHeaderSql, con, transaction))
                {
                    hCmd.Parameters.AddWithValue("@DcNo", DCNo);
                    hCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await hCmd.ExecuteNonQueryAsync();
                }

                // Update detail table (tbltransstoretransfer) columns
                const string updateTransSql = @"
                    UPDATE public.tbltransstoretransfer
                    SET received_qty = @ReceivedQty, damage_qty = @DamageQty, missing_qty = @MissingQty
                    WHERE transfer_id = @TransferId AND itemid = @ItemId AND ""CompanyId"" = @CompanyId";

                // SQL Helpers for Store Stock Update (tblstoreqty) - INCREASE for Destination Store
                const string checkStockSql = @"SELECT store_qty FROM public.tblstoreqty 
                                               WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId 
                                               AND (storeid = @StoreId OR (@StoreId IS NULL AND storeid IS NULL)) LIMIT 1";
                                               
                const string updateStockSql = @"UPDATE public.tblstoreqty 
                                                SET store_qty = store_qty + @Qty 
                                                WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId
                                                AND (storeid = @StoreId OR (@StoreId IS NULL AND storeid IS NULL))";
                                                
                const string insertStockSql = @"INSERT INTO public.tblstoreqty (itemid, categoryid, store_qty, ""CompanyId"", storeid) 
                                                VALUES (@ItemId, @CategoryId, @Qty, @CompanyId, @StoreId)";

                foreach (var item in Items)
                {
                    // 1. Update Detail Row with actual received/damage/missing quantities
                    await using (var updTransCmd = new NpgsqlCommand(updateTransSql, con, transaction))
                    {
                        updTransCmd.Parameters.AddWithValue("@ReceivedQty", item.ReceivedQty);
                        updTransCmd.Parameters.AddWithValue("@DamageQty", item.DamageQty);
                        updTransCmd.Parameters.AddWithValue("@MissingQty", item.MissingQty);
                        updTransCmd.Parameters.AddWithValue("@TransferId", item.TransferId);
                        updTransCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        updTransCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await updTransCmd.ExecuteNonQueryAsync();
                    }

                    // 2. Only process stock update if received qty > 0
                    if (item.ReceivedQty > 0)
                    {
                        bool stockExists = false;
                        await using (var chkCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                        {
                            chkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            chkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            chkCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            var res = await chkCmd.ExecuteScalarAsync();
                            if (res != null) stockExists = true;
                        }

                        if (stockExists)
                        {
                            await using var updCmd = new NpgsqlCommand(updateStockSql, con, transaction);
                            updCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            updCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            updCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            updCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            await updCmd.ExecuteNonQueryAsync();
                        }
                        else
                        {
                            await using var insCmd = new NpgsqlCommand(insertStockSql, con, transaction);
                            insCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            insCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                            insCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            insCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            insCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                            await insCmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, message = "Goods received successfully and stock updated." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error submitting Goods Received for DC {DcNo}", DCNo);
                return new JsonResult(new { success = false, message = "An error occurred while saving. Please try again." });
            }
        }
    }
}
