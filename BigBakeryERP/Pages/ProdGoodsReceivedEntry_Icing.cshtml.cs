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
    public class IcingGoodsReceivedItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public decimal OrderedQty { get; set; }
        public decimal SentQty { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal DamageQty { get; set; }
        public decimal MissingQty { get; set; }
        public string Unit { get; set; }
    }

    [Authorize]
    public class ProdGoodsReceivedEntry_IcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProdGoodsReceivedEntry_IcingModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty] public string DcNo { get; set; }
        [BindProperty] public string ReceivedBy { get; set; }
        [BindProperty] public List<IcingGoodsReceivedItem> Items { get; set; } = new();

        public ProdGoodsReceivedEntry_IcingModel(IConfiguration configuration, ILogger<ProdGoodsReceivedEntry_IcingModel> logger, ITenantAccessor tenantAccessor)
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

            if (string.IsNullOrEmpty(DcNo)) return RedirectToPage("/ProdGoodsReceived_Icing");

            var companyId = GetCompanyId();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"
                SELECT t.itemid, t.categoryid, c.category, i.itemname, t.order_qty, t.received_qty, t.units
                FROM public.tbltransprodicingtransfer t
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON i.categoryid = c.categoryid
                WHERE t.dc_no = @DcNo AND t.""CompanyId"" = @Cid
                
                UNION ALL
                
                SELECT t.itemid, t.categoryid, c.category, i.itemname, t.transfer_qty as order_qty, t.transfer_qty as received_qty, t.unit as units
                FROM public.tbltransproductiontoicingdirect t
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON i.categoryid = c.categoryid
                WHERE t.dc_no = @DcNo AND t.""CompanyId"" = @Cid";

            await using (var cmd = new NpgsqlCommand(sql, con))
            {
                cmd.Parameters.AddWithValue("@DcNo", DcNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Items.Add(new IcingGoodsReceivedItem
                    {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        OrderedQty = reader.GetDecimal(4),
                        SentQty = reader.GetDecimal(5),
                        ReceivedQty = reader.GetDecimal(5), // Default to sent qty
                        DamageQty = 0,
                        MissingQty = 0,
                        Unit = reader.GetString(6)
                    });
                }
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();

            if (Items == null || !Items.Any()) return Page();

            // Server-side validation
            foreach (var item in Items)
            {
                decimal total = item.ReceivedQty + item.DamageQty + item.MissingQty;
                if (item.SentQty != total)
                {
                    ModelState.AddModelError("", $"Error: Item {item.ItemName} mismatch. Sent: {item.SentQty}, Accounted: {total}");
                    return Page();
                }
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            Guid icingId = Guid.Empty;
            Guid productionId = Guid.Empty;
            const string headInfoSql = @"
                SELECT icingid, productionid FROM public.tblprodicingtransfer WHERE dc_no = @DcNo AND ""CompanyId"" = @Cid
                UNION ALL
                SELECT to_icingid as icingid, from_productionid as productionid FROM public.tblproductiontoicingdirect WHERE dc_no = @DcNo AND ""CompanyId"" = @Cid
                LIMIT 1";
            await using (var cmd = new NpgsqlCommand(headInfoSql, con))
            {
                cmd.Parameters.AddWithValue("@DcNo", DcNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    icingId = reader.GetGuid(0);
                    productionId = reader.GetGuid(1);
                }
            }

            await using var trans = await con.BeginTransactionAsync();
            try
            {
                const string insertHead = @"
                    INSERT INTO public.tblicinggoodsreceived (dc_no, received_date, received_by, ""CompanyId"", icingid, productionid)
                    VALUES (@DcNo, CURRENT_TIMESTAMP, @By, @Cid, @Iid, @Pid)";
                await using (var cmd = new NpgsqlCommand(insertHead, con, trans))
                {
                    cmd.Parameters.AddWithValue("@DcNo", DcNo);
                    cmd.Parameters.AddWithValue("@By", ReceivedBy ?? "");
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    cmd.Parameters.AddWithValue("@Iid", icingId);
                    cmd.Parameters.AddWithValue("@Pid", productionId);
                    await cmd.ExecuteNonQueryAsync();
                }

                foreach (var item in Items)
                {
                    const string insertTrans = @"
                        INSERT INTO public.tbltransicinggoodsreceived (dc_no, categoryid, itemid, received_qty, damage_qty, missing_qty, ""CompanyId"", icingid)
                        VALUES (@DcNo, @CatId, @ItemId, @Qty, @Dmg, @Miss, @Cid, @Iid)";
                    await using (var cmd = new NpgsqlCommand(insertTrans, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@DcNo", DcNo);
                        cmd.Parameters.AddWithValue("@CatId", item.CategoryId);
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                        cmd.Parameters.AddWithValue("@Dmg", item.DamageQty);
                        cmd.Parameters.AddWithValue("@Miss", item.MissingQty);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@Iid", icingId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    const string checkStock = @"SELECT COUNT(1) FROM public.tblicingstock WHERE itemid = @ItemId AND icingid = @Iid AND ""CompanyId"" = @Cid";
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
                        const string updateStock = @"UPDATE public.tblicingstock SET icing_stock = icing_stock + @Qty WHERE itemid = @ItemId AND icingid = @Iid AND ""CompanyId"" = @Cid";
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
                        const string insertStock = @"INSERT INTO public.tblicingstock (icingid, itemid, categoryid, icing_stock, ""CompanyId"") VALUES (@Iid, @ItemId, @CatId, @Qty, @Cid)";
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

                const string updateTransfer = "UPDATE public.tblprodicingtransfer SET status = 'Received' WHERE dc_no = @DcNo AND \"CompanyId\" = @Cid";
                await using (var cmd = new NpgsqlCommand(updateTransfer, con, trans))
                {
                    cmd.Parameters.AddWithValue("@DcNo", DcNo);
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await cmd.ExecuteNonQueryAsync();
                }

                const string updateDirectTransfer = "UPDATE public.tblproductiontoicingdirect SET status = 'Received' WHERE dc_no = @DcNo AND \"CompanyId\" = @Cid";
                await using (var cmd = new NpgsqlCommand(updateDirectTransfer, con, trans))
                {
                    cmd.Parameters.AddWithValue("@DcNo", DcNo);
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await cmd.ExecuteNonQueryAsync();
                }

                await trans.CommitAsync();
                return RedirectToPage("/ProdGoodsReceived_Icing");
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error processing icing goods receipt");
                ModelState.AddModelError("", "Error: " + ex.Message);
                return Page();
            }
        }
    }
}
