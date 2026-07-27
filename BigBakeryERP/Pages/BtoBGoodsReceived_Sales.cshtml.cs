using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class BtoBReceivedMasterSales
    {
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string FromBranch { get; set; }
        public string RequestNo { get; set; }
        public string Status { get; set; }
    }

    public class BtoBGoodsReceivedSalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BtoBGoodsReceivedSalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty(SupportsGet = true)] public string SearchDcNo { get; set; }
        [BindProperty(SupportsGet = true)] public DateTime FilterDate { get; set; } = DateTime.Now;

        public List<BtoBReceivedMasterSales> PendingTransfers { get; set; } = new();

        public BtoBGoodsReceivedSalesModel(IConfiguration configuration, ILogger<BtoBGoodsReceivedSalesModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            await LoadReceivedList();
            return Page();
        }

        public async Task<IActionResult> OnPostSearchAsync()
        {
            await LoadReceivedList();
            return Page();
        }

        private async Task LoadReceivedList()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return;

            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT t.dc_no, t.dc_date, b.""BranchName"", t.requestno, t.status
                    FROM public.tblbranchtobranchtransfer t
                    JOIN public.tblbranchmaster b ON t.""TenantId"" = b.""TenantId""
                    WHERE t.""CompanyId"" = @Cid AND t.target_tenantid = @Tid
                      AND t.status IN ('Dispatched', 'Received')
                      AND t.dc_date::date = @Date";

                if (!string.IsNullOrEmpty(SearchDcNo)) sql += " AND t.dc_no ILIKE @Dc";
                sql += " ORDER BY t.dc_date DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                cmd.Parameters.AddWithValue("@Tid", tenantId);
                cmd.Parameters.AddWithValue("@Date", FilterDate.Date);
                if (!string.IsNullOrEmpty(SearchDcNo)) cmd.Parameters.AddWithValue("@Dc", "%" + SearchDcNo + "%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) {
                    PendingTransfers.Add(new BtoBReceivedMasterSales {
                        DcNo = reader.GetString(0),
                        DcDate = reader.GetDateTime(1),
                        FromBranch = reader.GetString(2),
                        RequestNo = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        Status = reader.GetString(4)
                    });
                }
            } catch (Exception ex) { _logger.LogError(ex, "Error loading BtoB transfer list"); }
        }

        public async Task<JsonResult> OnGetTransferDetailsAsync(string dcNo)
        {
            var items = new List<object>();
            var companyId = GetCompanyId();
            if (string.IsNullOrEmpty(dcNo)) return new JsonResult(items);

            try {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        COALESCE(c.category, c2.category, 'Unknown') as category, 
                        COALESCE(i.itemname, 'Unknown Item') as itemname, 
                        ts.received_qty
                    FROM public.tbltransbranchtobranchtransfer ts
                    LEFT JOIN public.tblitems i ON ts.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON ts.categoryid = c.categoryid AND c.""CompanyId"" = ts.""CompanyId""
                    LEFT JOIN public.tblcategory c2 ON i.categoryid = c2.categoryid AND c2.""CompanyId"" = ts.""CompanyId""
                    WHERE ts.dc_no = @DcNo AND ts.""CompanyId"" = @Cid";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) {
                    items.Add(new {
                        category = reader.GetString(0),
                        itemName = reader.GetString(1),
                        transferQty = reader.GetDecimal(2)
                    });
                }
            } catch (Exception ex) { _logger.LogError(ex, "Error loading transfer details"); }
            return new JsonResult(items);
        }

        public async Task<IActionResult> OnPostGoToEntry(string dcNo)
        {
            if (string.IsNullOrEmpty(dcNo)) return Page();
            TempData["SecureDcNo"] = dcNo;
            await Task.CompletedTask;
            return RedirectToPage("/BtoBGoodsReceivedEntrySales");
        }
    }
}
