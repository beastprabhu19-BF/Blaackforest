using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class VendorSalesSummaryProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorSalesSummaryProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public VendorSalesSummaryProductionModel(
            IConfiguration configuration, 
            ILogger<VendorSalesSummaryProductionModel> logger, 
            ITenantAccessor tenantAccessor, 
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<SelectListItem> Branches { get; set; } = new();
        public List<SelectListItem> Vendors { get; set; } = new();
        public List<SelectListItem> Categories { get; set; } = new();
        public List<SelectListItem> Items { get; set; } = new();
        public string DebugInfo { get; set; } = "";

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/VendorSalesSummary_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadFiltersAsync();
            return Page();
        }

        private async Task LoadFiltersAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                DebugInfo = "⚠️ Company Context Missing!";
                _logger.LogWarning("LoadFilters: CompanyId is Guid.Empty");
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Load Branches
                var branchSql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""CompanyId"" = @Cid ORDER BY ""BranchName""";
                await using (var cmd = new NpgsqlCommand(branchSql, con))
                {
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        Branches.Add(new SelectListItem 
                        { 
                            Value = rdr.GetGuid(0).ToString(), 
                            Text = rdr.GetString(1) 
                        });
                    }
                }

                // Load Vendors
                var vendorSql = @"SELECT contactid, COALESCE(companyname, customername) as name 
                                  FROM tblcontactmaster 
                                  WHERE ""CompanyId"" = @Cid AND contacttypeid = 3 AND isactive = 'Y'
                                  ORDER BY name";
                await using (var cmd = new NpgsqlCommand(vendorSql, con))
                {
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        Vendors.Add(new SelectListItem 
                        { 
                            Value = rdr.GetInt32(0).ToString(), 
                            Text = rdr.GetString(1) 
                        });
                    }
                }

                // Load Categories
                var catSql = @"SELECT categoryid, category FROM tblcategory WHERE ""CompanyId"" = @Cid ORDER BY category";
                await using (var cmd = new NpgsqlCommand(catSql, con))
                {
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        Categories.Add(new SelectListItem 
                        { 
                            Value = rdr.GetInt32(0).ToString(), 
                            Text = rdr.GetString(1) 
                        });
                    }
                }

                // Load Items
                var itemSql = @"SELECT itemid, itemname FROM tblitems WHERE ""CompanyId"" = @Cid ORDER BY itemname";
                await using (var cmd = new NpgsqlCommand(itemSql, con))
                {
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        Items.Add(new SelectListItem 
                        { 
                            Value = rdr.GetInt32(0).ToString(), 
                            Text = rdr.GetString(1) 
                        });
                    }
                }

                DebugInfo = $"✓ Loaded: {Vendors.Count} vendors, {Items.Count} items, {Categories.Count} categories";
                _logger.LogInformation("Filters loaded successfully: {VendorCount} vendors, {ItemCount} items", Vendors.Count, Items.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading report filters");
                DebugInfo = $"❌ Error: {ex.Message}";
            }
        }

        public async Task<JsonResult> OnGetReportDataAsync(
            DateTime fromDate, 
            DateTime toDate, 
            Guid? branchId, 
            int? vendorId, 
            int? itemId, 
            int? catId, 
            string billNo, 
            decimal? minAmt, 
            decimal? maxAmt)
        {
            var companyId = GetCompanyId();
            
            if (companyId == Guid.Empty)
            {
                _logger.LogWarning("OnGetReportDataAsync: CompanyId is Empty");
                return new JsonResult(new { success = false, message = "Session expired. Please login again." });
            }

            _logger.LogInformation("Fetching Vendor Sales Report: Company={Cid}, From={From}, To={To}, Vendor={Vid}, Item={Iid}, Cat={Cid}", 
                companyId, fromDate, toDate, vendorId, itemId, catId);

            var results = new List<object>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // First, check if ANY vendor sales exist for this company
                var checkSql = "SELECT COUNT(*) FROM tblvendorsales WHERE \"CompanyId\" = @CompanyId";
                await using (var checkCmd = new NpgsqlCommand(checkSql, con))
                {
                    checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var totalCount = await checkCmd.ExecuteScalarAsync();
                    _logger.LogInformation("Total vendor sales in database for company: {Count}", totalCount);
                }

                // Check with date filter
                var dateCheckSql = "SELECT COUNT(*) FROM tblvendorsales WHERE \"CompanyId\" = @CompanyId AND billdate >= @From AND billdate <= @To";
                await using (var dateCmd = new NpgsqlCommand(dateCheckSql, con))
                {
                    dateCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    dateCmd.Parameters.AddWithValue("@From", fromDate.Date);
                    dateCmd.Parameters.AddWithValue("@To", toDate.Date.AddDays(1).AddSeconds(-1));
                    var dateCount = await dateCmd.ExecuteScalarAsync();
                    _logger.LogInformation("Vendor sales in date range {From} to {To}: {Count}", fromDate, toDate, dateCount);
                }

                // Build SQL query
                var sql = @"
                    SELECT 
                        COALESCE(cm.companyname, cm.customername) as vendor_name,
                        cm.contactid::text as vendor_code,
                        vs.billno,
                        TO_CHAR(vs.billdate, 'DD-MM-YYYY') as bill_date,
                        i.itemname,
                        COALESCE(cat.category, 'N/A') as category,
                        ts.quantity,
                        ts.unitprice,
                        ts.amount as gross,
                        0 as discount,
                        COALESCE(ts.tax, 0) as tax,
                        (ts.amount + COALESCE(ts.tax, 0)) as net
                    FROM tbltransvendorsales ts
                    INNER JOIN tblvendorsales vs ON ts.salesid = vs.salesid
                    INNER JOIN tblcontactmaster cm ON vs.vendorid = cm.contactid
                    INNER JOIN tblitems i ON ts.itemid = i.itemid
                    LEFT JOIN tblcategory cat ON i.categoryid = cat.categoryid
                    WHERE vs.""CompanyId"" = @CompanyId
                        AND vs.billdate >= @FromDate
                        AND vs.billdate <= @ToDate";

                // Add optional filters
                if (branchId.HasValue)
                    sql += " AND vs.\"TenantId\" = @BranchId";
                if (vendorId.HasValue)
                    sql += " AND vs.vendorid = @VendorId";
                if (itemId.HasValue)
                    sql += " AND ts.itemid = @ItemId";
                if (catId.HasValue)
                    sql += " AND i.categoryid = @CategoryId";
                if (!string.IsNullOrWhiteSpace(billNo))
                    sql += " AND vs.billno ILIKE @BillNo";

                sql += " ORDER BY vs.billdate DESC, vs.billno";

                // Log the complete SQL and parameters
                _logger.LogInformation("Executing SQL: {Sql}", sql);
                _logger.LogInformation("Parameters: CompanyId={Cid}, FromDate={From}, ToDate={To}, VendorId={Vid}, ItemId={Iid}, CategoryId={Cid}, BillNo={Bill}", 
                    companyId, fromDate.Date, toDate.Date.AddDays(1).AddSeconds(-1), vendorId, itemId, catId, billNo);

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

                if (branchId.HasValue)
                    cmd.Parameters.AddWithValue("@BranchId", branchId.Value);
                if (vendorId.HasValue)
                    cmd.Parameters.AddWithValue("@VendorId", vendorId.Value);
                if (itemId.HasValue)
                    cmd.Parameters.AddWithValue("@ItemId", itemId.Value);
                if (catId.HasValue)
                    cmd.Parameters.AddWithValue("@CategoryId", catId.Value);
                if (!string.IsNullOrWhiteSpace(billNo))
                    cmd.Parameters.AddWithValue("@BillNo", $"%{billNo}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                
                int rowCount = 0;
                while (await reader.ReadAsync())
                {
                    var netAmount = reader.IsDBNull(11) ? 0m : reader.GetDecimal(11);
                    
                    // Apply amount filters
                    if (minAmt.HasValue && netAmount < minAmt.Value) continue;
                    if (maxAmt.HasValue && netAmount > maxAmt.Value) continue;

                    results.Add(new
                    {
                        vendorName = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        vendorCode = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        billNo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        billDate = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        itemName = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        categoryName = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        qty = reader.IsDBNull(6) ? 0m : reader.GetDecimal(6),
                        rate = reader.IsDBNull(7) ? 0m : reader.GetDecimal(7),
                        gross = reader.IsDBNull(8) ? 0m : reader.GetDecimal(8),
                        discount = reader.IsDBNull(9) ? 0m : reader.GetDecimal(9),
                        tax = reader.IsDBNull(10) ? 0m : reader.GetDecimal(10),
                        net = netAmount
                    });
                    
                    rowCount++;
                }

                _logger.LogInformation("Report generated successfully with {RowCount} rows (after amount filters)", rowCount);
                
                if (rowCount == 0)
                {
                    _logger.LogWarning("No data returned. Check if: 1) Vendor sales exist in date range, 2) Joins are successful, 3) Filters are too restrictive");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating vendor sales report");
                return new JsonResult(new { success = false, message = $"Error: {ex.Message}" });
            }

            return new JsonResult(results);
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
    }
}
