using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class KitchenPurchaseReportItem
    {
        public string CompanyName { get; set; }
        public string IngredientName { get; set; }
        public string BrandName { get; set; }
        public string SupplierName { get; set; }
        public DateTime BillDate { get; set; }
        public decimal Qty { get; set; }
        public decimal Rate { get; set; }
        public string Payment { get; set; }
    }

    public class KitchenPurchaseReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<KitchenPurchaseReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly BigBakeryERP.Services.IPermissionService _permissionService;

        public KitchenPurchaseReportModel(IConfiguration configuration, ILogger<KitchenPurchaseReportModel> logger, ITenantAccessor tenantAccessor, BigBakeryERP.Services.IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        [BindProperty(SupportsGet = true)]
        public string SearchText { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public string SelectedCompany { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedSupplier { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedRawMaterial { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedBrand { get; set; }

        public List<SelectListItem> CompanyList { get; set; } = new();
        public List<SelectListItem> SupplierList { get; set; } = new();
        public List<SelectListItem> RawMaterialList { get; set; } = new();
        public List<SelectListItem> BrandList { get; set; } = new();

        public List<KitchenPurchaseReportItem> ReportList { get; set; } = new();
        public string StoreName { get; set; }
        public DateTime GeneratedOn { get; set; } = DateTime.Now;
        public string ReportHeaderInfo { get; set; } = "Kitchen Purchase Report";

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // Optional: Add permission check if required
            if (!await _permissionService.CanViewAsync(User, "/KitchenPurchase_Report"))
            {
               return RedirectToPage("/AccessDenied");
            }

            await LoadDropdowns();
            await LoadReportData();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            await LoadDropdowns();
            await LoadReportData();
            return Page();
        }

        private async Task LoadDropdowns()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Load Companies
                // We use tblsubcompany to populate the company dropdown.
                // Assuming we want to allow selecting any company if the user has access, 
                // but limiting to the current company context is safer unless it's a super-admin report.
                // For now, we'll populate with the current company or all if needed.
                // Screenshot shows "Select Company" with "All" option potentially.
                var cmdComp = new NpgsqlCommand(@"SELECT ""CompanyId"", ""CompanyName"" FROM tblsubcompany ORDER BY ""CompanyName""", con);
                using (var reader = await cmdComp.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        var id = reader["CompanyId"].ToString();
                        var name = reader["CompanyName"].ToString();
                        CompanyList.Add(new SelectListItem { Value = id, Text = name });
                    }
                }

                // Load Suppliers
                var cmdSup = new NpgsqlCommand(@"SELECT ""contactid"", ""companyname"" FROM tblcontactmaster WHERE ""contacttypeid"" = 2 AND ""CompanyId"" = @cid ORDER BY ""companyname""", con);
                cmdSup.Parameters.AddWithValue("cid", companyId);
                using (var reader = await cmdSup.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                         SupplierList.Add(new SelectListItem { Value = reader["contactid"].ToString(), Text = reader["companyname"].ToString() });
                    }
                }

                // Load Raw Materials (Ingredients)
                var cmdItem = new NpgsqlCommand(@"SELECT ""IngridID"", ""IngredientName"" FROM tblingridents WHERE ""CompanyId"" = @cid ORDER BY ""IngredientName""", con);
                cmdItem.Parameters.AddWithValue("cid", companyId);
                using (var reader = await cmdItem.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        RawMaterialList.Add(new SelectListItem { Value = reader["IngridID"].ToString(), Text = reader["IngredientName"].ToString() });
                    }
                }

                // Load Brands - Mocking 'All' since 'BrandName' column seems to be 'NA' mostly
                BrandList.Add(new SelectListItem { Value = "NA", Text = "NA" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading dropdowns");
            }
        }

        private async Task LoadReportData()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch Store Name
                StoreName = await GetStoreNameAsync() ?? "CENTRAL STORE";
                ReportHeaderInfo = $"Store : {StoreName} - Kitchen Purchase Report from {FromDate:dd/MM/yyyy} to {ToDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";

                var sql = new StringBuilder();
                sql.Append(@"
                    SELECT 
                        sub.""CompanyName"",
                        i.""IngredientName"",
                        'NA' as BrandName,
                        COALESCE(s.companyname, 'Unknown') as SupplierName,
                        h.""BillDate"",
                        t.""Qty"",
                        t.""Amount""::numeric / NULLIF(t.""Qty""::numeric, 0) as Rate,
                        COALESCE(pm.paymentmode, 'Credit') as Payment
                    FROM public.tblkitchenpurchase_prodcntrl h
                    JOIN public.tbltranskitchenpurchase_prodcntrl t ON h.""purchaseId"" = t.""PurchaseId""
                    JOIN public.tblingridents i ON t.""IngredientId"" = i.""IngridID""
                    LEFT JOIN public.tblcontactmaster s ON h.""SupplierId"" = s.contactid
                    LEFT JOIN public.tblsubcompany sub ON h.""CompanyId"" = sub.""CompanyId""
                    LEFT JOIN public.tblpaymentmode pm ON h.""Paymode"" = pm.paymentid
                    WHERE h.""Status"" = 'Active' 
                ");

                // Apply Filters
                if (!string.IsNullOrEmpty(SelectedCompany) && SelectedCompany != "All")
                {
                    sql.Append(@" AND h.""CompanyId"" = @SelectedCompany::uuid");
                }
                else
                {
                   // If "All" is selected or empty, we generally still restrict to accessible companies.
                   // But if the dropdown contains other companies and the user is allowed to see them, we don't restrict further than the query allows.
                   // However, for safety, usually we filter by current CompanyId unless it's a special multi-tenant view.
                   // Given the screenshot allows selecting Company, it implies cross-company view is possible or valid for the user.
                   // We'll trust SelectedCompany if provided, otherwise filter by logged in CompanyId if not "All".
                   
                   // If specifically "All", we might want to show all companies data? 
                   // Let's assume default behavior is current company if not selected.
                   if (string.IsNullOrEmpty(SelectedCompany))
                   {
                        sql.Append(@" AND h.""CompanyId"" = @CurrentCompanyId");
                   }
                }

                if (!string.IsNullOrEmpty(SelectedSupplier) && SelectedSupplier != "All")
                {
                    sql.Append(@" AND h.""SupplierId"" = @SelectedSupplier::integer");
                }

                if (!string.IsNullOrEmpty(SelectedRawMaterial) && SelectedRawMaterial != "All")
                {
                    sql.Append(@" AND t.""IngredientId"" = @SelectedRawMaterial::integer");
                }

                // Date Filter
                sql.Append(@" AND h.""BillDate""::date >= @FromDate AND h.""BillDate""::date <= @ToDate");

                // Search Text (Optional - searching in Ingredient or Supplier)
                if (!string.IsNullOrEmpty(SearchText))
                {
                    sql.Append(@" AND (i.""IngredientName"" ILIKE @SearchText OR s.companyname ILIKE @SearchText)");
                }

                sql.Append(" ORDER BY h.\"BillDate\" DESC");

                await using var cmd = new NpgsqlCommand(sql.ToString(), con);
                
                // Parameters
                if (!string.IsNullOrEmpty(SelectedCompany) && SelectedCompany != "All")
                    cmd.Parameters.AddWithValue("@SelectedCompany", SelectedCompany);
                else if (string.IsNullOrEmpty(SelectedCompany))
                     cmd.Parameters.AddWithValue("@CurrentCompanyId", companyId);

                if (!string.IsNullOrEmpty(SelectedSupplier) && SelectedSupplier != "All")
                    cmd.Parameters.AddWithValue("@SelectedSupplier", int.Parse(SelectedSupplier));

                if (!string.IsNullOrEmpty(SelectedRawMaterial) && SelectedRawMaterial != "All")
                    cmd.Parameters.AddWithValue("@SelectedRawMaterial", int.Parse(SelectedRawMaterial));

                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);

                if (!string.IsNullOrEmpty(SearchText))
                    cmd.Parameters.AddWithValue("@SearchText", $"%{SearchText}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ReportList.Add(new KitchenPurchaseReportItem
                    {
                        CompanyName = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        IngredientName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        BrandName = reader.IsDBNull(2) ? "NA" : reader.GetString(2),
                        SupplierName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        BillDate = reader.IsDBNull(4) ? DateTime.MinValue : reader.GetDateTime(4),
                        Qty = reader.IsDBNull(5) ? 0 : reader.GetDecimal(5),
                        Rate = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6),
                        Payment = reader.IsDBNull(7) ? "Credit" : reader.GetString(7)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading report data");
            }
        }

        private async Task<string> GetStoreNameAsync()
        {
            var tenantIdClaim = User.FindFirst("TenantId");
            if (tenantIdClaim == null || !Guid.TryParse(tenantIdClaim.Value, out Guid tenantId))
                return null;

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            
            // Logic: tblbranchmaster (TenantId) -> tblproduction (ProductionId) -> tblstore (StoreId) -> StoreName
            string sql = @"
                SELECT s.storename 
                FROM tblbranchmaster b
                JOIN tblproduction p ON b.productionid = p.productionid
                JOIN tblstore s ON p.storeid = s.storeid
                WHERE b.""TenantId"" = @tid";
                
            using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@tid", tenantId);
            
            var result = await cmd.ExecuteScalarAsync();
            return result?.ToString();
        }
    }
}
