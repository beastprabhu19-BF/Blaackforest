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
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    public class IcingTransferItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public decimal StockQty { get; set; }
        public decimal RequestedQty { get; set; }
        public decimal TransferQty { get; set; }
        public string Unit { get; set; }
    }

    [Authorize]
    public class IcingAcceptTransferModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IcingAcceptTransferModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty] public string? TransferNo { get; set; }
        [BindProperty] public DateTime TransferDate { get; set; } = DateTime.Today;
        [BindProperty] public string? SentBy { get; set; }
        [BindProperty] public string? RequestNo { get; set; }
        [BindProperty] public int RequestId { get; set; }
        [BindProperty] public List<IcingTransferItem> Items { get; set; } = new();

        public string? IcingName { get; set; }
        public Guid IcingId { get; set; }

        public IcingAcceptTransferModel(IConfiguration configuration, ILogger<IcingAcceptTransferModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (TempData["SecureRequestNo"] != null) RequestNo = TempData["SecureRequestNo"].ToString();
            if (TempData["SecurePId"] != null && int.TryParse(TempData["SecurePId"].ToString(), out int id)) RequestId = id;

            TempData.Keep("SecureRequestNo");
            TempData.Keep("SecurePId");

            if (string.IsNullOrEmpty(RequestNo) || RequestId == 0)
                return RedirectToPage("/StockRequestFromIcing_Production");

            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // 1. Generate DC No
            const string dcSql = @"SELECT COALESCE(MAX(CAST(dc_no AS INTEGER)), 0) + 1 FROM public.tblprodicingtransfer WHERE ""CompanyId"" = @Cid";
            await using (var cmd = new NpgsqlCommand(dcSql, con))
            {
                cmd.Parameters.AddWithValue("@Cid", companyId);
                var res = await cmd.ExecuteScalarAsync();
                TransferNo = res?.ToString() ?? "1";
            }

            // 2. Load Request Header
            const string headerSql = @"
                SELECT r.icingid, i.icingname, r.productionid
                FROM public.tblicingproductionrequest r
                JOIN public.tblicing i ON r.icingid = i.icingid
                WHERE r.requestid = @Rid AND r.""CompanyId"" = @Cid";
            
            Guid productionId = Guid.Empty;

            await using (var cmd = new NpgsqlCommand(headerSql, con))
            {
                cmd.Parameters.AddWithValue("@Rid", RequestId);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    IcingId = reader.GetGuid(0);
                    IcingName = reader.GetString(1);
                    productionId = reader.GetGuid(2);
                }
            }

            // 3. Load Items
            const string itemsSql = @"
                SELECT t.itemid, t.categoryid, c.category, i.itemname, t.order_qty, t.received_qty, t.units, COALESCE(pq.prod_qty, 0)
                FROM public.tbltransicingproductionrequest t
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON t.categoryid = c.categoryid
                LEFT JOIN public.tblproductionqty pq ON t.itemid = pq.itemid AND pq.productionid = @Pid
                WHERE t.requestid = @No AND t.""CompanyId"" = @Cid AND t.icingid = @IcingId";

            await using (var cmd = new NpgsqlCommand(itemsSql, con))
            {
                cmd.Parameters.AddWithValue("@No", RequestNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@Pid", productionId);
                cmd.Parameters.AddWithValue("@IcingId", IcingId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    decimal ordered = reader.GetDecimal(4);
                    decimal received = reader.GetDecimal(5);
                    decimal pending = ordered - received;
                    if (pending <= 0) continue;

                    Items.Add(new IcingTransferItem
                    {
                        ItemId = reader.GetInt32(0),
                        CategoryId = reader.GetInt32(1),
                        Category = reader.GetString(2),
                        ItemName = reader.GetString(3),
                        RequestedQty = pending,
                        Unit = reader.GetString(6),
                        StockQty = reader.GetDecimal(7),
                        TransferQty = pending
                    });
                }
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            // Clear binder errors for manually set/regenerated fields
            ModelState.Remove(nameof(RequestNo));
            ModelState.Remove(nameof(TransferNo));
            ModelState.Remove(nameof(SentBy));

            if (Items == null || !Items.Any(x => x.TransferQty > 0))
            {
                ModelState.AddModelError("", "No items to transfer.");
                return Page();
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Get Production Info
            Guid productionId = Guid.Empty;
            string productionName = "Production";
            const string prodSql = @"
                SELECT b.productionid, p.productionname 
                FROM public.tblbranchmaster b
                LEFT JOIN public.tblproduction p ON b.productionid = p.productionid
                WHERE b.""TenantId"" = @Tid LIMIT 1;";
            await using (var cmd = new NpgsqlCommand(prodSql, con))
            {
                cmd.Parameters.AddWithValue("@Tid", tenantId);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    productionId = reader.IsDBNull(0) ? Guid.Empty : reader.GetGuid(0);
                    productionName = reader.IsDBNull(1) ? "Production" : reader.GetString(1);
                }
            }

            // Get Icing Info
            Guid icingId = Guid.Empty;
            const string icingSql = @"SELECT icingid FROM public.tblicingproductionrequest WHERE requestid = @Rid LIMIT 1;";
            await using (var cmd = new NpgsqlCommand(icingSql, con))
            {
                cmd.Parameters.AddWithValue("@Rid", RequestId);
                var res = await cmd.ExecuteScalarAsync();
                if (res != null) icingId = (Guid)res;
            }

            // --- VALIDATION PHASE: CHECK STOCK AND REQUESTED LIMITS ---
            bool hasValidationError = false;
            foreach (var item in Items)
            {
                if (item.TransferQty > 0)
                {
                    decimal availableStock = 0;
                    const string checkStockSql = @"
                        SELECT COALESCE(prod_qty, 0) 
                        FROM public.tblproductionqty 
                        WHERE itemid = @ItemId 
                          AND productionid = @Pid 
                          AND ""CompanyId"" = @Cid";

                    await using (var stockCheckCmd = new NpgsqlCommand(checkStockSql, con))
                    {
                        stockCheckCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        stockCheckCmd.Parameters.AddWithValue("@Pid", productionId);
                        stockCheckCmd.Parameters.AddWithValue("@Cid", companyId);
                        
                        var res = await stockCheckCmd.ExecuteScalarAsync();
                        availableStock = res != null ? Convert.ToDecimal(res) : 0;
                    }

                    if (item.TransferQty < 0)
                    {
                        ModelState.AddModelError("", $"Transfer quantity for item '{item.ItemName}' cannot be negative.");
                        hasValidationError = true;
                    }

                    if (item.TransferQty > availableStock)
                    {
                        ModelState.AddModelError("", $"Transfer quantity for '{item.ItemName}' ({item.TransferQty}) cannot exceed available Production Stock ({availableStock}).");
                        hasValidationError = true;
                    }

                    if (item.TransferQty > item.RequestedQty)
                    {
                        ModelState.AddModelError("", $"Transfer quantity for '{item.ItemName}' ({item.TransferQty}) cannot exceed Requested Quantity ({item.RequestedQty}).");
                        hasValidationError = true;
                    }
                }
            }

            if (hasValidationError)
            {
                // Repopulate names, categories, and stock so the page renders correctly on return Page()
                foreach (var item in Items)
                {
                    const string getInfoSql = @"
                        SELECT c.category, i.itemname, COALESCE(pq.prod_qty, 0)
                        FROM public.tblitems i
                        JOIN public.tblcategory c ON i.categoryid = c.categoryid
                        LEFT JOIN public.tblproductionqty pq ON i.itemid = pq.itemid AND pq.productionid = @Pid AND pq.""CompanyId"" = @Cid
                        WHERE i.itemid = @ItemId AND i.""CompanyId"" = @Cid";

                    await using (var infoCmd = new NpgsqlCommand(getInfoSql, con))
                    {
                        infoCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        infoCmd.Parameters.AddWithValue("@Pid", productionId);
                        infoCmd.Parameters.AddWithValue("@Cid", companyId);

                        await using var rdr = await infoCmd.ExecuteReaderAsync();
                        if (await rdr.ReadAsync())
                        {
                            item.Category = rdr.GetString(0);
                            item.ItemName = rdr.GetString(1);
                            item.StockQty = rdr.GetDecimal(2);
                        }
                    }
                }

                // Also populate IcingName for the header
                const string getIcingSql = @"SELECT icingname FROM public.tblicing WHERE icingid = @Iid AND companyid = @Cid";
                await using (var cmd = new NpgsqlCommand(getIcingSql, con))
                {
                    cmd.Parameters.AddWithValue("@Iid", icingId);
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    var res = await cmd.ExecuteScalarAsync();
                    IcingName = res?.ToString() ?? "Icing Unit";
                }

                // Re-calculate TransferNo
                const string dcSql = @"SELECT COALESCE(MAX(CAST(dc_no AS INTEGER)), 0) + 1 FROM public.tblprodicingtransfer WHERE ""CompanyId"" = @Cid";
                await using (var cmd = new NpgsqlCommand(dcSql, con))
                {
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    var res = await cmd.ExecuteScalarAsync();
                    TransferNo = res?.ToString() ?? "1";
                }

                TempData.Keep("SecureRequestNo");
                TempData.Keep("SecurePId");

                return Page();
            }

            await using var trans = await con.BeginTransactionAsync();
             try
             {
                 decimal totalQty = Items.Sum(x => x.TransferQty);

                 // --- Check Dispatch Requirement ---
                 string status = "Transferred";
                 bool dispatched = false;
                 const string sqlCheckDispatch = @"SELECT ""IsDispatchEnabled"" FROM tbldispatchsetting WHERE ""CompanyId"" = @Cid AND ""UrlPath"" = @path AND ""IsActive"" = TRUE";
                 using (var cmdCheckD = new NpgsqlCommand(sqlCheckDispatch, con, trans))
                 {
                     cmdCheckD.Parameters.AddWithValue("@Cid", companyId);
                     cmdCheckD.Parameters.AddWithValue("@path", "/StockRequestFromIcing_Production");
                     var isRequired = await cmdCheckD.ExecuteScalarAsync();
                     if (isRequired != null && !(bool)isRequired)
                     {
                         status = "Dispatched";
                         dispatched = true;
                     }
                 }

                 // --- Re-calculate TransferNo inside transaction to prevent duplicates ---
                 string finalTransferNo = TransferNo;
                 const string nextNoSql = @"SELECT COALESCE(MAX(CAST(dc_no AS INTEGER)), 0) + 1 FROM public.tblprodicingtransfer WHERE ""CompanyId"" = @Cid";
                 await using (var cmdNo = new NpgsqlCommand(nextNoSql, con, trans))
                 {
                     cmdNo.Parameters.AddWithValue("@Cid", companyId);
                     var res = await cmdNo.ExecuteScalarAsync();
                     finalTransferNo = res?.ToString() ?? "1";
                 }

                 // 1. Insert Header
                 const string headerSql = @"
                     INSERT INTO public.tblprodicingtransfer (dc_no, dc_date, requestno, totalqty, status, productionname, sentby, ""CompanyId"", icingid, productionid, dispatched)
                     VALUES (@No, @Date, @ReqNo, @Qty, @Status, @PName, @By, @Cid, @Iid, @Pid, @Dispatched)";
                 
                 await using (var cmd = new NpgsqlCommand(headerSql, con, trans))
                 {
                     cmd.Parameters.AddWithValue("@No", finalTransferNo);
                     cmd.Parameters.AddWithValue("@Date", TransferDate);
                     cmd.Parameters.AddWithValue("@ReqNo", RequestNo);
                     cmd.Parameters.AddWithValue("@Qty", totalQty);
                     cmd.Parameters.AddWithValue("@Status", status);
                     cmd.Parameters.AddWithValue("@PName", productionName);
                     cmd.Parameters.AddWithValue("@By", SentBy ?? "");
                     cmd.Parameters.AddWithValue("@Cid", companyId);
                     cmd.Parameters.AddWithValue("@Iid", icingId);
                     cmd.Parameters.AddWithValue("@Pid", productionId);
                     cmd.Parameters.AddWithValue("@Dispatched", dispatched);
                     await cmd.ExecuteNonQueryAsync();
                 }

                 // 2. Insert Details and Update Stock/Request
                 const string detailSql = @"
                     INSERT INTO public.tbltransprodicingtransfer (dc_no, categoryid, itemid, units, order_qty, received_qty, requestno, ""CompanyId"", icingid)
                     VALUES (@No, @Cid, @Iid, @Unit, @OQty, @RQty, @ReqNo, @CompId, @IidVal)";

                const string stockSql = @"UPDATE public.tblproductionqty SET prod_qty = prod_qty - @Qty WHERE itemid = @ItemId AND productionid = @Pid AND ""CompanyId"" = @Cid";
                
                const string updateReqSql = @"UPDATE public.tbltransicingproductionrequest SET received_qty = received_qty + @Qty WHERE requestid = @ReqNo AND itemid = @ItemId AND ""CompanyId"" = @Cid AND icingid = @IcingId";

                foreach (var item in Items.Where(x => x.TransferQty > 0))
                {
                    await using (var cmd = new NpgsqlCommand(detailSql, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@No", finalTransferNo);
                        cmd.Parameters.AddWithValue("@Cid", item.CategoryId);
                        cmd.Parameters.AddWithValue("@Iid", item.ItemId);
                        cmd.Parameters.AddWithValue("@Unit", item.Unit ?? "");
                        cmd.Parameters.AddWithValue("@OQty", item.RequestedQty);
                        cmd.Parameters.AddWithValue("@RQty", item.TransferQty);
                        cmd.Parameters.AddWithValue("@ReqNo", RequestNo);
                        cmd.Parameters.AddWithValue("@CompId", companyId);
                        cmd.Parameters.AddWithValue("@IidVal", icingId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    await using (var cmd = new NpgsqlCommand(stockSql, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Pid", productionId);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    await using (var cmd = new NpgsqlCommand(updateReqSql, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@Qty", item.TransferQty);
                        cmd.Parameters.AddWithValue("@ReqNo", RequestNo);
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@IcingId", icingId);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                // 3. Check if Request is Fully Completed
                const string checkSql = @"
                    SELECT SUM(order_qty), SUM(received_qty)
                    FROM public.tbltransicingproductionrequest
                    WHERE requestid = @ReqNo AND ""CompanyId"" = @Cid AND icingid = @IcingId";
                
                await using (var cmd = new NpgsqlCommand(checkSql, con, trans))
                {
                    cmd.Parameters.AddWithValue("@ReqNo", RequestNo);
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    cmd.Parameters.AddWithValue("@IcingId", icingId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        decimal ord = reader.GetDecimal(0);
                        decimal rec = reader.GetDecimal(1);
                        if (rec >= ord)
                        {
                            await reader.CloseAsync();
                            const string updateHead = @"UPDATE public.tblicingproductionrequest SET status = 'Completed' WHERE requestid = @Rid";
                            await using (var cmdUp = new NpgsqlCommand(updateHead, con, trans))
                            {
                                cmdUp.Parameters.AddWithValue("@Rid", RequestId);
                                await cmdUp.ExecuteNonQueryAsync();
                            }
                        }
                    }
                }

                await trans.CommitAsync();
                return RedirectToPage("/StockRequestFromIcing_Production");
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error saving icing transfer.");
                ModelState.AddModelError("", "Error: " + ex.Message);
                return Page();
            }
        }
    }
}
