using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class BranchToBranchRequestSalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BranchToBranchRequestSalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public BranchToBranchRequestSalesModel(IConfiguration configuration, ILogger<BranchToBranchRequestSalesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<BranchRequestSummary> RecentRequests { get; set; } = new();
        public List<SelectListItem> TargetBranches { get; set; } = new();
        public List<SelectListItem> Categories { get; set; } = new();
        public string RequestNo { get; set; }
        public bool CanAdd { get; set; }

        [BindProperty(SupportsGet = true)] public DateTime FilterFromDate { get; set; } = DateTime.Today;
        [BindProperty(SupportsGet = true)] public DateTime FilterToDate { get; set; } = DateTime.Today;
        [BindProperty(SupportsGet = true)] public string FilterStatus { get; set; }
        [BindProperty(SupportsGet = true)] public string FilterReqNo { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/BranchToBranchRequest_Sales"))
                return RedirectToPage("/AccessDenied");

            var branchType = User.FindFirst("BranchType")?.Value;
            if (string.Equals(branchType, "Franchise", StringComparison.OrdinalIgnoreCase))
                return RedirectToPage("/AccessDenied");

            CanAdd = await _permissionService.CanAddAsync(User, "/BranchToBranchRequest_Sales");
            
            await LoadRequestsAsync();
            await LoadTargetBranchesAsync();
            await LoadCategoriesAsync();
            RequestNo = await GetNextRequestNoAsync();
            return Page();
        }

        private async Task<string> GetNextRequestNoAsync()
        {
            var companyId = _tenantAccessor.Current?.CompanyId;
            if (companyId == null) return "1";
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT COALESCE(MAX(CAST(requestno AS INTEGER)), 0) + 1 FROM public.tblbranchtobranchrequest WHERE ""CompanyId"" = @Cid";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString() ?? "1";
            } catch { return "1"; }
        }

        private async Task LoadRequestsAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return;
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT r.requestid, r.requestno, r.requestdate, r.status, r.total_qty, b.""BranchName"", r.createdby
                    FROM public.tblbranchtobranchrequest r
                    JOIN public.tblbranchmaster b ON r.to_tenantid = b.""TenantId""
                    WHERE r.from_tenantid = @Tid AND r.requestdate::date >= @From AND r.requestdate::date <= @To";

                if (!string.IsNullOrEmpty(FilterStatus)) sql += " AND r.status = @Status";
                if (!string.IsNullOrEmpty(FilterReqNo)) sql += " AND r.requestno ILIKE @ReqNo";
                sql += " ORDER BY r.requestdate DESC";

                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@Tid", tenantId);
                    cmd.Parameters.AddWithValue("@From", FilterFromDate);
                    cmd.Parameters.AddWithValue("@To", FilterToDate);
                    if (!string.IsNullOrEmpty(FilterStatus)) cmd.Parameters.AddWithValue("@Status", FilterStatus);
                    if (!string.IsNullOrEmpty(FilterReqNo)) cmd.Parameters.AddWithValue("@ReqNo", $"%{FilterReqNo}%");

                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        RecentRequests.Add(new BranchRequestSummary {
                            RequestId = reader.GetInt32(0), RequestNo = reader.GetString(1), Date = reader.GetDateTime(2),
                            Status = reader.GetString(3), Qty = reader.GetDecimal(4), BranchName = reader.GetString(5),
                            CreatedBy = reader.IsDBNull(6) ? "" : reader.GetString(6)
                        });
                    }
                }
            } catch (Exception ex) { _logger.LogError(ex, "Error loading requests"); }
        }

        private async Task LoadTargetBranchesAsync()
        {
            var companyId = _tenantAccessor.Current?.CompanyId;
            var tenantId = _tenantAccessor.Current?.Id;
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @Cid AND ""TenantId"" != @Tid AND COALESCE(""BranchType"", '') != 'Franchise' ORDER BY ""BranchName""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId ?? Guid.Empty);
                cmd.Parameters.AddWithValue("@Tid", tenantId ?? Guid.Empty);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) TargetBranches.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1) });
            } catch (Exception ex) { _logger.LogError(ex, "Error loading target branches"); }
        }

        private async Task LoadCategoriesAsync()
        {
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT categoryid, category FROM public.tblcategory ORDER BY category";
                await using var cmd = new NpgsqlCommand(sql, con);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) Categories.Add(new SelectListItem { Value = reader.GetInt32(0).ToString(), Text = reader.GetString(1) });
            } catch (Exception ex) { _logger.LogError(ex, "Error loading categories"); }
        }

        public async Task<JsonResult> OnGetCategoryItemsAsync(int categoryId)
        {
            var items = new List<object>();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                string sql = @"
                    SELECT i.itemid, i.itemname, COALESCE(u.""UomName"", i.uom, 'Nos'), c.category, i.categoryid
                    FROM public.tblitems i
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE i.isactive = true";
                
                if (categoryId > 0) sql += " AND i.categoryid = @CatId";
                sql += " ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                if (categoryId > 0) cmd.Parameters.AddWithValue("@CatId", categoryId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) items.Add(new { 
                    itemid = reader.GetInt32(0), 
                    itemname = reader.GetString(1), 
                    unit = reader.GetString(2), 
                    category = reader.GetString(3),
                    categoryid = reader.GetInt32(4) 
                });
            } catch (Exception ex) { _logger.LogError(ex, "Error loading items"); }
            return new JsonResult(items);
        }

        public async Task<JsonResult> OnGetRequestDetailsAsync(string requestNo)
        {
            var items = new List<object>();
            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT c.category, i.itemname, ts.request_qty, COALESCE(u.""UomName"", i.uom, 'Nos')
                    FROM public.tbltransbranchtobranchrequest ts
                    JOIN public.tblbranchtobranchrequest r ON ts.requestid = r.requestid
                    JOIN public.tblitems i ON ts.itemid = i.itemid
                    JOIN public.tblcategory c ON ts.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE r.requestno = @No";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@No", requestNo);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) items.Add(new { category = reader.GetString(0), itemName = reader.GetString(1), qty = reader.GetDecimal(2), unit = reader.GetString(3) });
            } catch (Exception ex) { _logger.LogError(ex, "Error loading request details"); }
            return new JsonResult(items);
        }

        public async Task<IActionResult> OnPostSubmitAsync([FromBody] BBRSubmission submission)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            var companyId = _tenantAccessor.Current?.CompanyId;
            if (tenantId == null || companyId == null) return new JsonResult(new { success = false, message = "Session expired" });

            var branchType = User.FindFirst("BranchType")?.Value;
            if (string.Equals(branchType, "Franchise", StringComparison.OrdinalIgnoreCase))
                return new JsonResult(new { success = false, message = "Access denied for Franchise branches." });

            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var trans = await con.BeginTransactionAsync();
                try {
                    // --- Re-calculate RequestNo inside transaction to prevent duplicates ---
                    string finalRequestNo = submission.RequestNo;
                    const string nextNoSql = @"SELECT COALESCE(MAX(CAST(requestno AS INTEGER)), 0) + 1 FROM public.tblbranchtobranchrequest WHERE ""CompanyId"" = @Cid";
                    await using (var cmdNo = new NpgsqlCommand(nextNoSql, con, trans))
                    {
                        cmdNo.Parameters.AddWithValue("@Cid", companyId);
                        var result = await cmdNo.ExecuteScalarAsync();
                        finalRequestNo = result?.ToString() ?? "1";
                    }

                    const string insertH = @"INSERT INTO public.tblbranchtobranchrequest (requestno, requestdate, from_tenantid, to_tenantid, total_qty, ""CompanyId"", createdby) VALUES (@No, @Date, @From, @To, @Qty, @Cid, @User) RETURNING requestid";
                    int reqId;
                    await using (var cmd = new NpgsqlCommand(insertH, con, trans)) {
                        cmd.Parameters.AddWithValue("@No", finalRequestNo);
                        cmd.Parameters.AddWithValue("@Date", submission.ReqDate);
                        cmd.Parameters.AddWithValue("@From", tenantId);
                        cmd.Parameters.AddWithValue("@To", Guid.Parse(submission.ToTenantId));
                        cmd.Parameters.AddWithValue("@Qty", submission.TotalQty);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@User", submission.OrderBy ?? (object)DBNull.Value);
                        reqId = (int)await cmd.ExecuteScalarAsync();
                    }
                    foreach (var item in submission.Items) {
                        const string insertD = @"INSERT INTO public.tbltransbranchtobranchrequest (requestid, itemid, categoryid, request_qty, ""CompanyId"") VALUES (@ReqId, @ItemId, @CatId, @Qty, @Cid)";
                        await using (var cmd = new NpgsqlCommand(insertD, con, trans)) {
                            cmd.Parameters.AddWithValue("@ReqId", reqId); cmd.Parameters.AddWithValue("@ItemId", item.ItemId); cmd.Parameters.AddWithValue("@CatId", item.CategoryId); cmd.Parameters.AddWithValue("@Qty", item.Qty); cmd.Parameters.AddWithValue("@Cid", companyId);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                    await trans.CommitAsync();
                    return new JsonResult(new { success = true });
                } catch (Exception ex) { await trans.RollbackAsync(); throw; }
            } catch (Exception ex) { return new JsonResult(new { success = false, message = ex.Message }); }
        }

        public class BranchRequestSummary { public int RequestId { get; set; } public string RequestNo { get; set; } public DateTime Date { get; set; } public string Status { get; set; } public decimal Qty { get; set; } public string BranchName { get; set; } public string CreatedBy { get; set; } }
        public class BBRSubmission { public string RequestNo { get; set; } public DateTime ReqDate { get; set; } public string OrderBy { get; set; } public string ToTenantId { get; set; } public decimal TotalQty { get; set; } public List<BBRItem> Items { get; set; } }
        public class BBRItem { public int ItemId { get; set; } public int CategoryId { get; set; } public decimal Qty { get; set; } }
    }
}
