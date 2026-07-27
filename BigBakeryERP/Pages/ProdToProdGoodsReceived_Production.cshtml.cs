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

namespace BigBakeryERP.Pages
{
    public class ProdToProdReceivedMasterModel
    {
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string FromProductionName { get; set; } 
        public string SentBy { get; set; }    
        public string Status { get; set; }
    }

    public class ProdToProdGoodsReceivedProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProdToProdGoodsReceivedProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedDC { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        public List<SelectListItem> DcList { get; set; } = new();
        public List<ProdToProdReceivedMasterModel> ReceivedList { get; set; } = new();

        public ProdToProdGoodsReceivedProductionModel(IConfiguration configuration, ILogger<ProdToProdGoodsReceivedProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        private async Task<Guid?> GetUserProductionId()
        {
             var tenantId = _tenantAccessor.Current?.Id;
             if (tenantId == null) return null;

             try {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                var sql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@tid", tenantId);
                var res = await cmd.ExecuteScalarAsync();
                if (res != null && res != DBNull.Value) return (Guid)res;
             }
             catch(Exception ex) { _logger.LogError(ex, "Error getting user production ID"); }
             return null;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/ProdToProdGoodsReceived_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = true; // Temporary allow or map to permission CanAddAsync(User, "/ProdToProdGoodsReceived_Production");

            var userProductionId = await GetUserProductionId();
            if (userProductionId.HasValue)
            {
                await LoadDcDropdown(userProductionId.Value);
                await LoadReceivedList(userProductionId.Value);
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            CanAdd = true;

            var userProductionId = await GetUserProductionId();
            if (userProductionId.HasValue)
            {
                await LoadDcDropdown(userProductionId.Value);
                await LoadReceivedList(userProductionId.Value);
            }
            return Page();
        }

        private async Task LoadDcDropdown(Guid userProductionId)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT dc_no FROM (
                        SELECT DISTINCT dc_no FROM public.tblproductiontransfer 
                        WHERE ""CompanyId"" = @CompanyId 
                          AND dc_date::date = @FromDate 
                          AND status = 'Dispatched'
                          AND to_productionid = @ProductionId
                        UNION ALL
                        SELECT DISTINCT transferid::text AS dc_no FROM public.tblproductionproductiontransfer 
                        WHERE ""CompanyId"" = @CompanyId 
                          AND transferdate::date = @FromDate 
                          AND status = 'Dispatched'
                          AND toproductionid = @ProductionId
                    ) as combined
                    ORDER BY dc_no DESC";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ProductionId", userProductionId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string dc = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    if (!string.IsNullOrEmpty(dc)) DcList.Add(new SelectListItem { Value = dc, Text = dc });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading DC dropdown"); }
        }

        private async Task LoadReceivedList(Guid userProductionId)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT dc_no, dc_date, from_production_name, sent_by, status
                    FROM (
                        SELECT 
                            t.dc_no,          
                            t.dc_date,        
                            t.from_production_name,      
                            t.sent_by,    
                            t.status          
                        FROM public.tblproductiontransfer t
                        WHERE t.""CompanyId"" = @CompanyId
                          AND t.to_productionid = @ProductionId
                          AND t.dc_date::date = @FromDate
                          AND t.status IN ('Dispatched', 'Received')  
                        
                        UNION ALL
                        
                        SELECT 
                            t.transferid::text AS dc_no,          
                            t.transferdate AS dc_date,        
                            COALESCE(p.productionname, 'Unknown Production') AS from_production_name,      
                            t.transferby AS sent_by,    
                            t.status          
                        FROM public.tblproductionproductiontransfer t
                        LEFT JOIN public.tblproduction p ON t.fromproductionid = p.productionid
                        WHERE t.""CompanyId"" = @CompanyId
                          AND t.toproductionid = @ProductionId
                          AND t.transferdate::date = @FromDate
                          AND t.status IN ('Dispatched', 'Received')
                    ) combined
                    WHERE 1 = 1
                ";

                if (!string.IsNullOrEmpty(SelectedDC))
                {
                    sql += " AND dc_no = @SelectedDC";
                }

                sql += " ORDER BY dc_date DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ProductionId", userProductionId);

                if (!string.IsNullOrEmpty(SelectedDC))
                {
                    cmd.Parameters.AddWithValue("@SelectedDC", SelectedDC);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    DateTime dcDateValue = DateTime.MinValue;
                    if (!reader.IsDBNull(1))
                    {
                        dcDateValue = reader.GetDateTime(1);
                    }

                    ReceivedList.Add(new ProdToProdReceivedMasterModel
                    {
                        DcNo = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        DcDate = dcDateValue,
                        FromProductionName = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        SentBy = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        Status = reader.IsDBNull(4) ? "" : reader.GetString(4)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading received list"); }
        }

        public async Task<JsonResult> OnGetDCDetailsAsync(string dcNo)
        {
            var companyId = GetCompanyId();
            var items = new List<dynamic>();

            if (companyId == Guid.Empty || string.IsNullOrEmpty(dcNo))
            {
                return new JsonResult(items);
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        c.category,
                        i.itemname,
                        t.transfer_qty,
                        g.status
                    FROM public.tbltransproductiontransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblproductiontransfer g ON t.transfer_id = g.transfer_id AND t.""CompanyId"" = g.""CompanyId""
                    WHERE g.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId
                      
                    UNION ALL
                    
                    SELECT 
                        c.category,
                        i.itemname,
                        t.transfer_qty,
                        g.status
                    FROM public.tbltransproductionproductiontransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblproductionproductiontransfer g ON t.transferid = g.transferid AND t.""CompanyId"" = g.""CompanyId""
                    WHERE g.transferid::text = @DcNo 
                      AND t.""CompanyId"" = @CompanyId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        itemname = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        qty = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                        status = reader.IsDBNull(3) ? "" : reader.GetString(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading DC details for DC: {DcNo}", dcNo);
            }

            return new JsonResult(items);
        }

        public IActionResult OnPostGoToEntry(string dcNo)
        {
            if (string.IsNullOrEmpty(dcNo))
            {
                return Page();
            }
            TempData["SecureDcNo"] = dcNo;
            return RedirectToPage("/ProdToProdGoodsReceivedEntry_Production");
        }
    }
}
