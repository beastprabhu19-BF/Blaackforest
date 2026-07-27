using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using BigBakeryERP.Models;
using BigBakeryERP.Api.Services;

namespace BigBakeryERP.Pages
{
    public class ProdToProdTransferItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal Stock { get; set; }
        public string Unit { get; set; }
        public decimal OrderQty { get; set; }
        public decimal TransferQty { get; set; }
    }

    [Authorize]
    public class ProductionToProductionTransferModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionToProductionTransferModel> _logger;
        private readonly IPermissionService _permissionService;
        private readonly ITenantAccessor _tenantAccessor;

        public ProductionToProductionTransferModel(
            IConfiguration configuration,
            ILogger<ProductionToProductionTransferModel> logger,
            IPermissionService permissionService,
            ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            _tenantAccessor = tenantAccessor;
        }

        [BindProperty(SupportsGet = true)]
        public int RequestNo { get; set; }

        [BindProperty]
        public string RequestingPId { get; set; }

        [BindProperty]
        public string RequestingProductionName { get; set; }

        [BindProperty]
        public string AcceptedBy { get; set; }

        public DateTime TransferDate { get; set; }

        [BindProperty]
        public List<ProdToProdTransferItem> TransferItems { get; set; } = new();

        public bool CanAdd { get; set; } = false;

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private async Task<Guid> GetLoggedProductionIdAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (!tenantId.HasValue || tenantId.Value == Guid.Empty)
            {
                var tenantStr = User.FindFirst("TenantId")?.Value;
                if (!Guid.TryParse(tenantStr, out Guid parsedId)) return Guid.Empty;
                tenantId = parsedId;
            }
                
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT productionid FROM public.tblbranchmaster WHERE ""TenantId"" = @Tid LIMIT 1";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Tid", tenantId.Value);
                var result = await cmd.ExecuteScalarAsync();
                if (result != null && result != DBNull.Value) return (Guid)result;
            } catch (Exception ex) { _logger.LogError(ex, "Error fetching productionid"); }
            
            return Guid.Empty; 
        }

        public async Task<IActionResult> OnGetAsync(int requestNo, string pId)
        {
            // Temp bypass for testing
            CanAdd = true; 
            
            RequestNo = requestNo;
            RequestingPId = pId;
            TransferDate = DateTime.Now;

            if (RequestNo <= 0 || string.IsNullOrEmpty(RequestingPId))
                return RedirectToPage("/StockRequestFromProduction_Production");

            await LoadTransferDataAsync();
            return Page();
        }

        private async Task LoadTransferDataAsync()
        {
            var companyId = GetCompanyId();
            var myProdId = await GetLoggedProductionIdAsync();

            if (companyId == Guid.Empty || myProdId == Guid.Empty || !Guid.TryParse(RequestingPId, out Guid reqPid))
                return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Get Target Name
                using (var cmdName = new NpgsqlCommand(@"SELECT productionname FROM public.tblproduction WHERE productionid = @ReqPid", con))
                {
                    cmdName.Parameters.AddWithValue("@ReqPid", reqPid);
                    var result = await cmdName.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value) RequestingProductionName = result.ToString();
                }

                // Get Items and My Stock
                const string sql = @"
                    SELECT 
                        c.category, 
                        i.itemname, 
                        i.itemid, 
                        i.categoryid, 
                        COALESCE(pq.prod_qty, 0) AS stock,
                        COALESCE(u.""UomName"", i.uom, t.units, 'Nos') AS unit,
                        t.order_qty,
                        t.received_qty
                    FROM public.tbltransproductionproductionrequest t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON t.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    LEFT JOIN public.tblproductionqty pq ON i.itemid = pq.itemid AND pq.productionid = @MyPid AND pq.""CompanyId"" = @Cid
                    WHERE t.""CompanyId"" = @Cid AND t.requestid = @ReqNo AND t.fromproductionid = @ReqPid
                    ORDER BY c.category, i.itemname
                ";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@MyPid", myProdId);
                cmd.Parameters.AddWithValue("@ReqNo", RequestNo);
                cmd.Parameters.AddWithValue("@ReqPid", reqPid);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    decimal orderQty = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6);
                    decimal receivedQty = reader.IsDBNull(7) ? 0 : reader.GetDecimal(7);
                    decimal pendingQty = orderQty - receivedQty;
                    if (pendingQty < 0) pendingQty = 0;

                    TransferItems.Add(new ProdToProdTransferItem
                    {
                        Category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        Item = reader.GetString(1),
                        ItemId = reader.GetInt32(2),
                        CategoryId = reader.GetInt32(3),
                        Stock = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4),
                        Unit = reader.IsDBNull(5) ? "Nos" : reader.GetString(5),
                        OrderQty = orderQty,
                        TransferQty = pendingQty // Default to fulfilling the remaining requested amount
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading transfer data.");
            }
        }

        public async Task<IActionResult> OnPostSubmitTransferAsync()
        {
            var companyId = GetCompanyId();
            var myProdId = await GetLoggedProductionIdAsync();

            if (companyId == Guid.Empty || myProdId == Guid.Empty || !Guid.TryParse(RequestingPId, out Guid reqPid))
                return new JsonResult(new { success = false, message = "Invalid session or request parameters." });

            if (TransferItems == null || !TransferItems.Any(x => x.TransferQty > 0))
                return new JsonResult(new { success = false, message = "No valid quantities to transfer." });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var trans = await con.BeginTransactionAsync();

            try
            {
                // 1. Validate Stock
                foreach (var item in TransferItems.Where(x => x.TransferQty > 0))
                {
                    decimal currentStock = 0;
                    using (var cmdStock = new NpgsqlCommand(@"SELECT COALESCE(prod_qty, 0) FROM public.tblproductionqty WHERE itemid = @ItemId AND productionid = @MyPid AND ""CompanyId"" = @Cid", con, trans))
                    {
                        cmdStock.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmdStock.Parameters.AddWithValue("@MyPid", myProdId);
                        cmdStock.Parameters.AddWithValue("@Cid", companyId);
                        var res = await cmdStock.ExecuteScalarAsync();
                        currentStock = res != null && res != DBNull.Value ? Convert.ToDecimal(res) : 0;
                    }

                    if (item.TransferQty > currentStock)
                    {
                        await trans.RollbackAsync();
                        return new JsonResult(new { success = false, message = $"Transfer quantity for '{item.Item}' ({item.TransferQty}) exceeds available stock ({currentStock})." });
                    }
                }

                // 2. Get Next Transfer ID
                int transferId = 1;
                using (var cmdNo = new NpgsqlCommand(@"SELECT COALESCE(MAX(transferid), 0) + 1 FROM public.tblproductionproductiontransfer WHERE ""CompanyId"" = @Cid AND fromproductionid = @MyPid", con, trans))
                {
                    cmdNo.Parameters.AddWithValue("@Cid", companyId);
                    cmdNo.Parameters.AddWithValue("@MyPid", myProdId);
                    var res = await cmdNo.ExecuteScalarAsync();
                    transferId = res != null && res != DBNull.Value ? Convert.ToInt32(res) : 1;
                }

                decimal totalQty = TransferItems.Sum(x => x.TransferQty);

                // 3. Insert Header
                using (var cmdH = new NpgsqlCommand(@"
                    INSERT INTO public.tblproductionproductiontransfer 
                    (transferid, transferdate, requestno, totalqty, status, ""CompanyId"", transferby, transferentrytime, fromproductionid, toproductionid, vehicleno, drivername)
                    VALUES (@TId, @Date, @ReqNo, @TotalQty, 'Transferred', @Cid, @User, @Time, @MyPid, @ToPid, @Vehicle, @Driver)
                ", con, trans))
                {
                    cmdH.Parameters.AddWithValue("@TId", transferId);
                    cmdH.Parameters.AddWithValue("@Date", DateTime.Now.Date);
                    cmdH.Parameters.AddWithValue("@ReqNo", RequestNo);
                    cmdH.Parameters.AddWithValue("@TotalQty", totalQty);
                    cmdH.Parameters.AddWithValue("@Cid", companyId);
                    cmdH.Parameters.AddWithValue("@User", AcceptedBy ?? User.Identity?.Name ?? "Unknown");
                    cmdH.Parameters.AddWithValue("@Time", DateTime.Now);
                    cmdH.Parameters.AddWithValue("@MyPid", myProdId); // We are the sender
                    cmdH.Parameters.AddWithValue("@ToPid", reqPid); // They are the receiver
                    cmdH.Parameters.AddWithValue("@Vehicle", "");
                    cmdH.Parameters.AddWithValue("@Driver", "");
                    await cmdH.ExecuteNonQueryAsync();
                }

                // 4. Insert Details & Deduct Stock
                const string sqlDetail = @"
                    INSERT INTO public.tbltransproductionproductiontransfer (transferid, categoryid, itemid, units, request_qty, transfer_qty, ""CompanyId"", fromproductionid)
                    VALUES (@TId, @CatId, @ItemId, @Units, @ReqQty, @TransQty, @Cid, @MyPid)
                ";
                const string sqlDeduct = @"
                    UPDATE public.tblproductionqty 
                    SET prod_qty = prod_qty - @Qty 
                    WHERE itemid = @ItemId AND productionid = @MyPid AND ""CompanyId"" = @Cid
                ";
                const string sqlUpdateRequestDetail = @"
                    UPDATE public.tbltransproductionproductionrequest 
                    SET received_qty = received_qty + @Qty
                    WHERE requestid = @ReqNo AND itemid = @ItemId AND fromproductionid = @ReqPid AND ""CompanyId"" = @Cid
                ";

                foreach (var item in TransferItems.Where(x => x.TransferQty > 0))
                {
                    using (var cmdD = new NpgsqlCommand(sqlDetail, con, trans))
                    {
                        cmdD.Parameters.AddWithValue("@TId", transferId);
                        cmdD.Parameters.AddWithValue("@CatId", item.CategoryId);
                        cmdD.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmdD.Parameters.AddWithValue("@Units", (object)item.Unit ?? DBNull.Value);
                        cmdD.Parameters.AddWithValue("@ReqQty", item.OrderQty);
                        cmdD.Parameters.AddWithValue("@TransQty", item.TransferQty);
                        cmdD.Parameters.AddWithValue("@Cid", companyId);
                        cmdD.Parameters.AddWithValue("@MyPid", myProdId);
                        await cmdD.ExecuteNonQueryAsync();
                    }

                    using (var cmdDed = new NpgsqlCommand(sqlDeduct, con, trans))
                    {
                        cmdDed.Parameters.AddWithValue("@Qty", item.TransferQty);
                        cmdDed.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmdDed.Parameters.AddWithValue("@MyPid", myProdId);
                        cmdDed.Parameters.AddWithValue("@Cid", companyId);
                        await cmdDed.ExecuteNonQueryAsync();
                    }

                    using (var cmdReqDet = new NpgsqlCommand(sqlUpdateRequestDetail, con, trans))
                    {
                        cmdReqDet.Parameters.AddWithValue("@Qty", item.TransferQty);
                        cmdReqDet.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmdReqDet.Parameters.AddWithValue("@ReqNo", RequestNo);
                        cmdReqDet.Parameters.AddWithValue("@ReqPid", reqPid);
                        cmdReqDet.Parameters.AddWithValue("@Cid", companyId);
                        await cmdReqDet.ExecuteNonQueryAsync();
                    }
                }

                // 5. Update Request Header Status
                using (var cmdReq = new NpgsqlCommand(@"
                    UPDATE public.tblproductionproductionrequest 
                    SET status = 'Completed', isaccepted = 1
                    WHERE requestno = @ReqNo AND fromproductionid = @ReqPid AND ""CompanyId"" = @Cid
                ", con, trans))
                {
                    cmdReq.Parameters.AddWithValue("@ReqNo", RequestNo);
                    cmdReq.Parameters.AddWithValue("@ReqPid", reqPid);
                    cmdReq.Parameters.AddWithValue("@Cid", companyId);
                    await cmdReq.ExecuteNonQueryAsync();
                }

                await trans.CommitAsync();
                return RedirectToPage("/StockRequestFromProduction_Production");
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error submitting transfer");
                ModelState.AddModelError("", "Error submitting transfer: " + ex.Message);
                return Page();
            }
        }
    }
}
