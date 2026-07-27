using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Npgsql;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using BigBakeryERP.Services.ERP;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    public class MarginSetting_MasterModel : PageModel
    {
        private readonly IConfiguration _configuration;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<MarginSetting_MasterModel> _logger;
        private readonly OcpPlanningService _ocpService;

        public MarginSetting_MasterModel(IConfiguration configuration, ITenantAccessor tenantAccessor, ILogger<MarginSetting_MasterModel> logger, OcpPlanningService ocpService)
        {
            _configuration = configuration;
            _tenantAccessor = tenantAccessor;
            _logger = logger;
            _ocpService = ocpService;
        }

        public List<SelectListItem> Branches { get; set; } = new();

        [BindProperty]
        public Guid? SelectedTenantId { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            await EnsureTableExistsAsync();
            // Branches will now be loaded via AJAX based on Branch Type selection
            return Page();
        }

        private async Task EnsureTableExistsAsync()
        {
            try
            {
                using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();
                var sql = @"
                    CREATE TABLE IF NOT EXISTS public.tblbranch_margin_setting (
                        ""TenantId"" uuid NOT NULL,
                        ""CompanyId"" uuid NOT NULL,
                        ""CategoryId"" integer NOT NULL,
                        ""MarginPercent"" numeric(18,2) NOT NULL DEFAULT 0,
                        PRIMARY KEY (""TenantId"", ""CategoryId"")
                    );
                ";
                using var cmd = new NpgsqlCommand(sql, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create tblbranch_margin_setting table.");
            }
        }

        private Guid? GetCompanyId()
        {
            var cidStr = User.FindFirst("CompanyId")?.Value;
            if (Guid.TryParse(cidStr, out Guid cid)) return cid;
            return null;
        }

        public async Task<JsonResult> OnGetBranchesByTypeAsync(string branchType)
        {
            var companyId = GetCompanyId();
            var branches = new List<object>();
            if (companyId == null || string.IsNullOrEmpty(branchType)) return new JsonResult(branches);

            try
            {
                using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();
                var sql = @"
                    SELECT ""TenantId"", ""BranchName""
                    FROM public.tblbranchmaster 
                    WHERE ""CompanyId"" = @cid 
                      AND ""BranchType"" = @btype
                    ORDER BY ""BranchName""
                ";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("cid", companyId.Value);
                cmd.Parameters.AddWithValue("btype", branchType);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    branches.Add(new
                    {
                        tenantId = reader.GetGuid(0).ToString(),
                        branchName = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load branches by type.");
            }
            return new JsonResult(branches);
        }

        public async Task<JsonResult> OnGetCategoriesAsync(Guid tenantId)
        {
            var companyId = GetCompanyId();
            var categories = new List<object>();
            if (companyId == null || tenantId == Guid.Empty) return new JsonResult(categories);

            try
            {
                using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();
                var sql = @"
                    SELECT c.categoryid, c.category, COALESCE(m.""MarginPercent"", 0) as MarginPercent
                    FROM public.tblcategory c
                    LEFT JOIN public.tblbranch_margin_setting m 
                      ON c.categoryid = m.""CategoryId"" AND m.""TenantId"" = @tid
                    WHERE c.""CompanyId"" = @cid
                    ORDER BY c.category
                ";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("cid", companyId.Value);
                cmd.Parameters.AddWithValue("tid", tenantId);
                
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    categories.Add(new
                    {
                        categoryId = reader.GetInt32(0),
                        categoryName = reader.GetString(1),
                        marginPercent = reader.GetDecimal(2)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load categories for branch.");
            }
            return new JsonResult(categories);
        }

        public async Task<IActionResult> OnPostSaveMarginsAsync([FromBody] List<MarginInputModel> margins)
        {
            var companyId = GetCompanyId();
            if (companyId == null || margins == null || margins.Count == 0)
                return BadRequest("Invalid request.");

            try
            {
                using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();
                using var trans = await conn.BeginTransactionAsync();

                var sql = @"
                    INSERT INTO public.tblbranch_margin_setting (""TenantId"", ""CompanyId"", ""CategoryId"", ""MarginPercent"")
                    VALUES (@tid, @cid, @catId, @margin)
                    ON CONFLICT (""TenantId"", ""CategoryId"") 
                    DO UPDATE SET ""MarginPercent"" = EXCLUDED.""MarginPercent"";
                ";

                foreach (var item in margins)
                {
                    if (item.TenantId == Guid.Empty) continue;

                    using var cmd = new NpgsqlCommand(sql, conn, trans);
                    cmd.Parameters.AddWithValue("tid", item.TenantId);
                    cmd.Parameters.AddWithValue("cid", companyId.Value);
                    cmd.Parameters.AddWithValue("catId", item.CategoryId);
                    cmd.Parameters.AddWithValue("margin", item.MarginPercent);
                    await cmd.ExecuteNonQueryAsync();
                }

                await trans.CommitAsync();
                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save margins.");
                return new JsonResult(new { success = false, message = "Failed to save margins." });
            }
        }
    }

    public class MarginInputModel
    {
        public Guid TenantId { get; set; }
        public int CategoryId { get; set; }
        public decimal MarginPercent { get; set; }
    }
}
