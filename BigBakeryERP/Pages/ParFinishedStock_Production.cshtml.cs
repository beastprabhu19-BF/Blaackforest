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
    public class ParFinishedGoodItem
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

    public class ParProductionStockEntry
    {
        public int FinishNo { get; set; }
        public DateTime FinishDate { get; set; }
        public string Prepared { get; set; }
    }

    public class ParFinishedStockModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ParFinishedStockModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }
        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> ReceiveNumbers { get; set; }

        [BindProperty] public string EntryType { get; set; }
        [BindProperty] public string ReceiveNo { get; set; }
        [BindProperty] public int CategoryId { get; set; }
        [BindProperty] public int FinishNo { get; set; }
        [BindProperty] public DateTime FinishDate { get; set; }
        [BindProperty] public string PreparedBy { get; set; }
        [BindProperty] public List<ParFinishedGoodItem> RequestItems { get; set; }

        public List<ParFinishedGoodItem> Items { get; set; }
        public List<ParProductionStockEntry> GridItems { get; set; } = new();

        public ParFinishedStockModel(IConfiguration configuration, ILogger<ParFinishedStockModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            Categories = new List<SelectListItem>();
            ReceiveNumbers = new List<SelectListItem>();
            Items = new List<ParFinishedGoodItem>();
            RequestItems = new List<ParFinishedGoodItem>();
        }

        private Guid GetCompanyId()
        {
            var tenant = _tenantAccessor.Current;
            return tenant?.CompanyId ?? Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/ParFinishedStock_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/ParFinishedStock_Production");

            await Task.WhenAll(
                LoadReceiveNumbersAsync(),
                LoadCategoriesAsync(),
                LoadNextFinishNoAsync(),
                LoadGridItemsAsync()
            );

            FinishDate = DateTime.Now;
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
                const string sql = @"SELECT categoryid, category FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY category;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem { Value = reader.GetInt32(0).ToString(), Text = reader.GetString(1) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading categories."); }
        }

        private async Task LoadReceiveNumbersAsync()
        {
            ReceiveNumbers = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- Select --" } };
            await Task.CompletedTask;
        }

        public async Task<JsonResult> OnGetItemsAsync(int categoryId)
        {
            var items = await LoadFinishedGoodsAsync(categoryId > 0 ? categoryId : (int?)null);
            return new JsonResult(items);
        }

        public async Task<JsonResult> OnGetNextFinishNoAsync()
        {
            await LoadNextFinishNoAsync();
            return new JsonResult(new { finishNo = FinishNo });
        }

        public async Task<JsonResult> OnGetEntryDetailsAsync(int finishNo)
        {
            var companyId = GetCompanyId();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string masterSql = @"SELECT finishdate, prepared FROM public.tblparfinishitemmaterials WHERE finishno = @FinishNo AND ""CompanyId"" = @CompanyId";
                await using var mCmd = new NpgsqlCommand(masterSql, con);
                mCmd.Parameters.AddWithValue("@FinishNo", finishNo);
                mCmd.Parameters.AddWithValue("@CompanyId", companyId);

                DateTime? fDate = null; string prepared = "";
                await using (var r = await mCmd.ExecuteReaderAsync()) {
                    if (await r.ReadAsync()) { fDate = r.GetDateTime(0); prepared = r.IsDBNull(1) ? "" : r.GetString(1); }
                }

                if (!fDate.HasValue) return new JsonResult(new { success = false, message = "Entry not found." });

                const string detailSql = @"
                    SELECT t.itemid, i.itemname, c.category, COALESCE(i.mrpprice, 0), t.qty, COALESCE(u.""UomName"", i.uom, 'Nos'), c.categoryid
                    FROM public.tbltransparfinishitemmaterials t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId""
                         AND u.""CompanyId"" = i.""CompanyId""
                    WHERE t.finishno = @FinishNo AND t.""CompanyId"" = @CompanyId";

                var items = new List<ParFinishedGoodItem>();
                await using (var dCmd = new NpgsqlCommand(detailSql, con)) {
                    dCmd.Parameters.AddWithValue("@FinishNo", finishNo);
                    dCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var r = await dCmd.ExecuteReaderAsync();
                    while (await r.ReadAsync()) {
                        items.Add(new ParFinishedGoodItem { 
                            ItemId = r.GetInt32(0), Item = r.GetString(1), Category = r.GetString(2), 
                            Mrp = r.GetDecimal(3), Qty = r.GetDecimal(4), Unit = r.GetString(5), CategoryId = r.GetInt32(6) 
                        });
                    }
                }
                return new JsonResult(new { success = true, finishNo, finishDate = fDate.Value.ToString("yyyy-MM-dd"), prepared, items });
            }
            catch (Exception ex) { return new JsonResult(new { success = false, message = ex.Message }); }
        }

        private async Task LoadNextFinishNoAsync()
        {
            var companyId = GetCompanyId();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT COALESCE(MAX(finishno), 0) + 1 FROM public.tblparfinishitemmaterials WHERE ""CompanyId"" = @CompanyId;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                FinishNo = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            } catch { FinishNo = 1; }
        }

        private async Task LoadGridItemsAsync()
        {
            var companyId = GetCompanyId();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT finishno, finishdate, prepared FROM public.tblparfinishitemmaterials WHERE ""CompanyId"" = @CompanyId ORDER BY finishdate DESC, finishno DESC LIMIT 50;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) {
                    GridItems.Add(new ParProductionStockEntry { FinishNo = reader.GetInt32(0), FinishDate = reader.GetDateTime(1), Prepared = reader.IsDBNull(2) ? "" : reader.GetString(2) });
                }
            } catch { }
        }

        private async Task<List<ParFinishedGoodItem>> LoadFinishedGoodsAsync(int? categoryId)
        {
            var items = new List<ParFinishedGoodItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return items;

            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                Guid? prodId = null;
                var tid = _tenantAccessor.Current?.Id;
                if (tid.HasValue) {
                    const string ps = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @tid LIMIT 1";
                    await using (var c = new NpgsqlCommand(ps, con)) { c.Parameters.AddWithValue("@tid", tid.Value); prodId = (Guid?)await c.ExecuteScalarAsync(); }
                }

                var sb = new StringBuilder(@"
                    SELECT c.category, i.itemname, i.itemid, i.categoryid, COALESCE(i.mrpprice, 0), COALESCE(p.prod_qty, 0), COALESCE(u.""UomName"", i.uom, 'Nos')
                    FROM public.tblitems i
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tblparproductionqty p ON i.itemid = p.itemid");

                if (prodId.HasValue) sb.Append(" AND p.productionid = @ProdId");
                sb.Append(@" LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId"" WHERE i.""CompanyId"" = @CompanyId");
                if (categoryId.HasValue) sb.Append(" AND i.categoryid = @CategoryId");
                sb.Append(" ORDER BY c.category, i.itemname;");

                await using var cmd = new NpgsqlCommand(sb.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                if (prodId.HasValue) cmd.Parameters.AddWithValue("@ProdId", prodId.Value);
                if (categoryId.HasValue) cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);

                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) {
                    items.Add(new ParFinishedGoodItem { 
                        Category = r.GetString(0), Item = r.GetString(1), ItemId = r.GetInt32(2), CategoryId = r.GetInt32(3), 
                        Mrp = r.GetDecimal(4), Stock = r.GetDecimal(5), Unit = r.GetString(6) 
                    });
                }
            } catch { }
            return items;
        }

        public async Task<JsonResult> OnPostSubmitProductionAsync()
        {
            if (RequestItems == null || !RequestItems.Any()) return new JsonResult(new { success = false, message = "No items." });
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Session expired." });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var trans = await con.BeginTransactionAsync();

            try {
                Guid? prodId = null;
                var tid = _tenantAccessor.Current?.Id;
                if (tid.HasValue) {
                    const string ps = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @tid LIMIT 1";
                    await using (var c = new NpgsqlCommand(ps, con, trans)) { c.Parameters.AddWithValue("@tid", tid.Value); prodId = (Guid?)await c.ExecuteScalarAsync(); }
                }

                const string mSql = @"INSERT INTO public.tblparfinishitemmaterials(finishno, finishdate, prepared, ""CompanyId"", closingtype, entrytype, productionid) VALUES (@No, @Date, @Prep, @Cid, 'N', 123, @Pid);";
                await using (var c = new NpgsqlCommand(mSql, con, trans)) {
                    c.Parameters.AddWithValue("@No", FinishNo); c.Parameters.AddWithValue("@Date", FinishDate); c.Parameters.AddWithValue("@Prep", PreparedBy ?? "");
                    c.Parameters.AddWithValue("@Cid", companyId); c.Parameters.AddWithValue("@Pid", (object)prodId ?? DBNull.Value);
                    await c.ExecuteNonQueryAsync();
                }

                foreach (var item in RequestItems.Where(x => x.Qty > 0)) {
                    const string dSql = "INSERT INTO public.tbltransparfinishitemmaterials(finishno, itemid, qty, readyqty, \"CompanyId\") VALUES (@No, @Iid, @Qty, @Qty, @Cid);";
                    await using (var c = new NpgsqlCommand(dSql, con, trans)) {
                        c.Parameters.AddWithValue("@No", FinishNo); c.Parameters.AddWithValue("@Iid", item.ItemId); c.Parameters.AddWithValue("@Qty", item.Qty); c.Parameters.AddWithValue("@Cid", companyId);
                        await c.ExecuteNonQueryAsync();
                    }

                    const string upSql = @"
                        INSERT INTO public.tblparproductionqty(itemid, prod_qty, productionid, ""CompanyId"") 
                        VALUES (@Iid, @Qty, @Pid, @Cid)
                        ON CONFLICT (itemid, productionid, ""CompanyId"") 
                        DO UPDATE SET prod_qty = tblparproductionqty.prod_qty + @Qty, updated_at = CURRENT_TIMESTAMP;";
                    await using (var c = new NpgsqlCommand(upSql, con, trans)) {
                        c.Parameters.AddWithValue("@Iid", item.ItemId); c.Parameters.AddWithValue("@Qty", item.Qty);
                        c.Parameters.AddWithValue("@Pid", (object)prodId ?? DBNull.Value); c.Parameters.AddWithValue("@Cid", companyId);
                        await c.ExecuteNonQueryAsync();
                    }
                }
                await trans.CommitAsync();
                return new JsonResult(new { success = true, message = "Saved successfully!" });
            }
            catch (Exception ex) { await trans.RollbackAsync(); return new JsonResult(new { success = false, message = ex.Message }); }
        }
        public async Task<JsonResult> OnPostExecuteRawAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/ParFinishedStock_Production"))
                return new JsonResult(new { success = false, message = "Access Denied." });

            if (RequestItems == null || !RequestItems.Any())
                return new JsonResult(new { success = false, message = "No items in queue." });

            var companyId = GetCompanyId();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            try {
                Guid? prodId = null;
                var tid = _tenantAccessor.Current?.Id;
                if (tid.HasValue) {
                    const string ps = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @tid LIMIT 1";
                    await using (var c = new NpgsqlCommand(ps, con, transaction)) { c.Parameters.AddWithValue("@tid", tid.Value); prodId = (Guid?)await c.ExecuteScalarAsync(); }
                }
                if (!prodId.HasValue) return new JsonResult(new { success = false, message = "Production Unit not found." });

                const string rSql = @"
                    SELECT rs.totalqty, trs.semiitemid, trs.recqty, ing.""IngredientName""
                    FROM public.tblrecipesetting rs
                    JOIN public.tbltransrecipesetting trs ON rs.recipesettingid = trs.recipesettingid
                    JOIN public.tblingridents ing ON trs.semiitemid = ing.""IngridID""
                    WHERE rs.itemid = @ItemId AND rs.""CompanyId"" = @Cid";

                var totalReq = new Dictionary<int, (decimal Qty, string Name)>();
                foreach (var item in RequestItems.Where(x => x.Qty > 0)) {
                    await using (var c = new NpgsqlCommand(rSql, con, transaction)) {
                        c.Parameters.AddWithValue("@ItemId", item.ItemId); c.Parameters.AddWithValue("@Cid", companyId);
                        using var r = await c.ExecuteReaderAsync();
                        while (await r.ReadAsync()) {
                            decimal yield = r.GetDecimal(0); int ingId = r.GetInt32(1); decimal ingQty = r.GetDecimal(2); string ingName = r.GetString(3);
                            if (yield > 0) {
                                decimal req = item.Qty * (ingQty / yield);
                                if (totalReq.ContainsKey(ingId)) totalReq[ingId] = (totalReq[ingId].Qty + req, ingName);
                                else totalReq.Add(ingId, (req, ingName));
                            }
                        }
                    }
                }

                if (totalReq.Count == 0) return new JsonResult(new { success = false, message = "No recipes found." });

                var missing = new List<string>();
                foreach (var req in totalReq) {
                    const string sSql = @"SELECT quantity FROM public.tblproductionstoreqty WHERE itemid = @Iid AND productionid = @Pid AND ""CompanyId"" = @Cid";
                    await using var sc = new NpgsqlCommand(sSql, con, transaction);
                    sc.Parameters.AddWithValue("@Iid", req.Key); sc.Parameters.AddWithValue("@Pid", prodId.Value); sc.Parameters.AddWithValue("@Cid", companyId);
                    decimal avail = Convert.ToDecimal(await sc.ExecuteScalarAsync() ?? 0);
                    if (avail < req.Value.Qty) missing.Add($"{req.Value.Name} (Req: {req.Value.Qty:0.###}, Avail: {avail:0.###})");
                }

                if (missing.Any()) return new JsonResult(new { success = false, message = "Insufficient Stock: " + string.Join(", ", missing) });

                foreach (var req in totalReq) {
                    const string uSql = @"UPDATE public.tblproductionstoreqty SET quantity = quantity - @Qty, updated_at = NOW() WHERE itemid = @Iid AND productionid = @Pid AND ""CompanyId"" = @Cid";
                    await using var uc = new NpgsqlCommand(uSql, con, transaction);
                    uc.Parameters.AddWithValue("@Qty", req.Value.Qty); uc.Parameters.AddWithValue("@Iid", req.Key); uc.Parameters.AddWithValue("@Pid", prodId.Value); uc.Parameters.AddWithValue("@Cid", companyId);
                    await uc.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                return new JsonResult(new { success = true, message = "Raw materials deducted successfully!" });
            }
            catch (Exception ex) { return new JsonResult(new { success = false, message = ex.Message }); }
        }
    }
}
