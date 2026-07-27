using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class BtoBReceiptItemModel
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public decimal TransferQty { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal DamageQty { get; set; }
        public decimal MissingQty { get; set; }
        public string Unit { get; set; }
    }

    public class BtoBGoodsReceivedEntrySalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BtoBGoodsReceivedEntrySalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty] public string DcNo { get; set; }
        [BindProperty] public string ReceivedBy { get; set; }
        [BindProperty] public List<BtoBReceiptItemModel> Items { get; set; } = new();

        public BtoBGoodsReceivedEntrySalesModel(IConfiguration configuration, ILogger<BtoBGoodsReceivedEntrySalesModel> logger, ITenantAccessor tenantAccessor)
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

            if (string.IsNullOrEmpty(DcNo)) return RedirectToPage("/BtoBGoodsReceived_Sales");

            await LoadItems();
            return Page();
        }

        private async Task LoadItems()
        {
            var companyId = GetCompanyId();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        ts.itemid, ts.categoryid, 
                        COALESCE(c.category, c2.category, 'Unknown') as category, 
                        COALESCE(i.itemname, 'Unknown Item') as itemname, 
                        ts.received_qty, ts.units, ts.order_qty
                    FROM public.tbltransbranchtobranchtransfer ts
                    LEFT JOIN public.tblitems i ON ts.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON ts.categoryid = c.categoryid AND c.""CompanyId"" = ts.""CompanyId""
                    LEFT JOIN public.tblcategory c2 ON i.categoryid = c2.categoryid AND c2.""CompanyId"" = ts.""CompanyId""
                    WHERE ts.dc_no = @DcNo AND ts.""CompanyId"" = @Cid";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", DcNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) {
                    Items.Add(new BtoBReceiptItemModel {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        TransferQty = reader.GetDecimal(4),
                        ReceivedQty = reader.GetDecimal(4),
                        Unit = reader.IsDBNull(5) ? "Nos" : reader.GetString(5)
                    });
                }
            } catch (Exception ex) { _logger.LogError(ex, "Error loading items for entry"); }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return RedirectToPage("/BtoBGoodsReceived_Sales");

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            try {
                string receiptDc = "GR-" + DcNo;
                decimal totalQty = Items.Sum(x => x.ReceivedQty);

                // 1. Insert Header
                const string headSql = @"
                    INSERT INTO public.tblbtobgoodsreceived (
                        ""CompanyId"", ""TenantId"", from_branch, dc_no, received_date, transfer_dc_no, total_qty, received_by
                    ) SELECT @Cid, @Tid, branch, @RDc, @RDate, dc_no, @TQty, @RBy
                    FROM public.tblbranchtobranchtransfer WHERE dc_no = @SDc AND ""CompanyId"" = @Cid LIMIT 1";

                await using (var cmd = new NpgsqlCommand(headSql, con, transaction)) {
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    cmd.Parameters.AddWithValue("@Tid", tenantId);
                    cmd.Parameters.AddWithValue("@RDc", receiptDc);
                    cmd.Parameters.AddWithValue("@RDate", DateTime.Now);
                    cmd.Parameters.AddWithValue("@SDc", DcNo);
                    cmd.Parameters.AddWithValue("@TQty", totalQty);
                    cmd.Parameters.AddWithValue("@RBy", (object)ReceivedBy ?? DBNull.Value);
                    await cmd.ExecuteNonQueryAsync();
                }

                // 2. Insert Details & Update tblstock
                foreach (var item in Items) {
                    const string detSql = @"
                        INSERT INTO public.tbltransbtobgoodsreceived (
                            ""CompanyId"", ""TenantId"", dc_no, categoryid, itemid, received_qty, transfer_qty, damage_qty, missing_qty, unit
                        ) VALUES (@Cid, @Tid, @Dc, @Cat, @Itm, @RQty, @TQty, @Dmg, @Miss, @Unt)";
                    
                    await using (var cmd = new NpgsqlCommand(detSql, con, transaction)) {
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@Tid", tenantId);
                        cmd.Parameters.AddWithValue("@Dc", receiptDc);
                        cmd.Parameters.AddWithValue("@Cat", item.CategoryId);
                        cmd.Parameters.AddWithValue("@Itm", item.ItemId);
                        cmd.Parameters.AddWithValue("@RQty", item.ReceivedQty);
                        cmd.Parameters.AddWithValue("@TQty", item.TransferQty);
                        cmd.Parameters.AddWithValue("@Dmg", item.DamageQty);
                        cmd.Parameters.AddWithValue("@Miss", item.MissingQty);
                        cmd.Parameters.AddWithValue("@Unt", (object)item.Unit ?? DBNull.Value);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // Stock Update Logic (tblstock)
                    const string checkStockSql = @"SELECT stockid FROM public.tblstock WHERE itemid = @Itm AND ""TenantId"" = @Tid AND ""CompanyId"" = @Cid";
                    const string updateStockSql = @"UPDATE public.tblstock SET quantity = CAST( (CAST(COALESCE(quantity, '0') AS NUMERIC) + @Qty) AS VARCHAR) WHERE itemid = @Itm AND ""TenantId"" = @Tid AND ""CompanyId"" = @Cid";
                    const string insertStockSql = @"INSERT INTO public.tblstock (itemid, categoryid, quantity, ""TenantId"", ""CompanyId"") VALUES (@Itm, @Cat, CAST(@Qty AS VARCHAR), @Tid, @Cid)";
                    
                    long? stockId = null;
                    await using (var cmd = new NpgsqlCommand(checkStockSql, con, transaction)) {
                        cmd.Parameters.AddWithValue("@Itm", item.ItemId);
                        cmd.Parameters.AddWithValue("@Tid", tenantId);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        var res = await cmd.ExecuteScalarAsync();
                        if (res != null) stockId = Convert.ToInt64(res);
                    }

                    if (stockId.HasValue) {
                        await using (var cmd = new NpgsqlCommand(updateStockSql, con, transaction)) {
                            cmd.Parameters.AddWithValue("@Itm", item.ItemId);
                            cmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            cmd.Parameters.AddWithValue("@Tid", tenantId);
                            cmd.Parameters.AddWithValue("@Cid", companyId);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    } else {
                        await using (var cmd = new NpgsqlCommand(insertStockSql, con, transaction)) {
                            cmd.Parameters.AddWithValue("@Itm", item.ItemId);
                            cmd.Parameters.AddWithValue("@Cat", item.CategoryId);
                            cmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            cmd.Parameters.AddWithValue("@Tid", tenantId);
                            cmd.Parameters.AddWithValue("@Cid", companyId);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                // 3. Update Transfer Status
                const string statusSql = @"UPDATE public.tblbranchtobranchtransfer SET status = 'Received' WHERE dc_no = @Dc AND ""CompanyId"" = @Cid";
                await using (var cmd = new NpgsqlCommand(statusSql, con, transaction)) {
                    cmd.Parameters.AddWithValue("@Dc", DcNo);
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await cmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                return RedirectToPage("/BtoBGoodsReceived_Sales");
            } catch (Exception ex) {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving BtoB entry");
                return Page();
            }
        }
    }
}
