using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class ShopReceivedHeaderModel
    {
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string TransferredTo { get; set; }
        public string SourceName { get; set; }
        public string SourceType { get; set; } // Production or Icing
        public string BranchReqNo { get; set; }
        public string Status { get; set; }
    }

    public class GoodsReceived_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<GoodsReceived_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        [BindProperty(SupportsGet = true)]
        public string SelectedStatus { get; set; } = "All";

        [BindProperty(SupportsGet = true)]
        public string SelectedSource { get; set; } = "All";

        [BindProperty(SupportsGet = true)]
        public Guid? BranchId { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Now;

        public bool IsAdmin { get; set; }
        public List<SelectListItem> BranchList { get; set; } = new();
        public List<ShopReceivedHeaderModel> DcList { get; set; } = new();

        public GoodsReceived_ReportModel(IConfiguration configuration, ILogger<GoodsReceived_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/GoodsReceived_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchList();
            await LoadTransfersList();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/GoodsReceived_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchList();
            await LoadTransfersList();
            return Page();
        }

        private async Task LoadBranchList()
        {
            BranchList = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            if (IsAdmin)
            {
                BranchList.Add(new SelectListItem { Value = "", Text = "All Branches" });
            }

            var userTenantId = User.FindFirst("TenantId")?.Value;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql;
                if (IsAdmin)
                {
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"CompanyId\" = @CompanyId ORDER BY \"BranchName\"";
                }
                else
                {
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"TenantId\" = @TenantId AND \"CompanyId\" = @CompanyId";
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (!IsAdmin && !string.IsNullOrEmpty(userTenantId) && Guid.TryParse(userTenantId, out Guid tid))
                {
                    cmd.Parameters.AddWithValue("@TenantId", tid);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var item = new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    };

                    if (!IsAdmin)
                    {
                        item.Selected = true;
                        BranchId = reader.GetGuid(0);
                    }

                    BranchList.Add(item);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branch list");
            }
        }

        private async Task LoadTransfersList()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            if (!IsAdmin)
            {
                var userTenantId = User.FindFirst("TenantId")?.Value;
                if (Guid.TryParse(userTenantId, out Guid tid))
                {
                    BranchId = tid;
                }
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        g.dc_no, 
                        g.dc_date, 
                        COALESCE(b.""BranchName"", g.branchcode, 'Unknown Shop') AS branchname, 
                        g.requestno, 
                        g.status,
                        g.transferby,
                        COALESCE(p.productionname, ic.icingname, CASE WHEN g.transferby = 'I' THEN 'Icing Unit' ELSE 'Production Unit' END) AS sourcename
                    FROM public.tblgoodstransfer g
                    LEFT JOIN public.tblbranchmaster b ON g.""TenantId"" = b.""TenantId""
                    LEFT JOIN public.tblproduction p ON g.productionid = p.productionid
                    LEFT JOIN public.tblicing ic ON g.productionid = ic.icingid
                    WHERE g.""CompanyId"" = @CompanyId
                      AND g.dispatched = true
                      AND CAST(g.dc_date AS TIMESTAMP) >= @FromDate 
                      AND CAST(g.dc_date AS TIMESTAMP) <= @ToDate");

                if (BranchId.HasValue && BranchId.Value != Guid.Empty)
                {
                    sqlBuilder.Append(" AND g.\"TenantId\" = @BranchId");
                }

                if (!string.IsNullOrEmpty(SelectedSource) && SelectedSource != "All")
                {
                    if (SelectedSource == "Icing")
                    {
                        sqlBuilder.Append(" AND (g.transferby = 'I' OR ic.icingid IS NOT NULL)");
                    }
                    else if (SelectedSource == "Production")
                    {
                        sqlBuilder.Append(" AND ((g.transferby = 'P' OR g.transferby IS NULL) AND ic.icingid IS NULL)");
                    }
                }

                if (!string.IsNullOrEmpty(SelectedStatus) && SelectedStatus != "All")
                {
                    sqlBuilder.Append(" AND g.status = @Status");
                }

                sqlBuilder.Append(" ORDER BY g.dc_no DESC");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date.AddDays(1).AddSeconds(-1));

                if (BranchId.HasValue && BranchId.Value != Guid.Empty)
                {
                    cmd.Parameters.AddWithValue("@BranchId", BranchId.Value);
                }

                if (!string.IsNullOrEmpty(SelectedStatus) && SelectedStatus != "All")
                {
                    cmd.Parameters.AddWithValue("@Status", SelectedStatus);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    DateTime dcDateValue = DateTime.MinValue;
                    if (!reader.IsDBNull(1))
                    {
                        var rawDate = reader.GetValue(1);
                        if (rawDate is DateTime dt)
                        {
                            dcDateValue = dt;
                        }
                        else if (rawDate != null)
                        {
                            DateTime.TryParse(rawDate.ToString(), out dcDateValue);
                        }
                    }

                    string transferByCode = reader.IsDBNull(5) ? "P" : reader.GetString(5);
                    string sourceType = transferByCode == "I" ? "Icing" : "Production";

                    DcList.Add(new ShopReceivedHeaderModel
                    {
                        DcNo = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        DcDate = dcDateValue,
                        TransferredTo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        BranchReqNo = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        Status = reader.IsDBNull(4) ? "Pending" : reader.GetString(4),
                        SourceType = sourceType,
                        SourceName = reader.IsDBNull(6) ? sourceType : reader.GetString(6)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading Shop Received transfers list");
            }
        }

        public async Task<JsonResult> OnGetDCDetailsAsync(string dcNo)
        {
            _logger.LogInformation("OnGetDCDetailsAsync called for DC: {DcNo}", dcNo);
            var items = new List<object>();
            var header = new { branchCode = "", dcDate = "", branchReqNo = "", status = "", dcNo = dcNo, sourceName = "" };
            var companyId = GetCompanyId();

            if (string.IsNullOrEmpty(dcNo) || companyId == Guid.Empty)
                return new JsonResult(new { header, items });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Header Info
                const string headerSql = @"
                    SELECT 
                        COALESCE(b.""BranchName"", g.branchcode) AS branchname, 
                        g.dc_date, 
                        g.requestno, 
                        g.status,
                        COALESCE(p.productionname, ic.icingname, CASE WHEN g.transferby = 'I' THEN 'Icing Unit' ELSE 'Production Unit' END) AS sourcename
                    FROM public.tblgoodstransfer g
                    LEFT JOIN public.tblbranchmaster b ON g.""TenantId"" = b.""TenantId""
                    LEFT JOIN public.tblproduction p ON g.productionid = p.productionid
                    LEFT JOIN public.tblicing ic ON g.productionid = ic.icingid
                    WHERE g.dc_no = @DcNo AND g.""CompanyId"" = @CompanyId
                    LIMIT 1";

                await using (var cmdHead = new NpgsqlCommand(headerSql, con))
                {
                    cmdHead.Parameters.AddWithValue("@DcNo", dcNo);
                    cmdHead.Parameters.AddWithValue("@CompanyId", companyId);
                    await using (var readerHead = await cmdHead.ExecuteReaderAsync())
                    {
                        if (await readerHead.ReadAsync())
                        {
                            header = new
                            {
                                branchCode = readerHead.IsDBNull(0) ? "" : readerHead.GetString(0),
                                dcDate = readerHead.IsDBNull(1) ? "" : readerHead.GetString(1),
                                branchReqNo = readerHead.IsDBNull(2) ? "" : readerHead.GetString(2),
                                status = readerHead.IsDBNull(3) ? "Pending" : readerHead.GetString(3),
                                dcNo = dcNo,
                                sourceName = readerHead.IsDBNull(4) ? "" : readerHead.GetString(4)
                            };
                        }
                    }
                }

                // 2. Fetch Items
                const string sql = @"
                    SELECT 
                        c.category, 
                        i.itemname, 
                        COALESCE(CAST(NULLIF(t.order_qty::varchar, '') AS NUMERIC), 0) as order_qty,
                        COALESCE(CAST(NULLIF(t.received_qty::varchar, '') AS NUMERIC), 0) as sent_qty,
                        COALESCE(CAST(NULLIF(r.damage_qty::varchar, '') AS NUMERIC), 0) as damage_qty,
                        COALESCE(CAST(NULLIF(r.missing_qty::varchar, '') AS NUMERIC), 0) as missing_qty
                    FROM public.tbltransgoodstransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblgoodstransfer h ON t.dc_no = h.dc_no AND t.""CompanyId"" = h.""CompanyId""
                    LEFT JOIN public.tbltransgoodreceived r ON t.dc_no = r.dc_no AND t.itemid = r.itemid
                    LEFT JOIN public.tblgoodreceived gr ON r.dc_no = gr.dc_no AND r.""TenantId"" = gr.""TenantId"" AND gr.""CompanyId"" = t.""CompanyId""
                    WHERE t.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId
                    ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        item = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        orderQty = reader.GetDecimal(2),
                        sentQty = reader.GetDecimal(3),
                        damageQty = reader.GetDecimal(4),
                        missingQty = reader.GetDecimal(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching DC details for {DcNo}", dcNo);
            }

            return new JsonResult(new { header, items });
        }

        public async Task<IActionResult> OnGetExportRowAsync(string dcNo)
        {
            var companyId = GetCompanyId();
            if (string.IsNullOrEmpty(dcNo) || companyId == Guid.Empty)
            {
                return BadRequest("Invalid DC No");
            }

            var csv = new StringBuilder();
            csv.AppendLine("Category,Item,Order Qty,Sent Qty,Damage Qty,Missing Qty");

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        c.category, 
                        i.itemname, 
                        COALESCE(CAST(NULLIF(t.order_qty::varchar, '') AS NUMERIC), 0) as order_qty,
                        COALESCE(CAST(NULLIF(t.received_qty::varchar, '') AS NUMERIC), 0) as sent_qty,
                        COALESCE(CAST(NULLIF(r.damage_qty::varchar, '') AS NUMERIC), 0) as damage_qty,
                        COALESCE(CAST(NULLIF(r.missing_qty::varchar, '') AS NUMERIC), 0) as missing_qty
                    FROM public.tbltransgoodstransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblgoodstransfer h ON t.dc_no = h.dc_no AND t.""CompanyId"" = h.""CompanyId""
                    LEFT JOIN public.tbltransgoodreceived r ON t.dc_no = r.dc_no AND t.itemid = r.itemid
                    LEFT JOIN public.tblgoodreceived gr ON r.dc_no = gr.dc_no AND r.""TenantId"" = gr.""TenantId"" AND gr.""CompanyId"" = t.""CompanyId""
                    WHERE t.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId
                    ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string category = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    string item = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    decimal orderQty = reader.GetDecimal(2);
                    decimal sentQty = reader.GetDecimal(3);
                    decimal damageQty = reader.GetDecimal(4);
                    decimal missingQty = reader.GetDecimal(5);

                    csv.AppendLine($"{EscapeCsv(category)},{EscapeCsv(item)},{orderQty:0.0000},{sentQty:0.0000},{damageQty:0.0000},{missingQty:0.0000}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting DC {DcNo}", dcNo);
            }

            var fileName = $"DC_{dcNo}_Details.csv";
            return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", fileName);
        }

        private string EscapeCsv(string field)
        {
            if (string.IsNullOrEmpty(field)) return "";
            if (field.Contains(",") || field.Contains("\"") || field.Contains("\n"))
            {
                return $"\"{field.Replace("\"", "\"\"")}\"";
            }
            return field;
        }
    }
}
