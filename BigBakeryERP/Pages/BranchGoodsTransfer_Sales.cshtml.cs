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

namespace BigBakeryERP.Pages
{
    public class BranchTransferItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal Stock { get; set; }
        public string Unit { get; set; }
        public decimal TransferQty { get; set; }
    }

    public class BranchGoodsTransferSalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BranchGoodsTransferSalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> FromBranchList { get; set; }
        public List<SelectListItem> ToBranchList { get; set; }

        [BindProperty]
        public Guid? FromTenantId { get; set; }

        [BindProperty]
        public Guid ToTenantId { get; set; }

        [BindProperty]
        public string DCNo { get; set; }

        [BindProperty]
        public DateTime DCDate { get; set; } = DateTime.Now;

        [BindProperty]
        public string SentBy { get; set; }
        
        [BindProperty]
        public List<BranchTransferItem> TransferItems { get; set; }

        public BranchGoodsTransferSalesModel(IConfiguration configuration, ILogger<BranchGoodsTransferSalesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/BranchGoodsTransfer_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await Task.WhenAll(
                LoadCategoriesAsync(),
                LoadBranchListsAsync(),
                LoadNextDCNoAsync()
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
                const string sql = @"SELECT categoryid, category FROM public.tblcategory 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY category;";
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

        private async Task LoadBranchListsAsync()
        {
            FromBranchList = new List<SelectListItem>();
            ToBranchList = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- Select Destination --" } };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName"";";
                
                var allBranches = new List<dynamic>();
                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        allBranches.Add(new
                        {
                            Id = reader.GetGuid(0),
                            Name = reader.GetString(1)
                        });
                    }
                }

                // Populate To List
                foreach(var b in allBranches)
                {
                     ToBranchList.Add(new SelectListItem { Value = b.Id.ToString(), Text = b.Name });
                }

                // Populate From List logic
                if (IsAdmin)
                {
                    FromBranchList.Add(new SelectListItem { Value = "", Text = "-- Select Source --" });
                    foreach(var b in allBranches)
                    {
                         FromBranchList.Add(new SelectListItem { Value = b.Id.ToString(), Text = b.Name });
                    }
                }
                else
                {
                    // Non-admin: Lock to their TenantId (Branch)
                    var userTenantId = _tenantAccessor.Current?.Id;
                    if(userTenantId.HasValue)
                    {
                        var br = allBranches.FirstOrDefault(b => b.Id == userTenantId.Value);
                        if(br != null)
                        {
                             FromBranchList.Add(new SelectListItem { Value = br.Id.ToString(), Text = br.Name, Selected = true });
                             FromTenantId = br.Id;
                        }
                    }
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading branch lists."); }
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
                    FROM public.tblbranchtobranchtransfer
                    WHERE ""CompanyId"" = @CompanyId;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await cmd.ExecuteScalarAsync();
                int nextNo = result != null && result != DBNull.Value ? Convert.ToInt32(result) : 1;
                DCNo = $"DC-{nextNo}";
            }
            catch (Exception ex) { 
                _logger.LogError(ex, "Error loading next DC."); 
                DCNo = "DC-"; 
            }
        }

        public async Task<JsonResult> OnGetItemsAsync(Guid fromTenantId, int categoryId)
        {
             var items = new List<BranchTransferItem>();
             var companyId = GetCompanyId();
             if(companyId == Guid.Empty || fromTenantId == Guid.Empty) return new JsonResult(items);

             try
             {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Query tblstock + tblitems. Note: Branch inventory is in tblstock, keyed by TenantId.
                // Fix: explicit casting to handle potential varchar quantity or int uom
                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        c.category AS category, 
                        i.itemname AS itemname, 
                        i.itemid AS itemid, 
                        i.categoryid AS categoryid, 
                        COALESCE(NULLIF(s.quantity::text, '')::numeric, 0) AS stock,
                        COALESCE(i.uom::text, 'Nos') AS unit
                    FROM public.tblstock s
                    JOIN public.tblitems i ON s.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    WHERE s.""TenantId"" = @TenantId");

                if (categoryId > 0) sqlBuilder.Append(@" AND i.categoryid = @CatId");

                sqlBuilder.Append(@" ORDER BY c.category, i.itemname");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@TenantId", fromTenantId); // TenantId identifies the branch
                if (categoryId > 0) cmd.Parameters.AddWithValue("@CatId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                 while (await reader.ReadAsync())
                {
                    // Handle numeric type mismatches safely
                    decimal stockVal = 0;
                    if(!reader.IsDBNull(4))
                    {
                        var val = reader.GetValue(4);
                        if(val is decimal d) stockVal = d;
                        else if (val is int n) stockVal = n;
                        else if (val is double db) stockVal = (decimal)db;
                        else decimal.TryParse(val.ToString(), out stockVal);
                    }

                    items.Add(new BranchTransferItem
                    {
                        CategoryId = reader.GetInt32(3),
                        ItemId = reader.GetInt32(2),
                        Category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        Item = reader.GetString(1),
                        Stock = stockVal,
                        Unit = reader.IsDBNull(5) ? "Nos" : reader.GetString(5)
                    });
                }
             }
             catch(Exception ex) { _logger.LogError(ex, "Error fetching items for branch."); }
             return new JsonResult(items);
        }

        public async Task<IActionResult> OnPostSubmitTransferAsync()
        {
            if (TransferItems == null || !TransferItems.Any()) return new JsonResult(new { success = false, message = "No items to transfer." });
            if (FromTenantId == null || FromTenantId == Guid.Empty) return new JsonResult(new { success = false, message = "Source Branch invalid." });
            if (ToTenantId == Guid.Empty) return new JsonResult(new { success = false, message = "Select Destination Branch." });
            if (FromTenantId == ToTenantId) return new JsonResult(new { success = false, message = "Source and Destination cannot be same." });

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
                        decimal stock = 0;
                        const string getStockSql = @"
                            SELECT COALESCE(NULLIF(quantity::text, '')::numeric, 0) 
                            FROM public.tblstock 
                            WHERE itemid = @ItemId AND ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                        
                        using (var cmdStock = new NpgsqlCommand(getStockSql, con, trans))
                        {
                            cmdStock.Parameters.AddWithValue("@ItemId", item.ItemId);
                            cmdStock.Parameters.AddWithValue("@TenantId", FromTenantId.Value);
                            cmdStock.Parameters.AddWithValue("@CompanyId", companyId);
                            var res = await cmdStock.ExecuteScalarAsync();
                            stock = res != null ? Convert.ToDecimal(res) : 0;
                        }

                        if (item.TransferQty > stock)
                        {
                            await trans.RollbackAsync();
                            return new JsonResult(new { success = false, message = $"Transfer quantity for '{item.Item}' ({item.TransferQty}) exceeds available Branch Stock ({stock})." });
                        }
                    }
                }

                // Get Names and Branch Code of the Target branch for History
                string fromName = "", toName = "";
                string branchCode = "";
                using(var cmdInfo = new NpgsqlCommand("SELECT \"BranchName\", \"BranchCode\" FROM tblbranchmaster WHERE \"TenantId\" = @id", con, trans))
                {
                    cmdInfo.Parameters.AddWithValue("@id", FromTenantId.Value);
                    using (var reader = await cmdInfo.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            fromName = reader.GetString(0);
                        }
                    }
                    
                    cmdInfo.Parameters.Clear();
                    cmdInfo.Parameters.AddWithValue("@id", ToTenantId);
                    using (var reader = await cmdInfo.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            toName = reader.GetString(0);
                            branchCode = reader.IsDBNull(1) ? "" : reader.GetString(1);
                        }
                    }
                }

                // --- Check Dispatch Requirement ---
                string status = "Transferred";
                bool dispatchedVal = false;
                const string sqlCheckDispatch = @"SELECT ""IsDispatchEnabled"" FROM tbldispatchsetting WHERE ""CompanyId"" = @cid AND ""UrlPath"" = @path AND ""IsActive"" = TRUE";
                using (var cmdCheckD = new NpgsqlCommand(sqlCheckDispatch, con, trans))
                {
                    cmdCheckD.Parameters.AddWithValue("@cid", companyId);
                    cmdCheckD.Parameters.AddWithValue("@path", "/BranchGoodsTransfer_Sales");
                    var isRequired = await cmdCheckD.ExecuteScalarAsync();
                    if (isRequired != null && !(bool)isRequired)
                    {
                        status = "Dispatched";
                        dispatchedVal = true;
                    }
                }

                // --- Re-calculate DCNo inside transaction to prevent duplicates ---
                string finalDCNo = DCNo;
                const string nextNoSql = @"
                    SELECT COALESCE(MAX(CAST(SUBSTRING(dc_no FROM '[0-9]+$') AS INTEGER)), 0) + 1 
                    FROM public.tblbranchtobranchtransfer
                    WHERE ""CompanyId"" = @CompanyId;";
                using (var cmdNo = new NpgsqlCommand(nextNoSql, con, trans))
                {
                    cmdNo.Parameters.AddWithValue("@CompanyId", companyId);
                    var res = await cmdNo.ExecuteScalarAsync();
                    int nextNo = res != null && res != DBNull.Value ? Convert.ToInt32(res) : 1;
                    finalDCNo = $"DC-{nextNo}";
                }

                decimal totalQty = TransferItems.Sum(x => x.TransferQty);

                // 1. Insert Header into tblbranchtobranchtransfer
                var sqlHeader = @"INSERT INTO public.tblbranchtobranchtransfer 
                                (""CompanyId"", ""TenantId"", branch, dc_no, dc_date, requestno, totalqty, 
                                status, productionname, sentby, branchcode, dispatched, transferby, target_tenantid)
                                VALUES 
                                (@Cid, @Tid, @Branch, @DcNo, @DcDate, @ReqNo, @TotalQty, 
                                @Status, 'Sales', @SentBy, @BranchCode, @Dispatched, 'S', @TargetTid)
                                RETURNING transferid";
                
                int transferId;
                using(var cmdH = new NpgsqlCommand(sqlHeader, con, trans))
                {
                    cmdH.Parameters.AddWithValue("@Cid", companyId);
                    cmdH.Parameters.AddWithValue("@Tid", FromTenantId.Value);
                    cmdH.Parameters.AddWithValue("@Branch", toName);
                    cmdH.Parameters.AddWithValue("@DcNo", finalDCNo);
                    cmdH.Parameters.AddWithValue("@DcDate", DCDate);
                    cmdH.Parameters.AddWithValue("@ReqNo", "Direct");
                    cmdH.Parameters.AddWithValue("@TotalQty", totalQty);
                    cmdH.Parameters.AddWithValue("@Status", status);
                    cmdH.Parameters.AddWithValue("@SentBy", SentBy ?? "");
                    cmdH.Parameters.AddWithValue("@BranchCode", branchCode);
                    cmdH.Parameters.AddWithValue("@Dispatched", dispatchedVal);
                    cmdH.Parameters.AddWithValue("@TargetTid", ToTenantId);
                    transferId = Convert.ToInt32(await cmdH.ExecuteScalarAsync());
                }

                // 2. Loop Items AND Update Source Stock (tblstock)
                const string sqlDetail = @"
                    INSERT INTO public.tbltransbranchtobranchtransfer (
                        ""CompanyId"", ""TenantId"", dc_no, categoryid, itemid, units, 
                        order_qty, received_qty, requestno, branchcode
                    ) VALUES (@Cid, @Tid, @DcNo, @CatId, @ItemId, @Units, @OrdQty, @RecvQty, @ReqNo, @BCode)";

                // Deduct from Source (TenantId = FromTenantId)
                var sqlDeduct = @"UPDATE public.tblstock 
                                  SET quantity = (COALESCE(NULLIF(quantity::text, ''), '0')::numeric - @qty)::text
                                  WHERE ""TenantId"" = @tid AND itemid = @iid"; 

                foreach(var item in TransferItems)
                {
                    if (item.TransferQty <= 0) continue;

                    // Detail Record
                    using(var cmdD = new NpgsqlCommand(sqlDetail, con, trans))
                    {
                        cmdD.Parameters.AddWithValue("@Cid", companyId);
                        cmdD.Parameters.AddWithValue("@Tid", FromTenantId.Value);
                        cmdD.Parameters.AddWithValue("@DcNo", finalDCNo);
                        cmdD.Parameters.AddWithValue("@CatId", item.CategoryId);
                        cmdD.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmdD.Parameters.AddWithValue("@Units", (object)item.Unit ?? DBNull.Value);
                        cmdD.Parameters.AddWithValue("@OrdQty", item.TransferQty);
                        cmdD.Parameters.AddWithValue("@RecvQty", item.TransferQty);
                        cmdD.Parameters.AddWithValue("@ReqNo", "Direct");
                        cmdD.Parameters.AddWithValue("@BCode", branchCode);
                        await cmdD.ExecuteNonQueryAsync();
                    }

                    // Deduct from Source
                    using(var cmdDed = new NpgsqlCommand(sqlDeduct, con, trans))
                    {
                        cmdDed.Parameters.AddWithValue("@qty", item.TransferQty);
                        cmdDed.Parameters.AddWithValue("@tid", FromTenantId.Value);
                        cmdDed.Parameters.AddWithValue("@iid", item.ItemId);
                        await cmdDed.ExecuteNonQueryAsync();
                    }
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
