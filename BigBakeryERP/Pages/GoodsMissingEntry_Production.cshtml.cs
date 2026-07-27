using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class GoodsMissingItem
    {
        public long TransId { get; set; }
        public string BranchCode { get; set; }
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string SentBy { get; set; }
        public string RequestNo { get; set; }
        public string BranchName { get; set; }
        public string ItemName { get; set; }
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public decimal OrderQty { get; set; }
        public decimal AcceptedQty { get; set; }
        public decimal DamageQty { get; set; }
        public decimal MissingQty { get; set; }
        public decimal ProcessedQty { get; set; }
        public decimal RemainingMissingQty => MissingQty - ProcessedQty;
    }

    public class MissingItemReceiveDto
    {
        public long TransId { get; set; }
        public string DcNo { get; set; }
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public decimal MissingQty { get; set; }
        public decimal StockInQty { get; set; }
        public decimal RemainingMissingQty { get; set; }
        public string Reason { get; set; }
        public string AcceptedBy { get; set; }
    }

    public class GoodsMissingEntryProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<GoodsMissingEntryProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<GoodsMissingItem> MissingItems { get; set; } = new();

        public GoodsMissingEntryProductionModel(
            IConfiguration configuration,
            ILogger<GoodsMissingEntryProductionModel> logger,
            ITenantAccessor tenantAccessor,
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var tenant = _tenantAccessor.Current;
            if (tenant != null) return tenant.CompanyId;

            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out var id)) return id;

            return Guid.Empty;
        }

        private Guid GetTenantId()
        {
            var tenant = _tenantAccessor.Current;
            if (tenant != null) return tenant.Id;

            var claim = User.FindFirst("TenantId");
            if (claim != null && Guid.TryParse(claim.Value, out var id)) return id;

            return Guid.Empty;
        }

        private async Task<Guid?> GetUserProductionIdAsync(NpgsqlConnection con, NpgsqlTransaction transaction)
        {
            var tenantId = GetTenantId();
            if (tenantId == Guid.Empty) return null;

            const string sql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
            await using var cmd = new NpgsqlCommand(sql, con, transaction);
            cmd.Parameters.AddWithValue("@TenantId", tenantId);
            var result = await cmd.ExecuteScalarAsync();
            if (result != null && result != DBNull.Value)
            {
                return (Guid)result;
            }
            return null;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/GoodsMissingEntry_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadMissingItemsAsync();
            return Page();
        }

        private async Task LoadMissingItemsAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            MissingItems.Clear();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        tr.id AS trans_id,
                        tr.branchcode,
                        tr.dc_no,
                        gr.recdate AS dc_date,
                        gt.sentby,
                        gr.branchreqno,
                        tr.branchcode AS branch_name,
                        i.itemname,
                        i.itemid,
                        i.categoryid,
                        CAST(COALESCE(tr.order_qty, '0') AS NUMERIC) AS order_qty,
                        CAST(COALESCE(tr.received_qty, '0') AS NUMERIC) AS accepted_qty,
                        CAST(COALESCE(tr.damage_qty, '0') AS NUMERIC) AS damage_qty,
                        CAST(COALESCE(tr.missing_qty, '0') AS NUMERIC) AS missing_qty,
                        COALESCE((
                            SELECT SUM(tm.stock_in_qty + tm.remaining_missing_qty)
                            FROM public.tbltransgoodsmissingreceived tm
                            JOIN public.tblgoodsmissingreceived m ON tm.recid = m.recid
                            WHERE tm.dc_no = tr.dc_no AND tm.itemid = tr.itemid
                        ), 0) AS processed_qty
                    FROM public.tbltransgoodreceived tr
                    JOIN public.tblgoodreceived gr ON tr.dc_no = gr.dc_no AND tr.""TenantId"" = gr.""TenantId""
                    LEFT JOIN public.tblgoodstransfer gt ON tr.dc_no = gt.dc_no AND gr.""CompanyId"" = gt.""CompanyId""
                    JOIN public.tblitems i ON tr.itemid = i.itemid
                    WHERE gr.""CompanyId"" = @CompanyId
                      AND CAST(COALESCE(tr.missing_qty, '0') AS NUMERIC) > 0
                      AND CAST(COALESCE(tr.missing_qty, '0') AS NUMERIC) > COALESCE((
                            SELECT SUM(tm.stock_in_qty + tm.remaining_missing_qty)
                            FROM public.tbltransgoodsmissingreceived tm
                            JOIN public.tblgoodsmissingreceived m ON tm.recid = m.recid
                            WHERE tm.dc_no = tr.dc_no AND tm.itemid = tr.itemid
                        ), 0)
                    ORDER BY gr.recdate DESC;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    MissingItems.Add(new GoodsMissingItem
                    {
                        TransId = Convert.ToInt64(reader["trans_id"]),
                        BranchCode = reader["branchcode"].ToString(),
                        DcNo = reader["dc_no"].ToString(),
                        DcDate = Convert.ToDateTime(reader["dc_date"]),
                        SentBy = reader["sentby"].ToString(),
                        RequestNo = reader["branchreqno"].ToString(),
                        BranchName = reader["branch_name"].ToString(),
                        ItemName = reader["itemname"].ToString(),
                        ItemId = Convert.ToInt32(reader["itemid"]),
                        CategoryId = Convert.ToInt32(reader["categoryid"]),
                        OrderQty = Convert.ToDecimal(reader["order_qty"]),
                        AcceptedQty = Convert.ToDecimal(reader["accepted_qty"]),
                        DamageQty = Convert.ToDecimal(reader["damage_qty"]),
                        MissingQty = Convert.ToDecimal(reader["missing_qty"]),
                        ProcessedQty = Convert.ToDecimal(reader["processed_qty"])
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading missing items list.");
            }
        }

        public async Task<JsonResult> OnPostReceiveStockAsync([FromBody] List<MissingItemReceiveDto> items)
        {
            if (!await _permissionService.CanAddAsync(User, "/GoodsMissingEntry_Production"))
            {
                return new JsonResult(new { success = false, message = "Access denied." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session expired. Please log in again." });
            }

            if (items == null || !items.Any())
            {
                var errors = new List<string>();
                if (!ModelState.IsValid)
                {
                    foreach (var state in ModelState)
                    {
                        foreach (var error in state.Value.Errors)
                        {
                            errors.Add($"{state.Key}: {error.ErrorMessage} {error.Exception?.Message}");
                        }
                    }
                }
                var errStr = string.Join("; ", errors);
                _logger.LogWarning("OnPostReceiveStockAsync items list is null or empty. ModelState errors: {Errors}", errStr);
                return new JsonResult(new { success = false, message = "No records submitted. " + errStr });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                var productionId = await GetUserProductionIdAsync(con, transaction);
                if (productionId == null)
                {
                    return new JsonResult(new { success = false, message = "User is not mapped to any Production Branch." });
                }

                // 1. Generate Receipt Number
                const string recNoSql = @"
                    SELECT COALESCE(MAX(CAST(SUBSTRING(recno FROM 5) AS INTEGER)), 0) + 1 
                    FROM public.tblgoodsmissingreceived 
                    WHERE ""CompanyId"" = @CompanyId;";

                int nextNo = 1;
                await using (var recCmd = new NpgsqlCommand(recNoSql, con, transaction))
                {
                    recCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var res = await recCmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value)
                    {
                        nextNo = Convert.ToInt32(res);
                    }
                }
                string recNo = $"GMR-{nextNo}";

                // 2. Insert Header
                const string headerSql = @"
                    INSERT INTO public.tblgoodsmissingreceived (recno, recdate, remarks, receivedby, ""CompanyId"")
                    VALUES (@RecNo, NOW(), @Remarks, @ReceivedBy, @CompanyId)
                    RETURNING recid;";

                int recid;
                string firstRemarks = items.FirstOrDefault()?.Reason ?? "Received Missing Goods";
                string firstReceivedBy = items.FirstOrDefault()?.AcceptedBy ?? "";

                await using (var headCmd = new NpgsqlCommand(headerSql, con, transaction))
                {
                    headCmd.Parameters.AddWithValue("@RecNo", recNo);
                    headCmd.Parameters.AddWithValue("@Remarks", firstRemarks);
                    headCmd.Parameters.AddWithValue("@ReceivedBy", firstReceivedBy);
                    headCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    recid = Convert.ToInt32(await headCmd.ExecuteScalarAsync());
                }

                // 3. Insert Details & Update Stock
                const string detailSql = @"
                    INSERT INTO public.tbltransgoodsmissingreceived (
                        recid, dc_no, categoryid, itemid, missing_qty, stock_in_qty, remaining_missing_qty, reason, acceptedby, ""CompanyId""
                    ) VALUES (
                        @RecId, @DcNo, @CategoryId, @ItemId, @MissingQty, @StockInQty, @RemainingMissingQty, @Reason, @AcceptedBy, @CompanyId
                    );";

                const string checkStockSql = @"
                    SELECT prod_qty FROM public.tblproductionqty 
                    WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId 
                      AND (productionid = @ProductionId OR (@ProductionId IS NULL AND productionid IS NULL)) 
                    LIMIT 1;";

                const string updateStockSql = @"
                    UPDATE public.tblproductionqty 
                    SET prod_qty = prod_qty + @Qty 
                    WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId
                      AND (productionid = @ProductionId OR (@ProductionId IS NULL AND productionid IS NULL));";

                const string insertStockSql = @"
                    INSERT INTO public.tblproductionqty (itemid, categoryid, prod_qty, ""CompanyId"", productionid) 
                    VALUES (@ItemId, @CategoryId, @Qty, @CompanyId, @ProductionId);";

                foreach (var item in items)
                {
                    // Insert transaction detail
                    await using (var detCmd = new NpgsqlCommand(detailSql, con, transaction))
                    {
                        detCmd.Parameters.AddWithValue("@RecId", recid);
                        detCmd.Parameters.AddWithValue("@DcNo", item.DcNo);
                        detCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                        detCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        detCmd.Parameters.AddWithValue("@MissingQty", item.MissingQty);
                        detCmd.Parameters.AddWithValue("@StockInQty", item.StockInQty);
                        detCmd.Parameters.AddWithValue("@RemainingMissingQty", item.RemainingMissingQty);
                        detCmd.Parameters.AddWithValue("@Reason", item.Reason ?? string.Empty);
                        detCmd.Parameters.AddWithValue("@AcceptedBy", item.AcceptedBy ?? string.Empty);
                        detCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        await detCmd.ExecuteNonQueryAsync();
                    }

                    // Stock In logic: add to tblproductionqty
                    if (item.StockInQty > 0)
                    {
                        bool stockExists = false;
                        await using (var chkCmd = new NpgsqlCommand(checkStockSql, con, transaction))
                        {
                            chkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            chkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            chkCmd.Parameters.AddWithValue("@ProductionId", productionId.Value);
                            var res = await chkCmd.ExecuteScalarAsync();
                            if (res != null) stockExists = true;
                        }

                        if (stockExists)
                        {
                            await using var updCmd = new NpgsqlCommand(updateStockSql, con, transaction);
                            updCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            updCmd.Parameters.AddWithValue("@Qty", item.StockInQty);
                            updCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            updCmd.Parameters.AddWithValue("@ProductionId", productionId.Value);
                            await updCmd.ExecuteNonQueryAsync();
                        }
                        else
                        {
                            await using var insCmd = new NpgsqlCommand(insertStockSql, con, transaction);
                            insCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            insCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                            insCmd.Parameters.AddWithValue("@Qty", item.StockInQty);
                            insCmd.Parameters.AddWithValue("@CompanyId", companyId);
                            insCmd.Parameters.AddWithValue("@ProductionId", productionId.Value);
                            await insCmd.ExecuteNonQueryAsync();
                        }
                    }
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, message = $"Stock received successfully. Receipt: {recNo}" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing missing goods receive entry.");
                return new JsonResult(new { success = false, message = "An error occurred while saving: " + ex.Message });
            }
        }
    }
}
