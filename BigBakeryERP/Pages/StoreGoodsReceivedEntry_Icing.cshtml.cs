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
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    public class IcingStoreGoodsReceivedItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public decimal SentQty { get; set; }
        public decimal ReceivedQty { get; set; }
        public string Unit { get; set; }
    }

    [Authorize]
    public class StoreGoodsReceivedEntry_IcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreGoodsReceivedEntry_IcingModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty] public string DcNo { get; set; }
        [BindProperty] public string ReceivedBy { get; set; }
        [BindProperty] public List<IcingStoreGoodsReceivedItem> Items { get; set; } = new();

        public StoreGoodsReceivedEntry_IcingModel(IConfiguration configuration, ILogger<StoreGoodsReceivedEntry_IcingModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (TempData["SecureDcNo"] != null) DcNo = TempData["SecureDcNo"].ToString();
            TempData.Keep("SecureDcNo");

            if (string.IsNullOrEmpty(DcNo)) return RedirectToPage("/StoreGoodsReceived_Icing");

            var companyId = GetCompanyId();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"
                SELECT t.itemid, t.categoryid, c.""IngreCategory"" as category, i.""IngredientName"" as itemname, t.transfer_qty, t.unit
                FROM public.tbltransstoretoicingtransfer t
                JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                WHERE t.dc_no = @DcNo AND t.""CompanyId"" = @Cid";

            await using (var cmd = new NpgsqlCommand(sql, con))
            {
                cmd.Parameters.AddWithValue("@DcNo", DcNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Items.Add(new IcingStoreGoodsReceivedItem
                    {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        SentQty = reader.GetDecimal(4),
                        ReceivedQty = reader.GetDecimal(4), // Default to sent qty
                        Unit = reader.IsDBNull(5) ? "" : reader.GetString(5)
                    });
                }
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();

            if (Items == null || !Items.Any()) return Page();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            Guid icingId = Guid.Empty;
            Guid storeId = Guid.Empty;
            const string headInfoSql = "SELECT icingid, storeid FROM public.tblstoretoicingtransfer WHERE dc_no = @DcNo AND \"CompanyId\" = @Cid LIMIT 1";
            await using (var cmd = new NpgsqlCommand(headInfoSql, con))
            {
                cmd.Parameters.AddWithValue("@DcNo", DcNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    if(!reader.IsDBNull(0)) icingId = reader.GetGuid(0);
                    if(!reader.IsDBNull(1)) storeId = reader.GetGuid(1);
                }
            }

            await using var trans = await con.BeginTransactionAsync();
            try
            {
                const string insertHead = @"
                    INSERT INTO public.tblicingstoregoodsreceived (dc_no, received_date, received_by, ""CompanyId"", icingid, storeid)
                    VALUES (@DcNo, CURRENT_TIMESTAMP, @By, @Cid, @Iid, @Sid)";
                await using (var cmd = new NpgsqlCommand(insertHead, con, trans))
                {
                    cmd.Parameters.AddWithValue("@DcNo", DcNo);
                    cmd.Parameters.AddWithValue("@By", ReceivedBy ?? "");
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    cmd.Parameters.AddWithValue("@Iid", icingId);
                    cmd.Parameters.AddWithValue("@Sid", storeId);
                    await cmd.ExecuteNonQueryAsync();
                }

                foreach (var item in Items)
                {
                    const string insertTrans = @"
                        INSERT INTO public.tbltransicingstoregoodsreceived (dc_no, categoryid, itemid, received_qty, ""CompanyId"", icingid)
                        VALUES (@DcNo, @CatId, @ItemId, @Qty, @Cid, @Iid)";
                    await using (var cmd = new NpgsqlCommand(insertTrans, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@DcNo", DcNo);
                        cmd.Parameters.AddWithValue("@CatId", item.CategoryId);
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@Iid", icingId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // Update Icing Store Stock
                    const string checkStock = @"SELECT COUNT(1) FROM public.tblicingstorestock WHERE itemid = @ItemId AND icingid = @Iid AND ""CompanyId"" = @Cid";
                    bool exists = false;
                    await using (var cmd = new NpgsqlCommand(checkStock, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Iid", icingId);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        exists = (long)await cmd.ExecuteScalarAsync() > 0;
                    }

                    if (exists)
                    {
                        const string updateStock = @"UPDATE public.tblicingstorestock SET store_stock = store_stock + @Qty WHERE itemid = @ItemId AND icingid = @Iid AND ""CompanyId"" = @Cid";
                        await using (var cmd = new NpgsqlCommand(updateStock, con, trans))
                        {
                            cmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            cmd.Parameters.AddWithValue("@Iid", icingId);
                            cmd.Parameters.AddWithValue("@Cid", companyId);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                    else
                    {
                        const string insertStock = @"INSERT INTO public.tblicingstorestock (icingid, itemid, categoryid, store_stock, ""CompanyId"") VALUES (@Iid, @ItemId, @CatId, @Qty, @Cid)";
                        await using (var cmd = new NpgsqlCommand(insertStock, con, trans))
                        {
                            cmd.Parameters.AddWithValue("@Iid", icingId);
                            cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            cmd.Parameters.AddWithValue("@CatId", item.CategoryId);
                            cmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            cmd.Parameters.AddWithValue("@Cid", companyId);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                const string updateTransfer = "UPDATE public.tblstoretoicingtransfer SET status = 'Received' WHERE dc_no = @DcNo AND \"CompanyId\" = @Cid";
                await using (var cmd = new NpgsqlCommand(updateTransfer, con, trans))
                {
                    cmd.Parameters.AddWithValue("@DcNo", DcNo);
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await cmd.ExecuteNonQueryAsync();
                }

                await trans.CommitAsync();
                return RedirectToPage("/StoreGoodsReceived_Icing");
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error processing icing store goods receipt");
                ModelState.AddModelError("", "Error: " + ex.Message);
                return Page();
            }
        }
    }
}
