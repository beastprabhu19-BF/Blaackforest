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
    public class ProdToProdReceivedEntryItem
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

    public class ProdToProdGoodsReceivedEntryProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProdToProdGoodsReceivedEntryProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        [BindProperty]
        public string DCNo { get; set; }

        [BindProperty]
        public DateTime DCDate { get; set; }

        [BindProperty]
        public string FromProductionName { get; set; }

        [BindProperty]
        public string SentBy { get; set; }

        [BindProperty]
        public string ReceivedBy { get; set; }

        [BindProperty]
        public List<ProdToProdReceivedEntryItem> Items { get; set; } = new();

        public ProdToProdGoodsReceivedEntryProductionModel(IConfiguration configuration, ILogger<ProdToProdGoodsReceivedEntryProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        private async Task<Guid?> GetUserProductionIdAsync(NpgsqlConnection con)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null || tenantId == Guid.Empty) return null;

            const string sql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
            var result = await cmd.ExecuteScalarAsync();
            if (result != null && result != DBNull.Value)
            {
                return (Guid)result;
            }
            return null;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/ProdToProdGoodsReceived_Production"))
                return RedirectToPage("/AccessDenied");

            CanAdd = true; // Map to correct permission later if needed

            var dcNo = TempData["SecureDcNo"]?.ToString();
            if (string.IsNullOrEmpty(dcNo))
            {
                return RedirectToPage("/ProdToProdGoodsReceived_Production");
            }

            DCNo = dcNo;
            await LoadDCDetailsAsync(DCNo);

            if (!Items.Any())
            {
                return RedirectToPage("/ProdToProdGoodsReceived_Production");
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
                    SELECT dc_date, from_production_name, sent_by
                    FROM (
                        SELECT dc_date, from_production_name, sent_by, dc_no 
                        FROM public.tblproductiontransfer 
                        WHERE ""CompanyId"" = @CompanyId
                        UNION ALL
                        SELECT transferdate as dc_date, COALESCE(p.productionname, 'Unknown') as from_production_name, transferby as sent_by, t.transferid::text as dc_no
                        FROM public.tblproductionproductiontransfer t
                        LEFT JOIN public.tblproduction p ON t.fromproductionid = p.productionid
                        WHERE t.""CompanyId"" = @CompanyId
                    ) as combined
                    WHERE dc_no = @DcNo LIMIT 1";

                await using (var hCmd = new NpgsqlCommand(headerSql, con))
                {
                    hCmd.Parameters.AddWithValue("@DcNo", dcNo);
                    hCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var hReader = await hCmd.ExecuteReaderAsync();
                    if (await hReader.ReadAsync())
                    {
                        DCDate = hReader.GetDateTime(0);
                        FromProductionName = hReader.IsDBNull(1) ? "" : hReader.GetString(1);
                        SentBy = hReader.IsDBNull(2) ? "" : hReader.GetString(2);
                    }
                }

                // 2. Load Details
                const string detailSql = @"
                    SELECT * FROM (
                        SELECT 
                            t.transfer_id,
                            t.itemid,
                            t.categoryid,
                            i.itemname,
                            c.category,
                            t.transfer_qty,
                            COALESCE(u.""UomName"", i.uom, 'Nos') as unit
                        FROM public.tbltransproductiontransfer t
                        JOIN public.tblitems i ON t.itemid = i.itemid
                        LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid
                        LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                        WHERE t.dc_no = @DcNo AND t.""CompanyId"" = @CompanyId
                        
                        UNION ALL
                        
                        SELECT 
                            t.transferid as transfer_id,
                            t.itemid,
                            t.categoryid,
                            i.itemname,
                            c.category,
                            t.transfer_qty,
                            COALESCE(u.""UomName"", i.uom, t.units, 'Nos') as unit
                        FROM public.tbltransproductionproductiontransfer t
                        JOIN public.tblitems i ON t.itemid = i.itemid
                        LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid
                        LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                        WHERE t.transferid::text = @DcNo AND t.""CompanyId"" = @CompanyId
                    ) as combined
                    ORDER BY category, itemname";

                await using (var dCmd = new NpgsqlCommand(detailSql, con))
                {
                    dCmd.Parameters.AddWithValue("@DcNo", dcNo);
                    dCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var dReader = await dCmd.ExecuteReaderAsync();
                    while (await dReader.ReadAsync())
                    {
                        var transferQty = dReader.GetDecimal(5);
                        Items.Add(new ProdToProdReceivedEntryItem
                        {
                            TransferId = dReader.GetInt32(0),
                            ItemId = dReader.GetInt32(1),
                            CategoryId = dReader.GetInt32(2),
                            ItemName = dReader.GetString(3),
                            Category = dReader.IsDBNull(4) ? "" : dReader.GetString(4),
                            TransferQty = transferQty,
                            Unit = dReader.IsDBNull(6) ? "Nos" : dReader.GetString(6),
                            ReceivedQty = transferQty,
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
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return new JsonResult(new { success = false, message = "Company context not found." });

            if (Items == null || !Items.Any())
                return new JsonResult(new { success = false, message = "No items submitted." });

            // Server-side validation
            foreach (var item in Items)
            {
                if (item.ReceivedQty < 0 || item.DamageQty < 0 || item.MissingQty < 0)
                {
                    return new JsonResult(new { success = false, message = $"Error: Quantities cannot be negative for item '{item.ItemName}'." });
                }
                decimal total = item.ReceivedQty + item.DamageQty + item.MissingQty;
                if (item.TransferQty != total)
                {
                    return new JsonResult(new { success = false, message = $"Error: Item '{item.ItemName}' mismatch. Sent: {item.TransferQty}, Accounted: {total}." });
                }
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                var userProductionId = await GetUserProductionIdAsync(con);
                if (!userProductionId.HasValue)
                {
                    return new JsonResult(new { success = false, message = "Production unit not linked to this user." });
                }

                // 1. Update Header to Received
                const string updateHeaderSql = @"
                    UPDATE public.tblproductiontransfer 
                    SET status = 'Received'
                    WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId";

                await using (var hCmd = new NpgsqlCommand(updateHeaderSql, con, transaction))
                {
                    hCmd.Parameters.AddWithValue("@DcNo", DCNo);
                    hCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await hCmd.ExecuteNonQueryAsync();
                }

                if (int.TryParse(DCNo, out int transferId))
                {
                    const string updateHeaderSql2 = @"
                        UPDATE public.tblproductionproductiontransfer 
                        SET status = 'Received'
                        WHERE transferid = @TId AND ""CompanyId"" = @CompanyId";

                    await using (var hCmd2 = new NpgsqlCommand(updateHeaderSql2, con, transaction))
                    {
                        hCmd2.Parameters.AddWithValue("@TId", transferId);
                        hCmd2.Parameters.AddWithValue("@CompanyId", companyId);
                        await hCmd2.ExecuteNonQueryAsync();
                    }
                }

                // SQL Helpers for Production Stock Update (tblproductionqty)
                const string checkStockSql = @"SELECT prod_qty FROM public.tblproductionqty 
                                               WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId 
                                               AND (productionid = @ProductionId OR (@ProductionId IS NULL AND productionid IS NULL)) LIMIT 1";

                const string updateStockSql = @"UPDATE public.tblproductionqty 
                                                SET prod_qty = prod_qty + @Qty 
                                                WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId
                                                AND (productionid = @ProductionId OR (@ProductionId IS NULL AND productionid IS NULL))";

                const string insertStockSql = @"INSERT INTO public.tblproductionqty (itemid, categoryid, prod_qty, ""CompanyId"", productionid) 
                                                VALUES (@ItemId, @CategoryId, @Qty, @CompanyId, @ProductionId)";

                foreach (var item in Items)
                {
                    // Update tbltransproductiontransfer
                    const string updateTrans1 = @"
                        UPDATE public.tbltransproductiontransfer
                        SET received_qty = @ReceivedQty,
                            damage_qty = @DamageQty,
                            missing_qty = @MissingQty
                        WHERE transfer_id = @TransferId AND itemid = @ItemId AND ""CompanyId"" = @Cid";
                    await using (var cmd = new NpgsqlCommand(updateTrans1, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@ReceivedQty", item.ReceivedQty);
                        cmd.Parameters.AddWithValue("@DamageQty", item.DamageQty);
                        cmd.Parameters.AddWithValue("@MissingQty", item.MissingQty);
                        cmd.Parameters.AddWithValue("@TransferId", item.TransferId);
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // Update tbltransproductionproductiontransfer
                    const string updateTrans2 = @"
                        UPDATE public.tbltransproductionproductiontransfer
                        SET received_qty = @ReceivedQty,
                            damage_qty = @DamageQty,
                            missing_qty = @MissingQty
                        WHERE transferid = @TransferId AND itemid = @ItemId AND ""CompanyId"" = @Cid";
                    await using (var cmd = new NpgsqlCommand(updateTrans2, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@ReceivedQty", item.ReceivedQty);
                        cmd.Parameters.AddWithValue("@DamageQty", item.DamageQty);
                        cmd.Parameters.AddWithValue("@MissingQty", item.MissingQty);
                        cmd.Parameters.AddWithValue("@TransferId", item.TransferId);
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    if (item.ReceivedQty > 0)
                    {
                        bool stockExists = false;
                        await using (var chkCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                        {
                            chkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            chkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            chkCmd.Parameters.AddWithValue("@ProductionId", userProductionId.Value);
                            var res = await chkCmd.ExecuteScalarAsync();
                            if (res != null) stockExists = true;
                        }

                        if (stockExists)
                        {
                            await using var updCmd = new NpgsqlCommand(updateStockSql, con, transaction);
                            updCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            updCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            updCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            updCmd.Parameters.AddWithValue("@ProductionId", userProductionId.Value);
                            await updCmd.ExecuteNonQueryAsync();
                        }
                        else
                        {
                            await using var insCmd = new NpgsqlCommand(insertStockSql, con, transaction);
                            insCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            insCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                            insCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                            insCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            insCmd.Parameters.AddWithValue("@ProductionId", userProductionId.Value);
                            await insCmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, redirectUrl = "/ProdToProdGoodsReceived_Production" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error submitting Production to Production Goods Received");
                return new JsonResult(new { success = false, message = "An error occurred while saving." });
            }
        }
    }
}
