using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System.Security.Claims;
using System.Text.Json;

namespace BigBakeryERP.Pages
{
    public class OrderItemDetailDto
    {
        public string ItemName { get; set; }
        public decimal Qty { get; set; }
    }

    public class OrderWiseProductionRow
    {
        public string OrderNo { get; set; }
        public List<OrderItemDetailDto> ItemDetails { get; set; } = new();
        public string BookNo { get; set; }
        public string Branch { get; set; }
        public string OrderDate { get; set; }
        public string DeliveryDate { get; set; }
        public string DeliveryTime { get; set; }
        public string DeliveryStatus { get; set; }
    }

    public class OrderWiseProductionReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OrderWiseProductionReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> Branches { get; set; } = new();

        public OrderWiseProductionReportModel(IConfiguration configuration, ILogger<OrderWiseProductionReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/OrderWiseProduction_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchesAsync();
            return Page();
        }

        private async Task LoadBranchesAsync()
        {
            Branches = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            var userTenantId = User.FindFirst("TenantId")?.Value;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                Branches.Add(new SelectListItem { Value = "", Text = "All Branches" });
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName"";";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var tenantIdStr = reader.GetGuid(reader.GetOrdinal("TenantId")).ToString();
                    Branches.Add(new SelectListItem
                    {
                        Value = tenantIdStr,
                        Text = reader.GetString(reader.GetOrdinal("BranchName")),
                        Selected = (!string.IsNullOrEmpty(userTenantId) && userTenantId.Equals(tenantIdStr, StringComparison.OrdinalIgnoreCase))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches.");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] List<string> branchTenantIds,
            [FromForm] List<string> statuses,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate,
            [FromForm] string dateType,
            [FromForm] string reportType)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var rows = new List<object>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Build branch filters
                var branchGuids = new List<Guid>();
                if (branchTenantIds != null)
                {
                    foreach (var id in branchTenantIds)
                    {
                        if (Guid.TryParse(id, out var g)) branchGuids.Add(g);
                    }
                }

                // Base date filtering condition
                string dateFilterSql;
                if (dateType == "OrderDate")
                {
                    dateFilterSql = " AND o.orderdate BETWEEN @FromDate AND @ToDate";
                }
                else
                {
                    dateFilterSql = " AND o.deliverydate BETWEEN @FromDate AND @ToDate";
                }

                // Branch and Status filtering conditions
                string filterSql = "";
                if (branchGuids.Count > 0)
                {
                    filterSql += " AND o.\"TenantId\" = ANY(@BranchTenantIds)";
                }
                if (statuses != null && statuses.Count > 0)
                {
                    filterSql += " AND COALESCE(os.deliverstatus, 'Pending') = ANY(@Statuses)";
                }

                if (reportType == "SummaryWise")
                {
                    var sqlBuilder = new StringBuilder($@"
                        SELECT 
                            'PROD' AS orderno,
                            COALESCE(c1.category, c2.category, c3.category, c4.category, c5.category, NULLIF(t.cattype, ''), 'Uncategorized') as category_name,
                            COALESCE(t.setnarration, '') as item_name,
                            SUM(COALESCE(t.qty, 0.0)) as request_qty
                        FROM tblorder o
                        LEFT JOIN tblordersummary os ON o.orderid = os.orderid
                        LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                        LEFT JOIN tbltransorder t ON o.orderid = t.orderid
                        LEFT JOIN tblcategory c1 ON (CASE WHEN t.categoryid ~ '^[0-9]+$' THEN CAST(t.categoryid AS INTEGER) ELSE NULL END) = c1.categoryid
                        LEFT JOIN tblcategory c2 ON LOWER(TRIM(t.categoryid)) = LOWER(TRIM(c2.category))
                        LEFT JOIN tblitems i ON ((t.flavour IS NOT NULL AND i.itemid = t.flavour) OR LOWER(TRIM(i.itemname)) = LOWER(TRIM(t.setnarration))) AND i.""CompanyId"" = o.""CompanyId""
                        LEFT JOIN tblcategory c3 ON i.categoryid = c3.categoryid
                        LEFT JOIN tblorderitem oi ON t.flavour IS NOT NULL AND oi.flavourid = t.flavour AND oi.""CompanyId"" = o.""CompanyId""
                        LEFT JOIN tblcategory c4 ON oi.categoryid = c4.categoryid
                        LEFT JOIN tblcategory c5 ON LOWER(TRIM(SPLIT_PART(t.setnarration, ' - ', 1))) = LOWER(TRIM(c5.category))
                        WHERE o.""CompanyId"" = @CompanyId
                          AND o.pbranch = 'P'
                          AND (o.iscancel IS NULL OR o.iscancel != 1)
                          {dateFilterSql}
                          {filterSql}
                        GROUP BY COALESCE(c1.category, c2.category, c3.category, c4.category, c5.category, NULLIF(t.cattype, ''), 'Uncategorized'), t.setnarration
                        ORDER BY COALESCE(c1.category, c2.category, c3.category, c4.category, c5.category, NULLIF(t.cattype, ''), 'Uncategorized'), t.setnarration;
                    ");

                    await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                    cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));
                    if (branchGuids.Count > 0) cmd.Parameters.AddWithValue("@BranchTenantIds", branchGuids.ToArray());
                    if (statuses != null && statuses.Count > 0) cmd.Parameters.AddWithValue("@Statuses", statuses.ToArray());

                    await using var summaryReader = await cmd.ExecuteReaderAsync();
                    while (await summaryReader.ReadAsync())
                    {
                        rows.Add(new
                        {
                            orderNo = summaryReader.GetString(0),
                            category = summaryReader.GetString(1),
                            itemName = summaryReader.GetString(2),
                            requestQty = summaryReader.GetDecimal(3)
                        });
                    }
                }
                else if (reportType == "DetailedWise")
                {
                    // Inspect schema to determine available columns
                    bool hasAcceptedDate = false;
                    bool hasCompletedDate = false;
                    bool hasTransitDate = false;
                    bool hasStatusLogTable = false;

                    await using (var schemaCmd = new NpgsqlCommand(@"
                        SELECT column_name 
                        FROM information_schema.columns 
                        WHERE table_name = 'tblordersummary' 
                          AND column_name IN ('accepteddate', 'completeddate', 'transitdate');", con))
                    {
                        await using var schemaReader = await schemaCmd.ExecuteReaderAsync();
                        while (await schemaReader.ReadAsync())
                        {
                            var col = schemaReader.GetString(0).ToLower();
                            if (col == "accepteddate") hasAcceptedDate = true;
                            if (col == "completeddate") hasCompletedDate = true;
                            if (col == "transitdate") hasTransitDate = true;
                        }
                    }

                    await using (var checkCmd = new NpgsqlCommand(@"
                        SELECT EXISTS (
                            SELECT 1 
                            FROM information_schema.tables 
                            WHERE table_name = 'tblorderstatuslog'
                        );", con))
                    {
                        hasStatusLogTable = (bool)(await checkCmd.ExecuteScalarAsync() ?? false);
                    }

                    string acceptedDateExpr = hasStatusLogTable
                        ? "(SELECT MAX(changeddate) FROM tblorderstatuslog WHERE orderid = o.orderid AND status = 'Accept & Assign')"
                        : (hasAcceptedDate ? "os.accepteddate" : "NULL::timestamp");

                    string completedDateExpr = hasStatusLogTable
                        ? "(SELECT MAX(changeddate) FROM tblorderstatuslog WHERE orderid = o.orderid AND status = 'Completed')"
                        : (hasCompletedDate ? "os.completeddate" : "NULL::timestamp");

                    string transitDateExpr = hasStatusLogTable
                        ? "(SELECT MAX(changeddate) FROM tblorderstatuslog WHERE orderid = o.orderid AND status = 'Transit')"
                        : (hasTransitDate ? "os.transitdate" : "NULL::timestamp");

                    var sqlBuilder = new StringBuilder($@"
                        SELECT 
                            COALESCE(os.deliverstatus, 'Pending') as status_name,
                            o.orderno as bill_no,
                            o.bookno,
                            COALESCE(t.setid, 0) as set_no,
                            o.deliverydate,
                            bm.""BranchName"" as branch_name,
                            COALESCE(c1.category, c2.category, c3.category, c4.category, c5.category, NULLIF(t.cattype, ''), 'Uncategorized') as category,
                            COALESCE(t.setnarration, '') as item_name,
                            COALESCE(t.qty, 0.0) as qty,
                            COALESCE(t.unitmrp, 0.0) as rate,
                            COALESCE(t.mrpamount, 0.0) as total,
                            bm.""BranchCode"" as branch_code,
                            o.orderdate as ordered_date,
                            o.ordertime as ordered_time,
                            {acceptedDateExpr} as accepted_date,
                            {completedDateExpr} as completed_date,
                            {transitDateExpr} as transit_date
                        FROM tblorder o
                        LEFT JOIN tblordersummary os ON o.orderid = os.orderid
                        LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                        LEFT JOIN tbltransorder t ON o.orderid = t.orderid
                        LEFT JOIN tblcategory c1 ON (CASE WHEN t.categoryid ~ '^[0-9]+$' THEN CAST(t.categoryid AS INTEGER) ELSE NULL END) = c1.categoryid
                        LEFT JOIN tblcategory c2 ON LOWER(TRIM(t.categoryid)) = LOWER(TRIM(c2.category))
                        LEFT JOIN tblitems i ON ((t.flavour IS NOT NULL AND i.itemid = t.flavour) OR LOWER(TRIM(i.itemname)) = LOWER(TRIM(t.setnarration))) AND i.""CompanyId"" = o.""CompanyId""
                        LEFT JOIN tblcategory c3 ON i.categoryid = c3.categoryid
                        LEFT JOIN tblorderitem oi ON t.flavour IS NOT NULL AND oi.flavourid = t.flavour AND oi.""CompanyId"" = o.""CompanyId""
                        LEFT JOIN tblcategory c4 ON oi.categoryid = c4.categoryid
                        LEFT JOIN tblcategory c5 ON LOWER(TRIM(SPLIT_PART(t.setnarration, ' - ', 1))) = LOWER(TRIM(c5.category))
                        WHERE o.""CompanyId"" = @CompanyId
                          AND o.pbranch = 'P'
                          AND (o.iscancel IS NULL OR o.iscancel != 1)
                          {dateFilterSql}
                          {filterSql}
                        ORDER BY o.deliverydate DESC, o.deliverytime DESC, o.orderno, t.setid;
                    ");

                    await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                    cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));
                    if (branchGuids.Count > 0) cmd.Parameters.AddWithValue("@BranchTenantIds", branchGuids.ToArray());
                    if (statuses != null && statuses.Count > 0) cmd.Parameters.AddWithValue("@Statuses", statuses.ToArray());

                    await using var detailedReader = await cmd.ExecuteReaderAsync();
                    while (await detailedReader.ReadAsync())
                    {
                        DateTime? orderedDateVal = null;
                        if (!detailedReader.IsDBNull(12))
                        {
                            var baseDate = Convert.ToDateTime(detailedReader[12]);
                            var timeStr = detailedReader.IsDBNull(13) ? "" : detailedReader.GetString(13);
                            if (TimeSpan.TryParse(timeStr, out var ts))
                            {
                                orderedDateVal = baseDate.Date.Add(ts);
                            }
                            else if (DateTime.TryParse(timeStr, out var parsedTime))
                            {
                                orderedDateVal = baseDate.Date.Add(parsedTime.TimeOfDay);
                            }
                            else
                            {
                                orderedDateVal = baseDate;
                            }
                        }

                        rows.Add(new
                        {
                            statusName = detailedReader.GetString(0),
                            billNo = detailedReader.IsDBNull(1) ? "" : detailedReader.GetValue(1).ToString(),
                            bookNo = detailedReader.IsDBNull(2) ? "" : detailedReader.GetString(2),
                            setNo = detailedReader.IsDBNull(3) ? 0 : detailedReader.GetInt32(3),
                            deliveryDate = detailedReader.IsDBNull(4) ? "" : Convert.ToDateTime(detailedReader[4]).ToString("dd/MMM/yyyy"),
                            branchName = detailedReader.IsDBNull(5) ? "" : detailedReader.GetString(5),
                            category = detailedReader.IsDBNull(6) ? "" : detailedReader.GetString(6),
                            itemName = detailedReader.IsDBNull(7) ? "" : detailedReader.GetString(7),
                            qty = detailedReader.GetDecimal(8),
                            rate = detailedReader.GetDecimal(9),
                            total = detailedReader.GetDecimal(10),
                            branchCode = detailedReader.IsDBNull(11) ? "" : detailedReader.GetString(11),
                            orderedDate = orderedDateVal?.ToString("yyyy-MM-ddTHH:mm:ss"),
                            acceptedDate = detailedReader.IsDBNull(14) ? null : (DateTime?)Convert.ToDateTime(detailedReader[14]),
                            completedDate = detailedReader.IsDBNull(15) ? null : (DateTime?)Convert.ToDateTime(detailedReader[15]),
                            transitDate = detailedReader.IsDBNull(16) ? null : (DateTime?)Convert.ToDateTime(detailedReader[16])
                        });
                    }
                }
                else
                {
                    // Order Wise (Default)
                    var sqlBuilder = new StringBuilder($@"
                        SELECT 
                            o.orderno,
                            COALESCE(json_agg(json_build_object('ItemName', COALESCE(t.setnarration, ''), 'Qty', COALESCE(t.qty, 0.0))) FILTER (WHERE t.setnarration IS NOT NULL), '[]'::json) as item_details,
                            o.bookno,
                            bm.""BranchName"" as branch_name,
                            o.orderdate,
                            o.deliverydate,
                            o.deliverytime,
                            COALESCE(os.deliverstatus, 'Pending') as delivery_status
                        FROM tblorder o
                        LEFT JOIN tblordersummary os ON o.orderid = os.orderid
                        LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                        LEFT JOIN tbltransorder t ON o.orderid = t.orderid
                        WHERE o.""CompanyId"" = @CompanyId
                          AND o.pbranch = 'P'
                          AND (o.iscancel IS NULL OR o.iscancel != 1)
                          {dateFilterSql}
                          {filterSql}
                        GROUP BY o.orderid, o.orderno, o.bookno, bm.""BranchName"", o.orderdate, o.deliverydate, o.deliverytime, os.deliverstatus
                        ORDER BY o.deliverydate DESC, o.deliverytime DESC;
                    ");

                    await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                    cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));
                    if (branchGuids.Count > 0) cmd.Parameters.AddWithValue("@BranchTenantIds", branchGuids.ToArray());
                    if (statuses != null && statuses.Count > 0) cmd.Parameters.AddWithValue("@Statuses", statuses.ToArray());

                    await using var orderWiseReader = await cmd.ExecuteReaderAsync();
                    while (await orderWiseReader.ReadAsync())
                    {
                        var itemsJson = orderWiseReader.IsDBNull(1) ? "[]" : orderWiseReader.GetValue(1).ToString();
                        var items = JsonSerializer.Deserialize<List<OrderItemDetailDto>>(itemsJson) ?? new List<OrderItemDetailDto>();

                        rows.Add(new OrderWiseProductionRow
                        {
                            OrderNo = orderWiseReader.IsDBNull(0) ? "" : orderWiseReader.GetValue(0).ToString(),
                            ItemDetails = items,
                            BookNo = orderWiseReader.IsDBNull(2) ? "" : orderWiseReader.GetString(2),
                            Branch = orderWiseReader.IsDBNull(3) ? "" : orderWiseReader.GetString(3),
                            OrderDate = orderWiseReader.IsDBNull(4) ? "" : Convert.ToDateTime(orderWiseReader[4]).ToString("dd/MMM/yyyy"),
                            DeliveryDate = orderWiseReader.IsDBNull(5) ? "" : Convert.ToDateTime(orderWiseReader[5]).ToString("dd/MMM/yyyy"),
                            DeliveryTime = orderWiseReader.IsDBNull(6) ? "" : orderWiseReader.GetString(6),
                            DeliveryStatus = orderWiseReader.IsDBNull(7) ? "" : orderWiseReader.GetString(7)
                        });
                    }
                }

                return new JsonResult(new { success = true, rows = rows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Order Wise Production Report.");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }
}
