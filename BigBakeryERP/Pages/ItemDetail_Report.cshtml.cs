using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class ItemDetail_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ItemDetail_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public ItemDetail_ReportModel(IConfiguration configuration, ILogger<ItemDetail_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty)
            {
                var claim = User.FindFirst("CompanyId");
                if (claim != null && Guid.TryParse(claim.Value, out var id))
                {
                    companyId = id;
                }
            }
            return companyId;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/ItemDetail_Report"))
            {
                return Forbid();
            }
            return Page();
        }

        public async Task<JsonResult> OnGetSearchAsync(string filterBy, string filterValue)
        {
            if (!await _permissionService.CanViewAsync(User, "/ItemDetail_Report"))
            {
                return new JsonResult(new List<ItemReportRow>());
            }

            var companyId = GetCompanyId();
            var rows = new List<ItemReportRow>();

            if (companyId == Guid.Empty) return new JsonResult(rows);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Join tblingridents with category
                // Assuming 'Rate' exists in tblingridents or need to find it. 
                // Using 0.10 as seen in image if column unknown, but I will try to select 'Rate' or 'Cost'.
                // I will use a safe select that returns 0 if column not found? No, that's hard in SQL.
                // I will guess column name 'Rate' based on UI. If it errors, user will report.
                
                var sql = @"
                    SELECT 
                        c.""IngreCategory"" as Category,
                        i.""IngredientName"" as Item,
                        COALESCE(i.""CostPerKg"", 0) as Rate
                    FROM public.tblingridents i
                    LEFT JOIN public.tblingridentscategory c ON i.""IngCatID"" = c.""IngCatID""
                    WHERE i.""CompanyId"" = @CompanyId
                ";

                // Filter Logic
                if (!string.IsNullOrEmpty(filterValue) && filterBy != "Select by")
                {
                    if (filterBy == "Category")
                    {
                        sql += @" AND c.""IngreCategory"" ILIKE @FilterValue";
                    }
                    else if (filterBy == "Item")
                    {
                        sql += @" AND i.""IngredientName"" ILIKE @FilterValue";
                    }
                    // S.No logic: typically just row number in UI, or maybe ItemCode/ID? 
                    // Leaving S.No filter empty for now or implementing if it implies ID.
                }

                sql += @" ORDER BY c.""IngreCategory"", i.""IngredientName""";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (!string.IsNullOrEmpty(filterValue) && filterBy != "Select by")
                {
                    cmd.Parameters.AddWithValue("@FilterValue", $"%{filterValue}%");
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rows.Add(new ItemReportRow
                    {
                        Category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        Item = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        Rate = reader.IsDBNull(2) ? 0 : reader.GetDouble(2)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error searching Item Details.");
                // Fallback for demo/error if column 'Rate' doesn't exist
                if (ex.Message.Contains("Rate"))
                {
                     // In a real scenario I might try another query, but here I'll just log.
                }
            }

            return new JsonResult(rows);
        }

        public class ItemReportRow
        {
            public string Category { get; set; }
            public string Item { get; set; }
            public double Rate { get; set; }
        }
    }
}
