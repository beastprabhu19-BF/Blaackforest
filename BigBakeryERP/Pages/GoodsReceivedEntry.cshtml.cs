using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class ReceivedEntryItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public string Unit { get; set; }
        public decimal OrderedQty { get; set; }
        public decimal SentQty { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal DamageQty { get; set; }
        public decimal MissingQty { get; set; }
    }

    public class GoodsReceivedEntryModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<GoodsReceivedEntryModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty(SupportsGet = true)]
        public string DcNo { get; set; }

        [BindProperty]
        public string Remarks { get; set; }

        [BindProperty]
        public string ReceivedBy { get; set; }

        [BindProperty]
        public List<ReceivedEntryItem> Items { get; set; } = new();

        public GoodsReceivedEntryModel(IConfiguration configuration, ILogger<GoodsReceivedEntryModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Try to get from TempData (Secure)
            if (TempData["SecureDcNo"] != null)
            {
                DcNo = TempData["SecureDcNo"].ToString();
                TempData.Keep("SecureDcNo");
            }

            if (string.IsNullOrEmpty(DcNo))
            {
                return RedirectToPage("/GoodsReceived_Sales");
            }

            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        t.itemid,
                        t.categoryid,
                        c.category,
                        i.itemname,
                        COALESCE(i.uom, 'Nos') as unit,
                        t.order_qty,
                        t.received_qty
                    FROM public.tbltransgoodstransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    WHERE t.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId
                      AND (t.branchcode = (SELECT ""BranchName"" FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId LIMIT 1) 
                           OR t.branchcode = (SELECT ""BranchCode"" FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId LIMIT 1)
                           OR t.branchcode = @TenantId::text
                           OR t.""TenantId"" = @TenantId)";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", DcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Items.Add(new ReceivedEntryItem
                    {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        Unit = reader.GetString(4),
                        OrderedQty = reader.GetDecimal(5),
                        SentQty = reader.GetDecimal(6),
                        ReceivedQty = 0
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading items for Goods Received Entry. DC: {DcNo}", DcNo);
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId == Guid.Empty || tenantId == Guid.Empty)
            {
                return RedirectToPage("/GoodsReceived_Sales");
            }

            // 1. SERVER-SIDE VALIDATION: SUM CHECK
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

            // Fetch Info
            string branchCode = "", requestNo = "";
            const string fetchInfoSql = @"SELECT branchcode, requestno FROM public.tblgoodstransfer WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId";

            await using (var infoCmd = new NpgsqlCommand(fetchInfoSql, con))
            {
                infoCmd.Parameters.AddWithValue("@DcNo", DcNo);
                infoCmd.Parameters.AddWithValue("@CompanyId", companyId);
                using (var reader = await infoCmd.ExecuteReaderAsync())
                {
                    if (await reader.ReadAsync())
                    {
                        branchCode = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        requestNo = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    }
                }
            }

            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                // A. INSERT HEADER
                const string insertHeaderSql = @"
                    INSERT INTO public.tblgoodreceived (
                        requestno, branchcode, branchreqno, dc_no, receivedby, ""TenantId"", ""CompanyId"", recdate
                    ) VALUES (
                        @RequestNo, @BranchCode, @BranchReqNo, @DcNo, @ReceivedBy, @TenantId, @CompanyId, @RecDate
                    );";

                await using (var headCmd = new NpgsqlCommand(insertHeaderSql, con, transaction))
                {
                    headCmd.Parameters.AddWithValue("@RequestNo", requestNo);
                    headCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                    headCmd.Parameters.AddWithValue("@BranchReqNo", requestNo);
                    headCmd.Parameters.AddWithValue("@DcNo", DcNo);
                    headCmd.Parameters.AddWithValue("@ReceivedBy", ReceivedBy ?? string.Empty);
                    headCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    headCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    headCmd.Parameters.AddWithValue("@RecDate", DateTime.Now);
                    await headCmd.ExecuteNonQueryAsync();
                }

                // SQL Helpers
                const string checkStockSql = @"SELECT stockid FROM public.tblstock WHERE itemid = @ItemId AND ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                const string updateStockSql = @"UPDATE public.tblstock SET quantity = CAST( (CAST(COALESCE(quantity, '0') AS NUMERIC) + @Qty) AS VARCHAR) WHERE itemid = @ItemId AND ""TenantId"" = @TenantId";
                const string insertStockSql = @"INSERT INTO public.tblstock (itemid, categoryid, quantity, ""TenantId"", ""CompanyId"") VALUES (@ItemId, (SELECT categoryid FROM public.tblitems WHERE itemid = @ItemId LIMIT 1), CAST(@Qty AS VARCHAR), @TenantId, @CompanyId);";

                // B. LOOP ITEMS
                // *** FIX: Added dc_no to insert list ***
                const string insertTransReceivedSql = @"
                    INSERT INTO public.tbltransgoodreceived (
                        categoryid, itemid, order_qty, received_qty, 
                        branchcode, damage_qty, missing_qty, ""TenantId"", dc_no
                    ) VALUES (
                        (SELECT categoryid FROM public.tblitems WHERE itemid = @ItemId LIMIT 1),
                        @ItemId, @OrderQty, @ReceivedQty, 
                        @BranchCode, @DamageQty, @MissingQty, @TenantId, @DcNo
                    );";

                foreach (var item in Items)
                {
                    // 1. Insert Detail
                    await using (var transCmd = new NpgsqlCommand(insertTransReceivedSql, con, transaction))
                    {
                        transCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        transCmd.Parameters.AddWithValue("@OrderQty", item.OrderedQty);
                        transCmd.Parameters.AddWithValue("@ReceivedQty", item.ReceivedQty);
                        transCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                        transCmd.Parameters.AddWithValue("@DamageQty", item.DamageQty);
                        transCmd.Parameters.AddWithValue("@MissingQty", item.MissingQty);
                        transCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        transCmd.Parameters.AddWithValue("@DcNo", DcNo); // Insert DC No here
                        await transCmd.ExecuteNonQueryAsync();
                    }

                    // 2. Update Stock
                    if (item.ReceivedQty > 0)
                    {
                        bool exists = false;
                        await using (var checkCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                        {
                            checkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            checkCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            var res = await checkCmd.ExecuteScalarAsync();
                            if (res != null) exists = true;
                        }

                        if (exists)
                        {
                            await using (var updateCmd = new NpgsqlCommand(updateStockSql, con, transaction))
                            {
                                updateCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                                updateCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                updateCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                await updateCmd.ExecuteNonQueryAsync();
                            }
                        }
                        else
                        {
                            await using (var insertCmd = new NpgsqlCommand(insertStockSql, con, transaction))
                            {
                                insertCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                                insertCmd.Parameters.AddWithValue("@Qty", item.ReceivedQty);
                                insertCmd.Parameters.AddWithValue("@TenantId", tenantId);
                                insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                                await insertCmd.ExecuteNonQueryAsync();
                            }
                        }
                    }
                }

                // C. UPDATE DC STATUS
                const string updateTransferStatusSql = @"
                    UPDATE public.tblgoodstransfer 
                    SET status = 'Received' 
                    WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId;";

                await using (var statusCmd = new NpgsqlCommand(updateTransferStatusSql, con, transaction))
                {
                    statusCmd.Parameters.AddWithValue("@DcNo", DcNo);
                    statusCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await statusCmd.ExecuteNonQueryAsync();
                }

                // D. UPDATE ORIGINAL REQUEST STATUS
                const string updateReqStatusSql = @"
                    UPDATE public.tblpurchaserequest
                    SET status = 'Received'
                    WHERE requestno = @RequestNo 
                      AND ""CompanyId"" = @CompanyId;";

                await using (var reqStatusCmd = new NpgsqlCommand(updateReqStatusSql, con, transaction))
                {
                    reqStatusCmd.Parameters.AddWithValue("@RequestNo", requestNo);
                    reqStatusCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await reqStatusCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                _logger.LogInformation("Goods Received Entry saved. DC: {DcNo}, Req: {ReqNo} updated to Received.", DcNo, requestNo);

                return RedirectToPage("/GoodsReceived_Sales");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving Goods Received Entry for DC: {DcNo}", DcNo);
                return Page();
            }
        }
    }
}