using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using BigBakeryERP.Services; // Ensure this namespace exists for Redis/Tenancy if needed
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class Item_ReportModel : PageModel
    {
        private readonly string _connString;
        private readonly ILogger<Item_ReportModel> _logger;
        private readonly IPermissionService _permissionService;

        public Item_ReportModel(IConfiguration configuration, ILogger<Item_ReportModel> logger, IPermissionService permissionService)
        {
            _connString = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
        }

        public List<CategoryInfo> Categories { get; set; } = new List<CategoryInfo>();

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/Item_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Page();

            // Load Categories for the left pane
            Categories = LoadCategories(companyId);
            return Page();
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private List<CategoryInfo> LoadCategories(Guid companyId)
        {
            var list = new List<CategoryInfo>();
            try
            {
                using (var conn = new NpgsqlConnection(_connString))
                {
                    conn.Open();
                    string sql = @"SELECT ""categoryid"", ""category"" 
                                   FROM public.tblcategory 
                                   WHERE ""CompanyId"" = @CompanyId 
                                   ORDER BY ""category""";
                    using (var cmd = new NpgsqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                list.Add(new CategoryInfo
                                {
                                    CategoryId = reader.GetInt32(0),
                                    CategoryName = reader.GetString(1)
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories");
            }
            return list;
        }

        public JsonResult OnGetLoadItems(int? categoryId, string filterType, string searchText)
        {
            var companyId = GetCompanyId();
            var items = new List<ItemReportDto>();

            try
            {
                using (var conn = new NpgsqlConnection(_connString))
                {
                    conn.Open();
                    // Base query
                    string sql = @"
                        SELECT 
                            c.""category"",
                            i.""itemname""
                        FROM public.tblitems i
                        LEFT JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
                        WHERE i.""CompanyId"" = @CompanyId
                    ";

                    // Apply Category Filter if a specific category is selected (from left pane)
                    if (categoryId.HasValue && categoryId.Value > 0)
                    {
                        sql += @" AND i.""categoryid"" = @CategoryId";
                    }

                    // Apply Search/Filter logic
                    // 'filterType' could be used to switch between filtering by 'Item Name' or 'Category Name' if needed. 
                    // For now, if searchText is present, we'll search both or generally.
                    if (!string.IsNullOrEmpty(searchText))
                    {
                        // Example: simple search on item name or category
                        sql += @" AND (i.""itemname"" ILIKE @SearchText OR c.""category"" ILIKE @SearchText)";
                    }

                    sql += @" ORDER BY c.""category"", i.""itemname""";

                    using (var cmd = new NpgsqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        
                        if (categoryId.HasValue && categoryId.Value > 0)
                        {
                            cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);
                        }

                        if (!string.IsNullOrEmpty(searchText))
                        {
                            cmd.Parameters.AddWithValue("@SearchText", $"%{searchText}%");
                        }

                        using (var reader = cmd.ExecuteReader())
                        {
                            int serial = 1;
                            while (reader.Read())
                            {
                                items.Add(new ItemReportDto
                                {
                                    Serial = serial++, // Using serial counter
                                    Category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                                    ItemName = reader.IsDBNull(1) ? "" : reader.GetString(1)
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading items");
                return new JsonResult(new { success = false, message = ex.Message });
            }

            return new JsonResult(items);
        }

        public class CategoryInfo
        {
            public int CategoryId { get; set; }
            public string CategoryName { get; set; }
        }

        public class ItemReportDto
        {
            public int Serial { get; set; }
            public string Category { get; set; }
            public string ItemName { get; set; }
        }
    }
}
