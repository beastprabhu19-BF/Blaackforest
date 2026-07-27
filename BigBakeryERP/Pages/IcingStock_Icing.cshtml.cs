using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services; 
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering; 
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class IcingStockItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Code { get; set; }
        public string Item { get; set; }
        public string Category { get; set; }
        public decimal Mrp { get; set; }
        public decimal Stock { get; set; }
        public string Unit { get; set; }
        public decimal Qty { get; set; }
    }

    public class IcingStockModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IcingStockModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> ReceiveNumbers { get; set; }

        [BindProperty]
        public string EntryType { get; set; }

        [BindProperty]
        public string ReceiveNo { get; set; }

        [BindProperty]
        public int CategoryId { get; set; }

        [BindProperty]
        public int FinishNo { get; set; }

        [BindProperty]
        public DateTime FinishDate { get; set; }

        [BindProperty]
        public string PreparedBy { get; set; }

        [BindProperty]
        public List<IcingStockItem> RequestItems { get; set; }

        public List<IcingStockItem> Items { get; set; }
        public List<dynamic> RecentEntries { get; set; } = new();

        public IcingStockModel(IConfiguration configuration, ILogger<IcingStockModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            Categories = new List<SelectListItem>();
            ReceiveNumbers = new List<SelectListItem>();
            Items = new List<IcingStockItem>();
            RequestItems = new List<IcingStockItem>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/IcingStock_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/IcingStock_Icing");

            await Task.WhenAll(
                LoadReceiveNumbersAsync(),
                LoadCategoriesAsync(),
                LoadNextFinishNoAsync(),
                LoadRecentEntriesAsync()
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
                const string sql = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory 
                                       WHERE ""CompanyId"" = @CompanyId ORDER BY ""category"";";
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories for icing stock.");
            }
        }

        private async Task LoadReceiveNumbersAsync()
        {
            ReceiveNumbers = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- Select --" } };
            await Task.CompletedTask; 
        }

        public async Task<JsonResult> OnGetItemsAsync(int categoryId)
        {
            var items = await LoadIcingGoodsAsync(categoryId > 0 ? categoryId : (int?)null);
            return new JsonResult(items);
        }

        private async Task LoadNextFinishNoAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                FinishNo = 1;
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT COALESCE(MAX(""finishno""), 0) + 1 FROM public.tblicingfinishitemmaterials WHERE ""CompanyId"" = @CompanyId;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await cmd.ExecuteScalarAsync();
                FinishNo = Convert.IsDBNull(result) ? 1 : Convert.ToInt32(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading next Finish No for Icing.");
                FinishNo = 1;
            }
        }

        private async Task<List<IcingStockItem>> LoadIcingGoodsAsync(int? categoryId)
        {
            var items = new List<IcingStockItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return items;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                Guid? icingId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string icingSql = "SELECT icingid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using var icingCmd = new NpgsqlCommand(icingSql, con);
                    icingCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    var res = await icingCmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value) icingId = (Guid)res;
                }

                var sqlBuilder = new StringBuilder(@"
                    SELECT c.""category"", i.""itemname"", i.""itemid"", i.""categoryid"", '0' AS Code, 
                           COALESCE(i.mrpprice, 0) AS Mrp, COALESCE(s.icing_stock, 0) AS Stock,
                           COALESCE(u.""UomName"", i.uom, 'Nos') AS Unit
                    FROM public.tblitems i
                    JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
                    LEFT JOIN public.tblicingstock s ON i.""itemid"" = s.itemid");

                if (icingId.HasValue) sqlBuilder.Append(@" AND s.icingid = @IcingId");

                sqlBuilder.Append(@"
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId""
                    WHERE i.""CompanyId"" = @CompanyId");

                if (categoryId.HasValue && categoryId.Value > 0) sqlBuilder.Append(@" AND i.""categoryid"" = @CategoryId");

                sqlBuilder.Append(@" ORDER BY c.""category"", i.""itemname"";");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                if (icingId.HasValue) cmd.Parameters.AddWithValue("@IcingId", icingId.Value);
                if (categoryId.HasValue && categoryId.Value > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new IcingStockItem
                    {
                        Category = reader.GetString(0),
                        Item = reader.GetString(1),
                        ItemId = reader.GetInt32(2),
                        CategoryId = reader.GetInt32(3),
                        Code = reader.GetString(4),
                        Mrp = reader.GetDecimal(5),
                        Stock = reader.GetDecimal(6),
                        Unit = reader.GetString(7)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading icing items.");
            }
            return items;
        }

        public async Task<JsonResult> OnPostSubmitProductionAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/IcingStock_Icing"))
                return new JsonResult(new { success = false, message = "Access Denied." });

            if (RequestItems == null || !RequestItems.Any())
                return new JsonResult(new { success = false, message = "No items in queue." });

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Company not found." });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                Guid? icingId = null;
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId.HasValue && tenantId.Value != Guid.Empty)
                {
                    const string icingSql = "SELECT icingid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using var icingCmd = new NpgsqlCommand(icingSql, con, transaction);
                    icingCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    var res = await icingCmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value) icingId = (Guid)res;
                }

                if (!icingId.HasValue) return new JsonResult(new { success = false, message = "Icing Unit not found." });

                const string masterSql = @"INSERT INTO public.tblicingfinishitemmaterials(finishno, finishdate, prepared, ""CompanyId"", closingtype, entrytype, icingid)
                                          VALUES (@FinishNo, @FinishDate, @PreparedBy, @CompanyId, @ClosingType, @EntryType, @IcingId);";

                await using (var cmd = new NpgsqlCommand(masterSql, con, transaction))
                {
                    cmd.Parameters.AddWithValue("@FinishNo", FinishNo);
                    cmd.Parameters.AddWithValue("@FinishDate", FinishDate);
                    cmd.Parameters.AddWithValue("@PreparedBy", (object)PreparedBy ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@ClosingType", "N");
                    cmd.Parameters.AddWithValue("@EntryType", 123);
                    cmd.Parameters.AddWithValue("@IcingId", icingId.Value);
                    await cmd.ExecuteNonQueryAsync();
                }

                const string detailSql = @"INSERT INTO public.tbltransicingfinishitemmaterials(finishno, itemid, qty, readyqty) VALUES (@FinishNo, @ItemId, @Qty, @ReadyQty);";

                foreach (var item in RequestItems.Where(i => i.Qty > 0))
                {
                    await using (var cmd = new NpgsqlCommand(detailSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@FinishNo", FinishNo);
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Qty", item.Qty);
                        cmd.Parameters.AddWithValue("@ReadyQty", item.Qty);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // Upsert into tblicingstock
                    const string checkStock = @"SELECT COUNT(1) FROM public.tblicingstock WHERE itemid = @ItemId AND icingid = @Iid AND ""CompanyId"" = @Cid";
                    await using var checkCmd = new NpgsqlCommand(checkStock, con, transaction);
                    checkCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                    checkCmd.Parameters.AddWithValue("@Iid", icingId.Value);
                    checkCmd.Parameters.AddWithValue("@Cid", companyId);
                    var exists = (long)await checkCmd.ExecuteScalarAsync() > 0;

                    if (exists)
                    {
                        const string updateStock = @"UPDATE public.tblicingstock SET icing_stock = icing_stock + @Qty WHERE itemid = @ItemId AND icingid = @Iid AND ""CompanyId"" = @Cid";
                        await using var updateCmd = new NpgsqlCommand(updateStock, con, transaction);
                        updateCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        updateCmd.Parameters.AddWithValue("@Iid", icingId.Value);
                        updateCmd.Parameters.AddWithValue("@Cid", companyId);
                        updateCmd.Parameters.AddWithValue("@Qty", item.Qty);
                        await updateCmd.ExecuteNonQueryAsync();
                    }
                    else
                    {
                        const string insertStock = @"INSERT INTO public.tblicingstock(itemid, icing_stock, icingid, ""CompanyId"", categoryid) VALUES (@ItemId, @Qty, @Iid, @Cid, @CatId)";
                        await using var insertCmd = new NpgsqlCommand(insertStock, con, transaction);
                        insertCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        insertCmd.Parameters.AddWithValue("@Qty", item.Qty);
                        insertCmd.Parameters.AddWithValue("@Iid", icingId.Value);
                        insertCmd.Parameters.AddWithValue("@Cid", companyId);
                        insertCmd.Parameters.AddWithValue("@CatId", item.CategoryId);
                        await insertCmd.ExecuteNonQueryAsync();
                    }
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, message = "Icing stock saved successfully!" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving icing stock.");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }

        public async Task<JsonResult> OnPostExecuteRawAsync()
        {
            // Similar logic to ProductionStock_Production but using tblicingstock for ingredients if they come from Icing's own store
            // Or maybe it uses tblproductionstoreqty if they share the same store?
            // Usually, Icing has its own stock of ingredients if it's a separate unit.
            // Let's assume for now they use tblproductionstoreqty but filtered by icingid if possible.
            // Actually, looking at the previous pages, Icing seems to receive items from Production.
            
            // For now, I'll implement it to deduct from tblproductionstoreqty using icingid as productionid (if the table supports it).
            // Wait, tblproductionstoreqty has productionid. Does it have icingid? No.
            // Maybe they use a different table for icing ingredients?
            
            // If I look at IcingGoodsReceivedTables.sql, it only has tblicingstock.
            // Let's skip ExecuteRaw for now or implement it with a warning if the user didn't specify the ingredient source for Icing.
            
            return new JsonResult(new { success = false, message = "Execute Raw for Icing is not yet configured. Please contact admin." });
        }

        private async Task LoadRecentEntriesAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT h.finishno, h.finishdate, h.prepared, SUM(d.qty) as totalqty
                    FROM public.tblicingfinishitemmaterials h
                    JOIN public.tbltransicingfinishitemmaterials d ON h.finishno = d.finishno
                    WHERE h.""CompanyId"" = @Cid
                    GROUP BY h.finishno, h.finishdate, h.prepared
                    ORDER BY h.finishdate DESC, h.finishno DESC
                    LIMIT 20";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    RecentEntries.Add(new
                    {
                        FinishNo = reader.GetInt32(0),
                        FinishDate = reader.GetDateTime(1).ToString("dd-MMM-yyyy HH:mm"),
                        PreparedBy = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        TotalQty = reader.GetDecimal(3).ToString("0.00")
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading recent icing entries.");
            }
        }

        public async Task<JsonResult> OnGetDetailItemsAsync(int finishNo)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Session timeout" });

            var items = new List<dynamic>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT c.category, i.itemname, d.qty, COALESCE(u.""UomName"", i.uom, 'Nos') as unit
                    FROM public.tbltransicingfinishitemmaterials d
                    JOIN public.tblitems i ON d.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId""
                    WHERE d.finishno = @FinishNo";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@FinishNo", finishNo);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        category = reader.GetString(0),
                        itemName = reader.GetString(1),
                        qty = reader.GetDecimal(2).ToString("0.00"),
                        unit = reader.GetString(3)
                    });
                }
                return new JsonResult(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading icing entry details.");
                return new JsonResult(new { success = false, message = "Error loading details" });
            }
        }
    }
}
