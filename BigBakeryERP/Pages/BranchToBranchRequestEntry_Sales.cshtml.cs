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
using Newtonsoft.Json;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class BranchToBranchRequestEntrySalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BranchToBranchRequestEntrySalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public BranchToBranchRequestEntrySalesModel(IConfiguration configuration, ILogger<BranchToBranchRequestEntrySalesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<SelectListItem> TargetBranches { get; set; } = new();
        public string RequestNo { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/BranchToBranchRequest_Sales"))
                return RedirectToPage("/AccessDenied");

            await LoadTargetBranchesAsync();
            RequestNo = "BBR-" + DateTime.Now.ToString("yyMMddHHmmss");
            return Page();
        }

        private async Task LoadTargetBranchesAsync()
        {
            var companyId = _tenantAccessor.Current?.CompanyId;
            var tenantId = _tenantAccessor.Current?.Id;
            if (companyId == null) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @Cid AND ""TenantId"" != @Tid ORDER BY ""BranchName""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@Tid", tenantId ?? Guid.Empty);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    TargetBranches.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading target branches"); }
        }

        public async Task<JsonResult> OnGetSearchItemsAsync(string term)
        {
            var items = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT itemid, itemname, categoryid 
                    FROM public.tblitems 
                    WHERE itemname ILIKE @Term AND isactive = true 
                    LIMIT 20";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Term", $"%{term}%");
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new { id = reader.GetInt32(0), text = reader.GetString(1), catId = reader.GetInt32(2) });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error searching items"); }
            return new JsonResult(items);
        }

        [BindProperty]
        public BBRSubmission Submission { get; set; }

        public async Task<IActionResult> OnPostAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            var companyId = _tenantAccessor.Current?.CompanyId;
            if (tenantId == null || companyId == null) return new JsonResult(new { success = false, message = "Session expired" });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var trans = await con.BeginTransactionAsync();

                try
                {
                    const string insertH = @"
                        INSERT INTO public.tblbranchtobranchrequest (requestno, from_tenantid, to_tenantid, total_qty, remarks, ""CompanyId"", createdby)
                        VALUES (@No, @From, @To, @Qty, @Rem, @Cid, @User) RETURNING requestid";
                    
                    int reqId;
                    await using (var cmd = new NpgsqlCommand(insertH, con, trans))
                    {
                        cmd.Parameters.AddWithValue("@No", Submission.RequestNo);
                        cmd.Parameters.AddWithValue("@From", tenantId);
                        cmd.Parameters.AddWithValue("@To", Guid.Parse(Submission.ToTenantId));
                        cmd.Parameters.AddWithValue("@Qty", Submission.TotalQty);
                        cmd.Parameters.AddWithValue("@Rem", Submission.Remarks ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@User", User.FindFirst("UserName")?.Value ?? "System");
                        reqId = (int)await cmd.ExecuteScalarAsync();
                    }

                    foreach (var item in Submission.Items)
                    {
                        const string insertD = @"
                            INSERT INTO public.tbltransbranchtobranchrequest (requestid, itemid, categoryid, request_qty, ""CompanyId"")
                            VALUES (@ReqId, @ItemId, @CatId, @Qty, @Cid)";
                        await using (var cmd = new NpgsqlCommand(insertD, con, trans))
                        {
                            cmd.Parameters.AddWithValue("@ReqId", reqId);
                            cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                            cmd.Parameters.AddWithValue("@CatId", item.CategoryId);
                            cmd.Parameters.AddWithValue("@Qty", item.Qty);
                            cmd.Parameters.AddWithValue("@Cid", companyId);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }

                    await trans.CommitAsync();
                    return new JsonResult(new { success = true });
                }
                catch (Exception ex)
                {
                    await trans.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving branch request");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public class BBRSubmission
        {
            public string RequestNo { get; set; }
            public string ToTenantId { get; set; }
            public string Remarks { get; set; }
            public decimal TotalQty { get; set; }
            public List<BBRItem> Items { get; set; }
        }

        public class BBRItem
        {
            public int ItemId { get; set; }
            public int CategoryId { get; set; }
            public decimal Qty { get; set; }
        }
    }
}
