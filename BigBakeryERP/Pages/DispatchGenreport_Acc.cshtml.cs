using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Authorization;
using Npgsql;
using ClosedXML.Excel;
using System.IO;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class Dispatch_GenreportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<Dispatch_GenreportModel> _logger;
        private readonly IPermissionService _permissionService;

        public List<DispatchReportItem> Dispatches { get; set; }
        public List<BranchDropdownItem> BranchList { get; set; }
        public List<string> DispatchNoList { get; set; }
        public List<SourceDepartmentItem> SourceDepartmentList { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SourceFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public string BranchFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public string FromDateFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public string ToDateFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public string DispatchNoFilter { get; set; }

        [BindProperty(SupportsGet = true)]
        public string TypeFilter { get; set; }

        public Dispatch_GenreportModel(IConfiguration configuration, ILogger<Dispatch_GenreportModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            Dispatches = new List<DispatchReportItem>();
            BranchList = new List<BranchDropdownItem>();
            DispatchNoList = new List<string>();
            SourceDepartmentList = new List<SourceDepartmentItem>();
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/DispatchGenreport_Acc"))
            {
                return RedirectToPage("/AccessDenied");
            }

            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Page();

            if (string.IsNullOrEmpty(FromDateFilter))
            {
                FromDateFilter = DateTime.Today.ToString("yyyy-MM-dd");
            }
            if (string.IsNullOrEmpty(ToDateFilter))
            {
                ToDateFilter = DateTime.Today.ToString("yyyy-MM-dd");
            }

            await LoadBranches(companyId);
            await LoadSourceDepartments(companyId);
            await LoadDispatchNos(companyId);
            await LoadDispatches(companyId);

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/DispatchGenreport_Acc"))
            {
                return RedirectToPage("/AccessDenied");
            }

            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Page();

            if (string.IsNullOrEmpty(FromDateFilter))
            {
                FromDateFilter = DateTime.Today.ToString("yyyy-MM-dd");
            }
            if (string.IsNullOrEmpty(ToDateFilter))
            {
                ToDateFilter = DateTime.Today.ToString("yyyy-MM-dd");
            }

            await LoadBranches(companyId);
            await LoadSourceDepartments(companyId);
            await LoadDispatchNos(companyId);
            await LoadDispatches(companyId);

            return Page();
        }

                public async Task<IActionResult> OnPostDownloadAsync(int id, string itemDetail)
        {
            if (!await _permissionService.CanViewAsync(User, "/DispatchGenreport_Acc"))
            {
                return Forbid();
            }

            Guid companyId = GetCompanyId();
            var dispatchRows = await FetchDispatchDetails(id, companyId);
            if (dispatchRows == null || dispatchRows.Count == 0) return NotFound();

            var itemDetails = await FetchDispatchItemDetails(id, companyId);

            var tenantGuids = new System.Collections.Generic.List<Guid>();
            foreach (var item in itemDetails)
            {
                if (!string.IsNullOrEmpty(item.DestinationTenantId) && Guid.TryParse(item.DestinationTenantId, out var parsedGuid))
                {
                    tenantGuids.Add(parsedGuid);
                }
            }
            // Distinct
            var distTGuids = new System.Collections.Generic.List<Guid>();
            foreach(var g in tenantGuids) if (!distTGuids.Contains(g)) distTGuids.Add(g);
            tenantGuids = distTGuids;

            var marginDict = new System.Collections.Generic.Dictionary<string, decimal>();
            if (tenantGuids.Count > 0)
            {
                try
                {
                    using (var conn = new NpgsqlConnection(_conn))
                    {
                        await conn.OpenAsync();
                        string marginSql = @"SELECT ""TenantId"", ""CategoryId"", COALESCE(""MarginPercent"", 0) as margin FROM tblbranch_margin_setting WHERE ""TenantId"" = ANY(@tids)";
                        using (var cmd = new NpgsqlCommand(marginSql, conn))
                        {
                            cmd.Parameters.AddWithValue("@tids", tenantGuids);
                            using (var reader = await cmd.ExecuteReaderAsync())
                            {
                                while (await reader.ReadAsync())
                                {
                                    var tid = reader.GetGuid(0);
                                    var cid = reader.GetInt32(1);
                                    var margin = reader.GetDecimal(2);
                                    marginDict[$"{tid}_{cid}"] = margin;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading margins for branches");
                }
            }

            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Dispatch Report");

                var row = 1;
                worksheet.Cell(row, 1).Value = "Date";
                worksheet.Cell(row, 2).Value = "Billno";
                worksheet.Cell(row, 3).Value = "customercode";
                worksheet.Cell(row, 4).Value = "customername";
                worksheet.Cell(row, 5).Value = "Itemcode";
                worksheet.Cell(row, 6).Value = "Itemname";
                worksheet.Cell(row, 7).Value = "hsncode";
                worksheet.Cell(row, 8).Value = "Qty";
                worksheet.Cell(row, 9).Value = "Rate";
                worksheet.Cell(row, 10).Value = "Amount";
                worksheet.Cell(row, 11).Value = "GST%";
                worksheet.Cell(row, 12).Value = "CGST";
                worksheet.Cell(row, 13).Value = "SGST";
                worksheet.Cell(row, 14).Value = "IGST";
                worksheet.Cell(row, 15).Value = "Margin";
                worksheet.Cell(row, 16).Value = "BaseRate";
                worksheet.Cell(row, 17).Value = "Total";
                worksheet.Cell(row, 18).Value = "Bookno";

                var range = worksheet.Range(row, 1, row, 18);
                range.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.LightGray).Border.SetOutsideBorder(XLBorderStyleValues.Thin);

                row++;
                foreach (var item in itemDetails)
                {
                    decimal marginPercent = 0;
                    if (!string.IsNullOrEmpty(item.DestinationTenantId) && Guid.TryParse(item.DestinationTenantId, out var tid))
                    {
                        marginDict.TryGetValue($"{tid}_{item.CategoryId}", out marginPercent);
                    }

                    decimal qty = item.Qty;
                    decimal mrp = item.MRP;
                    decimal gstRate = item.GstRate;

                    decimal rate = 0;
                    if (gstRate >= -100 && gstRate != -100)
                    {
                        rate = mrp / (1 + (gstRate / 100));
                    }
                    else
                    {
                        rate = mrp;
                    }

                    decimal amount = qty * rate;
                    decimal total = qty * mrp * (1 - (marginPercent / 100));

                    decimal baseRate = 0;
                    if (gstRate >= -100 && gstRate != -100)
                    {
                        baseRate = total / (1 + (gstRate / 100));
                    }
                    else
                    {
                        baseRate = total;
                    }

                    decimal cgst = baseRate * (gstRate / 2) / 100;
                    decimal sgst = baseRate * (gstRate / 2) / 100;
                    decimal igst = 0;

                    var dateCell = worksheet.Cell(row, 1);
                    dateCell.Value = item.Date;
                    dateCell.Style.DateFormat.Format = "dd-MMM-yy";

                    worksheet.Cell(row, 2).Value = "";
                    worksheet.Cell(row, 3).Value = item.Destination;
                    worksheet.Cell(row, 4).Value = item.Destination;
                    worksheet.Cell(row, 5).Value = "0";
                    worksheet.Cell(row, 6).Value = item.ItemName;
                    worksheet.Cell(row, 7).Value = item.HsnCode;

                    var qtyCell = worksheet.Cell(row, 8);
                    qtyCell.Value = qty;
                    qtyCell.Style.NumberFormat.Format = "0.00";

                    var rateCell = worksheet.Cell(row, 9);
                    rateCell.Value = rate;
                    rateCell.Style.NumberFormat.Format = "0.000";

                    var amountCell = worksheet.Cell(row, 10);
                    amountCell.Value = amount;
                    amountCell.Style.NumberFormat.Format = "0.000";

                    var gstCell = worksheet.Cell(row, 11);
                    gstCell.Value = gstRate;
                    gstCell.Style.NumberFormat.Format = "0";

                    var cgstCell = worksheet.Cell(row, 12);
                    cgstCell.Value = cgst;
                    cgstCell.Style.NumberFormat.Format = "0.000";

                    var sgstCell = worksheet.Cell(row, 13);
                    sgstCell.Value = sgst;
                    sgstCell.Style.NumberFormat.Format = "0.000";

                    var igstCell = worksheet.Cell(row, 14);
                    igstCell.Value = igst;
                    igstCell.Style.NumberFormat.Format = "0.000";

                    var marginCell = worksheet.Cell(row, 15);
                    marginCell.Value = marginPercent;
                    marginCell.Style.NumberFormat.Format = "0";

                    var baseRateCell = worksheet.Cell(row, 16);
                    baseRateCell.Value = baseRate;
                    baseRateCell.Style.NumberFormat.Format = "0.000";

                    var totalCell = worksheet.Cell(row, 17);
                    totalCell.Value = total;
                    totalCell.Style.NumberFormat.Format = "0.000";

                    worksheet.Cell(row, 18).Value = string.IsNullOrEmpty(item.BookNo) ? "0" : item.BookNo;
                    row++;
                }

                worksheet.Columns().AdjustToContents();

                using (var stream = new System.IO.MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    string safeDetail = string.IsNullOrEmpty(itemDetail) ? "Report" : itemDetail.Replace("-", "_").Replace(" ", "_");
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Dispatch_{dispatchRows[0].DispatchNo}_{safeDetail}.xlsx");
                }
            }
        }

        private async Task LoadBranches(Guid companyId)
        {
            BranchList = new List<BranchDropdownItem>();
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    string sql = @"
                        SELECT DISTINCT ""BranchCode"", ""BranchName"" 
                        FROM tblbranchmaster 
                        WHERE ""CompanyId"" = @cid AND ""BranchCode"" IS NOT NULL AND ""BranchCode"" != '' 
                        ORDER BY ""BranchName""";
                        
                    using (var cmd = new NpgsqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("@cid", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                BranchList.Add(new BranchDropdownItem
                                {
                                    BranchCode = reader.GetString(0),
                                    BranchName = reader.GetString(1)
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches list");
            }
        }

        private async Task LoadDispatchNos(Guid companyId)
        {
            DispatchNoList = new List<string>();
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    var sql = new StringBuilder(@"
                        SELECT DISTINCT dispatchno 
                        FROM tbldispatchentry 
                        WHERE ""CompanyId"" = @cid AND dispatchno IS NOT NULL");

                    if (!string.IsNullOrEmpty(FromDateFilter) && DateTime.TryParse(FromDateFilter, out var fromDate))
                    {
                        sql.Append(@" AND dispatchdate >= @fromDate");
                    }
                    if (!string.IsNullOrEmpty(ToDateFilter) && DateTime.TryParse(ToDateFilter, out var toDate))
                    {
                        sql.Append(@" AND dispatchdate < @toDate + interval '1 day'");
                    }
                    if (!string.IsNullOrEmpty(SourceFilter))
                    {
                        var parts = SourceFilter.Split(':');
                        if (parts.Length == 2)
                        {
                            sql.Append(@" AND ""from"" = @sourceType AND productionid = @sourceId");
                        }
                    }

                    sql.Append(" ORDER BY dispatchno DESC");

                    using (var cmd = new NpgsqlCommand(sql.ToString(), conn))
                    {
                        cmd.Parameters.AddWithValue("@cid", companyId);
                        if (!string.IsNullOrEmpty(FromDateFilter) && DateTime.TryParse(FromDateFilter, out var fromDateVal))
                            cmd.Parameters.AddWithValue("@fromDate", fromDateVal);
                        if (!string.IsNullOrEmpty(ToDateFilter) && DateTime.TryParse(ToDateFilter, out var toDateVal))
                            cmd.Parameters.AddWithValue("@toDate", toDateVal);
                        if (!string.IsNullOrEmpty(SourceFilter))
                        {
                            var parts = SourceFilter.Split(':');
                            if (parts.Length == 2)
                            {
                                cmd.Parameters.AddWithValue("@sourceType", parts[0]);
                                if (Guid.TryParse(parts[1], out var srcGuid))
                                {
                                    cmd.Parameters.AddWithValue("@sourceId", srcGuid);
                                }
                                else
                                {
                                    cmd.Parameters.AddWithValue("@sourceId", DBNull.Value);
                                }
                            }
                        }

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                DispatchNoList.Add(reader.GetValue(0).ToString());
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading dispatch numbers list");
            }
        }

        private async Task LoadDispatches(Guid companyId)
        {
            Dispatches = new List<DispatchReportItem>();
            if (string.IsNullOrEmpty(DispatchNoFilter))
            {
                return;
            }
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();

                    var sql = new StringBuilder(@"
                        SELECT d.dispatchid, d.dispatchno, d.dispatchdate, d.vehicleno, d.employee, d.""from"",
                               td.goodstype, td.bcode,
                               gt.dc_no as gt_dc_no, gt.branchcode as gt_branchcode,
                               o.orderno as o_orderno,
                               bt.dc_no as bt_dc_no, bt.branch as bt_branch,
                               spt.dc_no as spt_dc_no, spt.production_name as spt_prod_name,
                               sgt.dc_no as sgt_dc_no, sgt.branch as sgt_branch,
                               sit.dc_no as sit_dc_no, sit.icing_name as sit_icing_name,
                               st.dc_no as st_dc_no, st.to_store_name as st_to_store_name,
                               pt.dc_no as pt_dc_no, pt.to_production_name as pt_to_prod_name,
                               ppt.dc_no as ppt_dc_no, ppt.to_production_name as ppt_to_prod_name,
                               pit.dc_no as pit_dc_no, pit.to_icing_name as pit_to_icing_name,
                               dir.dc_no as dir_dc_no, dir.to_icing_name as dir_to_icing_name,
                               bm.""BranchName"" as bm_branchname
                        FROM tbldispatchentry d
                        JOIN tbltransdispatchentry td ON d.dispatchid = td.dispatchid
                        LEFT JOIN tblgoodstransfer gt ON d.""from"" IN ('Production', 'Icing') AND td.goodstransferid = gt.p_id AND td.goodstype = 'P'
                        LEFT JOIN tblorder o ON d.""from"" IN ('Icing', 'Production') AND td.goodstransferid = o.orderid AND td.goodstype = 'O'
                        LEFT JOIN tblbranchtobranchtransfer bt ON d.""from"" = 'Sales' AND td.goodstransferid = bt.transferid AND td.goodstype = 'S'
                        LEFT JOIN tblstoreproductiontransfer spt ON d.""from"" = 'Store' AND td.goodstransferid = spt.transfer_id AND td.goodstype = 'P'
                        LEFT JOIN tblstockgoodstransfer sgt ON d.""from"" = 'Store' AND td.goodstransferid::text = sgt.dc_no AND td.goodstype = 'B'
                        LEFT JOIN tblstoretoicingtransfer sit ON d.""from"" = 'Store' AND td.goodstransferid = sit.transfer_id AND td.goodstype = 'I'
                        LEFT JOIN public.tblstoretransfer st ON d.""from"" = 'Store' AND td.goodstransferid = st.transfer_id AND td.goodstype = 'S'
                        LEFT JOIN tblproductiontransfer pt ON d.""from"" = 'Production' AND td.goodstransferid = pt.transfer_id AND td.goodstype = 'T'
                        LEFT JOIN (
                            SELECT t.transferid, t.transferid::text as dc_no, p.productionname as to_production_name
                            FROM tblproductionproductiontransfer t
                            LEFT JOIN tblproduction p ON t.toproductionid = p.productionid
                        ) ppt ON d.""from"" = 'Production' AND td.goodstransferid = ppt.transferid AND td.goodstype = 'R'
                        LEFT JOIN (
                            SELECT t.transferid, t.dc_no, i.icingname as to_icing_name
                            FROM tblprodicingtransfer t
                            LEFT JOIN tblicing i ON t.icingid = i.icingid
                        ) pit ON d.""from"" = 'Production' AND td.goodstransferid = pit.transferid AND td.goodstype = 'I'
                        LEFT JOIN tblproductiontoicingdirect dir ON d.""from"" = 'Production' AND td.goodstransferid = dir.transfer_id AND td.goodstype = 'D'
                        LEFT JOIN tblbranchmaster bm ON d.""CompanyId"" = bm.""CompanyId"" AND (
                            (d.""from"" IN ('Production', 'Icing') AND td.goodstype = 'P' AND gt.branchcode = bm.""BranchCode"") OR
                            (d.""from"" IN ('Icing', 'Production') AND td.goodstype = 'O' AND td.bcode = bm.""BranchCode"") OR
                            (d.""from"" = 'Sales' AND td.goodstype = 'S' AND bt.branch = bm.""BranchCode"") OR
                            (d.""from"" = 'Store' AND td.goodstype = 'B' AND sgt.branch = bm.""BranchCode"")
                        )
                        WHERE d.""CompanyId"" = @cid
                    ");

                    if (!string.IsNullOrEmpty(SourceFilter))
                    {
                        var parts = SourceFilter.Split(':');
                        if (parts.Length == 2)
                        {
                            sql.Append(@" AND d.""from"" = @sourceType AND d.productionid = @sourceId");
                        }
                    }
                    if (!string.IsNullOrEmpty(BranchFilter))
                    {
                        sql.Append(@" AND (gt.branchcode = @branch OR td.bcode = @branch OR bt.branch = @branch OR sgt.branch = @branch)");
                    }
                    if (!string.IsNullOrEmpty(DispatchNoFilter) && int.TryParse(DispatchNoFilter, out var dNoInt))
                    {
                        sql.Append(@" AND d.dispatchno = @dispatchno");
                    }
                    if (!string.IsNullOrEmpty(FromDateFilter) && DateTime.TryParse(FromDateFilter, out var fromDate))
                    {
                        sql.Append(@" AND d.dispatchdate >= @fromDate");
                    }
                    if (!string.IsNullOrEmpty(ToDateFilter) && DateTime.TryParse(ToDateFilter, out var toDate))
                    {
                        sql.Append(@" AND d.dispatchdate < @toDate + interval '1 day'");
                    }
                    if (!string.IsNullOrEmpty(TypeFilter))
                    {
                        if (TypeFilter == "ProdToProd")
                        {
                            sql.Append(@" AND d.""from"" = 'Production' AND td.goodstype = 'T'");
                        }
                        else if (TypeFilter == "ProdToBranch")
                        {
                            sql.Append(@" AND d.""from"" = 'Production' AND td.goodstype IN ('P', 'I')");
                        }
                        else if (TypeFilter == "IcingToBranch")
                        {
                            sql.Append(@" AND d.""from"" = 'Icing' AND td.goodstype IN ('P', 'I')");
                        }
                        else if (TypeFilter == "IcingToOrder")
                        {
                            sql.Append(@" AND d.""from"" = 'Icing' AND td.goodstype = 'O'");
                        }
                        else if (TypeFilter == "StoreToProd")
                        {
                            sql.Append(@" AND d.""from"" = 'Store' AND td.goodstype = 'P'");
                        }
                        else if (TypeFilter == "StoreToBranch")
                        {
                            sql.Append(@" AND d.""from"" = 'Store' AND td.goodstype = 'B'");
                        }
                        else if (TypeFilter == "StoreToIcing")
                        {
                            sql.Append(@" AND d.""from"" = 'Store' AND td.goodstype = 'I'");
                        }
                        else if (TypeFilter == "StoreToStore")
                        {
                            sql.Append(@" AND d.""from"" = 'Store' AND td.goodstype = 'S'");
                        }
                        else if (TypeFilter == "ShopToShop")
                        {
                            sql.Append(@" AND d.""from"" = 'Sales' AND td.goodstype = 'S'");
                        }
                    }

                    sql.Append(" ORDER BY d.dispatchdate DESC"); 
                    sql.Append(" LIMIT 250");

                    using (var cmd = new NpgsqlCommand(sql.ToString(), conn))
                    {
                        cmd.Parameters.AddWithValue("@cid", companyId);
                        if (!string.IsNullOrEmpty(SourceFilter))
                        {
                            var parts = SourceFilter.Split(':');
                            if (parts.Length == 2)
                            {
                                cmd.Parameters.AddWithValue("@sourceType", parts[0]);
                                if (Guid.TryParse(parts[1], out var srcGuid))
                                {
                                    cmd.Parameters.AddWithValue("@sourceId", srcGuid);
                                }
                                else
                                {
                                    cmd.Parameters.AddWithValue("@sourceId", DBNull.Value);
                                }
                            }
                        }
                        if (!string.IsNullOrEmpty(BranchFilter)) cmd.Parameters.AddWithValue("@branch", BranchFilter);
                        if (!string.IsNullOrEmpty(DispatchNoFilter) && int.TryParse(DispatchNoFilter, out var dNoVal)) 
                            cmd.Parameters.AddWithValue("@dispatchno", dNoVal);
                        if (!string.IsNullOrEmpty(FromDateFilter) && DateTime.TryParse(FromDateFilter, out var fromDateVal)) cmd.Parameters.AddWithValue("@fromDate", fromDateVal);
                        if (!string.IsNullOrEmpty(ToDateFilter) && DateTime.TryParse(ToDateFilter, out var toDateVal)) cmd.Parameters.AddWithValue("@toDate", toDateVal);

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                var dDate = reader["dispatchdate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["dispatchdate"]);
                                
                                string source = reader["from"]?.ToString() ?? "";
                                string gType = reader["goodstype"]?.ToString() ?? "";
                                string bcode = reader["bcode"]?.ToString() ?? "";
                                string bmBranchName = reader["bm_branchname"]?.ToString() ?? "";
                                
                                string num = "";
                                string bc = "";

                                if (source == "Production")
                                {
                                    if (gType == "T")
                                    {
                                        num = reader["pt_dc_no"]?.ToString();
                                        bc = reader["pt_to_prod_name"]?.ToString();
                                    }
                                    else if (gType == "R")
                                    {
                                        num = reader["ppt_dc_no"]?.ToString();
                                        bc = reader["ppt_to_prod_name"]?.ToString();
                                    }
                                    else if (gType == "O")
                                    {
                                        num = reader["o_orderno"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : bcode;
                                    }
                                    else if (gType == "I")
                                    {
                                        num = reader["pit_dc_no"]?.ToString();
                                        bc = reader["pit_to_icing_name"]?.ToString();
                                    }
                                    else if (gType == "D")
                                    {
                                        num = reader["dir_dc_no"]?.ToString();
                                        bc = reader["dir_to_icing_name"]?.ToString();
                                    }
                                    else
                                    {
                                        num = reader["gt_dc_no"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : reader["gt_branchcode"]?.ToString();
                                    }
                                }
                                else if (source == "Icing")
                                {
                                    if (gType == "O")
                                    {
                                        num = reader["o_orderno"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : bcode;
                                    }
                                    else
                                    {
                                        num = reader["gt_dc_no"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : reader["gt_branchcode"]?.ToString();
                                    }
                                }
                                else if (source == "Sales")
                                {
                                    num = reader["bt_dc_no"]?.ToString();
                                    bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : reader["bt_branch"]?.ToString();
                                }
                                else if (source == "Store")
                                {
                                    if (gType == "P")
                                    {
                                        num = reader["spt_dc_no"]?.ToString();
                                        bc = reader["spt_prod_name"]?.ToString() ?? "Prod";
                                    }
                                    else if (gType == "B")
                                    {
                                        num = reader["sgt_dc_no"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : reader["sgt_branch"]?.ToString() ?? "Branch";
                                    }
                                    else if (gType == "I")
                                    {
                                        num = reader["sit_dc_no"]?.ToString();
                                        bc = reader["sit_icing_name"]?.ToString() ?? "Icing";
                                    }
                                    else if (gType == "S")
                                    {
                                        num = reader["st_dc_no"]?.ToString();
                                        bc = reader["st_to_store_name"]?.ToString() ?? "Store";
                                    }
                                }

                                Dispatches.Add(new DispatchReportItem
                                {
                                    DispatchId = Convert.ToInt32(reader["dispatchid"]),
                                    DispatchNo = reader["dispatchno"]?.ToString(),
                                    DispatchDate = dDate.ToString("dd/MM/yyyy HH:mm"),
                                    VehicleNo = reader["vehicleno"]?.ToString(),
                                    EmpName = reader["employee"]?.ToString(),
                                    Source = source,
                                    Branch = bc,
                                    ItemDetail = $"{num}-{bc}"
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading dispatch report");
            }
        }

        private async Task<List<DispatchReportItem>> FetchDispatchDetails(int dispatchId, Guid companyId)
        {
            var rows = new List<DispatchReportItem>();

            try
            {
                using(var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    
                    string sql = @"
                        SELECT d.dispatchid, d.dispatchno, d.dispatchdate, d.vehicleno, d.employee, d.""from"",
                               td.goodstype, td.bcode,
                               gt.dc_no as gt_dc_no, gt.branchcode as gt_branchcode,
                               o.orderno as o_orderno,
                               bt.dc_no as bt_dc_no, bt.branch as bt_branch,
                               spt.dc_no as spt_dc_no, spt.production_name as spt_prod_name,
                               sgt.dc_no as sgt_dc_no, sgt.branch as sgt_branch,
                               sit.dc_no as sit_dc_no, sit.icing_name as sit_icing_name,
                               st.dc_no as st_dc_no, st.to_store_name as st_to_store_name,
                               pt.dc_no as pt_dc_no, pt.to_production_name as pt_to_prod_name,
                               bm.""BranchName"" as bm_branchname
                        FROM tbldispatchentry d
                        JOIN tbltransdispatchentry td ON d.dispatchid = td.dispatchid
                        LEFT JOIN tblgoodstransfer gt ON d.""from"" IN ('Production', 'Icing') AND td.goodstransferid = gt.p_id AND td.goodstype IN ('P', 'I')
                        LEFT JOIN tblorder o ON d.""from"" = 'Icing' AND td.goodstransferid = o.orderid AND td.goodstype = 'O'
                        LEFT JOIN tblbranchtobranchtransfer bt ON d.""from"" = 'Sales' AND td.goodstransferid = bt.transferid AND td.goodstype = 'S'
                        LEFT JOIN tblstoreproductiontransfer spt ON d.""from"" = 'Store' AND td.goodstransferid = spt.transfer_id AND td.goodstype = 'P'
                        LEFT JOIN tblstockgoodstransfer sgt ON d.""from"" = 'Store' AND td.goodstransferid::text = sgt.dc_no AND td.goodstype = 'B'
                        LEFT JOIN tblstoretoicingtransfer sit ON d.""from"" = 'Store' AND td.goodstransferid = sit.transfer_id AND td.goodstype = 'I'
                        LEFT JOIN public.tblstoretransfer st ON d.""from"" = 'Store' AND td.goodstransferid = st.transfer_id AND td.goodstype = 'S'
                        LEFT JOIN tblproductiontransfer pt ON d.""from"" = 'Production' AND td.goodstransferid = pt.transfer_id AND td.goodstype = 'T'
                        LEFT JOIN tblbranchmaster bm ON d.""CompanyId"" = bm.""CompanyId"" AND (
                            (d.""from"" IN ('Production', 'Icing') AND td.goodstype IN ('P', 'I') AND gt.branchcode = bm.""BranchCode"") OR
                            (d.""from"" = 'Icing' AND td.goodstype = 'O' AND td.bcode = bm.""BranchCode"") OR
                            (d.""from"" = 'Sales' AND td.goodstype = 'S' AND bt.branch = bm.""BranchCode"") OR
                            (d.""from"" = 'Store' AND td.goodstype = 'B' AND sgt.branch = bm.""BranchCode"")
                        )
                        WHERE d.dispatchid = @did AND d.""CompanyId"" = @cid";

                    using(var cmd = new NpgsqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("@did", dispatchId);
                        cmd.Parameters.AddWithValue("@cid", companyId);
                        using(var reader = await cmd.ExecuteReaderAsync())
                        {
                            while(await reader.ReadAsync())
                            {
                                var dDate = reader["dispatchdate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["dispatchdate"]);
                                
                                string source = reader["from"]?.ToString() ?? "";
                                string gType = reader["goodstype"]?.ToString() ?? "";
                                string bcode = reader["bcode"]?.ToString() ?? "";
                                string bmBranchName = reader["bm_branchname"]?.ToString() ?? "";
                                
                                string num = "";
                                string bc = "";

                                if (source == "Production")
                                {
                                    if (gType == "T")
                                    {
                                        num = reader["pt_dc_no"]?.ToString();
                                        bc = reader["pt_to_prod_name"]?.ToString();
                                    }
                                    else
                                    {
                                        num = reader["gt_dc_no"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : reader["gt_branchcode"]?.ToString();
                                    }
                                }
                                else if (source == "Icing")
                                {
                                    if (gType == "O")
                                    {
                                        num = reader["o_orderno"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : bcode;
                                    }
                                    else
                                    {
                                        num = reader["gt_dc_no"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : reader["gt_branchcode"]?.ToString();
                                    }
                                }
                                else if (source == "Sales")
                                {
                                    num = reader["bt_dc_no"]?.ToString();
                                    bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : reader["bt_branch"]?.ToString();
                                }
                                else if (source == "Store")
                                {
                                    if (gType == "P")
                                    {
                                        num = reader["spt_dc_no"]?.ToString();
                                        bc = reader["spt_prod_name"]?.ToString() ?? "Prod";
                                    }
                                    else if (gType == "B")
                                    {
                                        num = reader["sgt_dc_no"]?.ToString();
                                        bc = !string.IsNullOrEmpty(bmBranchName) ? bmBranchName : reader["sgt_branch"]?.ToString() ?? "Branch";
                                    }
                                    else if (gType == "I")
                                    {
                                        num = reader["sit_dc_no"]?.ToString();
                                        bc = reader["sit_icing_name"]?.ToString() ?? "Icing";
                                    }
                                    else if (gType == "S")
                                    {
                                        num = reader["st_dc_no"]?.ToString();
                                        bc = reader["st_to_store_name"]?.ToString() ?? "Store";
                                    }
                                }

                                rows.Add(new DispatchReportItem
                                {
                                    DispatchId = Convert.ToInt32(reader["dispatchid"]),
                                    DispatchNo = reader["dispatchno"]?.ToString(),
                                    DispatchDate = dDate.ToString("dd/MM/yyyy HH:mm"),
                                    VehicleNo = reader["vehicleno"]?.ToString(),
                                    EmpName = reader["employee"]?.ToString(),
                                    Source = source,
                                    Branch = bc,
                                    ItemDetail = $"{num}-{bc}"
                                });
                            }
                        }
                    }
                }
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Error fetching dispatch details");
                return null;
            }
            return rows;
        }

        private Guid GetCompanyId()
        {
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var tenantId))
            {
                 try
                {
                    using (var conn = new NpgsqlConnection(_conn))
                    {
                        conn.Open();
                        string query = @"SELECT ""CompanyId"" FROM tblbranchmaster WHERE ""TenantId"" = @tid LIMIT 1";
                        using (var cmd = new NpgsqlCommand(query, conn))
                        {
                            cmd.Parameters.AddWithValue("@tid", tenantId);
                            var result = cmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value && Guid.TryParse(result.ToString(), out Guid cid))
                            {
                                return cid;
                            }
                        }
                    }
                }
                catch { }
            }
            return Guid.Empty; 
        }

        private async Task LoadSourceDepartments(Guid companyId)
        {
            SourceDepartmentList = new List<SourceDepartmentItem>();
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();

                    // 1. Production Units
                    string sqlProd = @"SELECT productionid, productionname FROM tblproduction WHERE companyid = @cid ORDER BY productionname";
                    using (var cmd = new NpgsqlCommand(sqlProd, conn))
                    {
                        cmd.Parameters.AddWithValue("cid", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                SourceDepartmentList.Add(new SourceDepartmentItem
                                {
                                    Id = reader.GetValue(0)?.ToString() ?? "",
                                    Name = reader.GetValue(1)?.ToString() ?? "",
                                    Type = "Production"
                                });
                            }
                        }
                    }

                    // 2. Icing Units
                    string sqlIcing = @"SELECT icingid, icingname FROM tblicing WHERE companyid = @cid ORDER BY icingname";
                    using (var cmd = new NpgsqlCommand(sqlIcing, conn))
                    {
                        cmd.Parameters.AddWithValue("cid", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                SourceDepartmentList.Add(new SourceDepartmentItem
                                {
                                    Id = reader.GetValue(0)?.ToString() ?? "",
                                    Name = reader.GetValue(1)?.ToString() ?? "",
                                    Type = "Icing"
                                });
                            }
                        }
                    }

                    // 3. Store Units (from tblstore using storeid & storename)
                    string sqlStore = @"SELECT storeid, storename FROM tblstore WHERE companyid = @cid ORDER BY storename";
                    using (var cmd = new NpgsqlCommand(sqlStore, conn))
                    {
                        cmd.Parameters.AddWithValue("cid", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                SourceDepartmentList.Add(new SourceDepartmentItem
                                {
                                    Id = reader.GetValue(0)?.ToString() ?? "",
                                    Name = reader.GetValue(1)?.ToString() ?? "",
                                    Type = "Store"
                                });
                            }
                        }
                    }
                }

                // Sort by name
                SourceDepartmentList = SourceDepartmentList.OrderBy(s => s.Name).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading source departments");
            }
        }

        
private async Task<List<DispatchItemDetailViewModel>> FetchDispatchItemDetails(int dispatchId, Guid companyId)
        {
            var list = new List<DispatchItemDetailViewModel>();
            using (var conn = new NpgsqlConnection(_conn))
            {
                await conn.OpenAsync();
                string sql = @"
                    SELECT dispatchdate, destination_name, destination_tenant_id, itemname, hsncode, category_id, qty, mrp, gst_rate, bookno
                    FROM (
                        -- 1. Production/Icing Transfers to Branch
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(bm.""BranchName"", g.branch, 'Unknown Branch')::text as destination_name,
                            COALESCE(bm.""TenantId"", g.""TenantId"")::text as destination_tenant_id,
                            i.itemname::text as itemname,
                            i.hsncode::text as hsncode,
                            i.categoryid as category_id,
                            CAST(t.received_qty AS NUMERIC) as qty,
                            i.mrpprice::numeric as mrp,
                            i.taxrate::numeric as gst_rate,
                            NULL::text as bookno
                                                FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblgoodstransfer g ON tde.goodstransferid = g.p_id
                        INNER JOIN tbltransgoodstransfer t ON g.dc_no = t.dc_no AND g.""CompanyId"" = t.""CompanyId""
                        INNER JOIN tblitems i ON t.itemid = i.itemid
                        LEFT JOIN LATERAL (
                            SELECT bm2.""BranchName"", bm2.""TenantId""
                            FROM tblbranchmaster bm2
                            WHERE bm2.""CompanyId"" = de.""CompanyId""
                              AND (
                                  bm2.""TenantId"" = g.""TenantId"" OR 
                                  LOWER(TRIM(bm2.""BranchCode"")) = LOWER(TRIM(g.branchcode)) OR 
                                  LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(g.branch)) OR 
                                  LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(g.branchcode))
                              )
                            ORDER BY 
                              CASE WHEN bm2.""TenantId"" = g.""TenantId"" THEN 1
                                   WHEN LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(g.branch)) THEN 2
                                   WHEN LOWER(TRIM(bm2.""BranchCode"")) = LOWER(TRIM(g.branchcode)) THEN 3
                                   ELSE 4 END
                            LIMIT 1
                        ) bm ON true
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" IN ('Production', 'Icing') AND (
                            (de.""from"" = 'Production' AND tde.goodstype = 'P') OR
                            (de.""from"" = 'Icing' AND tde.goodstype = 'I')
                        )

                        UNION ALL

                        -- 2. Production to Icing Transfers
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(ic.icingname, 'Unknown Icing')::text as destination_name,
                            NULL::text as destination_tenant_id,
                            itm.itemname::text as itemname,
                            itm.hsncode::text as hsncode,
                            itm.categoryid as category_id,
                            CAST(dt.received_qty AS NUMERIC) as qty,
                            itm.mrpprice::numeric as mrp,
                            itm.taxrate::numeric as gst_rate,
                            NULL::text as bookno
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblprodicingtransfer ipt ON tde.goodstransferid = ipt.transferid
                        INNER JOIN tbltransprodicingtransfer dt ON ipt.dc_no = dt.dc_no AND ipt.""CompanyId"" = dt.""CompanyId"" AND ipt.icingid = dt.icingid
                        INNER JOIN tblicing ic ON ipt.icingid = ic.icingid
                        INNER JOIN tblitems itm ON dt.itemid = itm.itemid
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Production' AND tde.goodstype = 'I'

                        UNION ALL

                        -- 3. Direct Production to Icing Transfers
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(pt.to_icing_name, 'Unknown Icing')::text as destination_name,
                            NULL::text as destination_tenant_id,
                            itm.itemname::text as itemname,
                            itm.hsncode::text as hsncode,
                            itm.categoryid as category_id,
                            CAST(dt.transfer_qty AS NUMERIC) as qty,
                            itm.mrpprice::numeric as mrp,
                            itm.taxrate::numeric as gst_rate,
                            NULL::text as bookno
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblproductiontoicingdirect pt ON tde.goodstransferid = pt.transfer_id
                        INNER JOIN tbltransproductiontoicingdirect dt ON pt.dc_no = dt.dc_no AND pt.""CompanyId"" = dt.""CompanyId""
                        INNER JOIN tblitems itm ON dt.itemid = itm.itemid
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Production' AND tde.goodstype = 'D'

                        UNION ALL

                        -- 4. Cake Orders (from Icing)
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(bm.""BranchName"", o.pickuplocation, 'Unknown Branch')::text as destination_name,
                            COALESCE(bm.""TenantId"", o.""TenantId"")::text as destination_tenant_id,
                            (CASE 
                                WHEN POSITION(' - ' IN COALESCE(tro.setnarration, tro.itemtype, '')) > 0 
                                THEN SUBSTRING(COALESCE(tro.setnarration, tro.itemtype, '') FROM POSITION(' - ' IN COALESCE(tro.setnarration, tro.itemtype, '')) + 3)
                                ELSE COALESCE(tro.setnarration, tro.itemtype, 'Cake Order')
                            END)::text as itemname,
                            ''::text as hsncode,
                            COALESCE(o_i.categoryid, COALESCE(NULLIF(tro.categoryid::text, ''), '0')::integer) as category_id,
                            CAST(tro.qty AS NUMERIC) as qty,
                            CAST(tro.unitmrp AS NUMERIC) as mrp,
                            CAST(tro.gst AS NUMERIC) as gst_rate,
                            o.bookno::text as bookno
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblorder o ON tde.goodstransferid = o.orderid
                        INNER JOIN tbltransorder tro ON o.orderid = tro.orderid
                        LEFT JOIN LATERAL (
                            SELECT bm2.""BranchName"", bm2.""TenantId""
                            FROM tblbranchmaster bm2
                            WHERE bm2.""CompanyId"" = de.""CompanyId""
                              AND (
                                  bm2.""TenantId"" = o.""TenantId"" OR 
                                  LOWER(TRIM(bm2.""BranchCode"")) = LOWER(TRIM(o.pickuplocation)) OR 
                                  LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(o.pickuplocation))
                              )
                            ORDER BY 
                              CASE WHEN bm2.""TenantId"" = o.""TenantId"" THEN 1
                                   WHEN LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(o.pickuplocation)) THEN 2
                                   WHEN LOWER(TRIM(bm2.""BranchCode"")) = LOWER(TRIM(o.pickuplocation)) THEN 3
                                   ELSE 4 END
                            LIMIT 1
                        ) bm ON true
                        LEFT JOIN tblitems o_i ON LOWER(TRIM(o_i.itemname)) = LOWER(TRIM(COALESCE(tro.setnarration, tro.itemtype))) AND o_i.""CompanyId"" = de.""CompanyId""
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" IN ('Icing', 'Production') AND tde.goodstype = 'O'

                        UNION ALL

                        -- 5. Production to Production Transfers
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(pt.to_production_name, 'Unknown Production')::text as destination_name,
                            NULL::text as destination_tenant_id,
                            i.itemname::text as itemname,
                            i.hsncode::text as hsncode,
                            i.categoryid as category_id,
                            CAST(t.transfer_qty AS NUMERIC) as qty,
                            i.mrpprice::numeric as mrp,
                            i.taxrate::numeric as gst_rate,
                            NULL::text as bookno
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblproductiontransfer pt ON tde.goodstransferid = pt.transfer_id
                        INNER JOIN tbltransproductiontransfer t ON pt.dc_no = t.dc_no AND pt.""CompanyId"" = t.""CompanyId""
                        INNER JOIN tblitems i ON t.itemid = i.itemid
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Production' AND tde.goodstype = 'T'

                        UNION ALL

                        -- 5b. Production to Production Transfers (Request / Type R)
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(to_p.productionname, 'Unknown Production')::text as destination_name,
                            NULL::text as destination_tenant_id,
                            i.itemname::text as itemname,
                            i.hsncode::text as hsncode,
                            i.categoryid as category_id,
                            CAST(t.transfer_qty AS NUMERIC) as qty,
                            i.mrpprice::numeric as mrp,
                            i.taxrate::numeric as gst_rate,
                            pt.transferid::text as bookno
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblproductionproductiontransfer pt ON tde.goodstransferid = pt.transferid
                        LEFT JOIN tblproduction to_p ON pt.toproductionid = to_p.productionid
                        INNER JOIN tbltransproductionproductiontransfer t ON pt.transferid = t.transferid AND pt.""CompanyId"" = t.""CompanyId""
                        INNER JOIN tblitems i ON t.itemid = i.itemid
                        LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Production' AND tde.goodstype = 'R'

                        UNION ALL

                        -- 6. Sales Transfers (Shop to Shop)
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(bm_to.""BranchName"", bt.branch, 'Unknown Branch')::text as destination_name,
                            COALESCE(bm_to.""TenantId"", bt.target_tenantid)::text as destination_tenant_id,
                            i.itemname::text as itemname,
                            i.hsncode::text as hsncode,
                            i.categoryid as category_id,
                            CAST(t.order_qty AS NUMERIC) as qty,
                            i.mrpprice::numeric as mrp,
                            i.taxrate::numeric as gst_rate,
                            NULL::text as bookno
                                                FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblbranchtobranchtransfer bt ON tde.goodstransferid = bt.transferid
                        INNER JOIN tbltransbranchtobranchtransfer t ON bt.dc_no = t.dc_no AND bt.""CompanyId"" = t.""CompanyId""
                        INNER JOIN tblitems i ON t.itemid = i.itemid
                        LEFT JOIN LATERAL (
                            SELECT bm2.""BranchName"", bm2.""TenantId""
                            FROM tblbranchmaster bm2
                            WHERE bm2.""CompanyId"" = de.""CompanyId""
                              AND (
                                  bm2.""TenantId"" = bt.target_tenantid OR 
                                  LOWER(TRIM(bm2.""BranchCode"")) = LOWER(TRIM(bt.branchcode)) OR 
                                  LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(bt.branch)) OR 
                                  LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(bt.branchcode))
                              )
                            ORDER BY 
                              CASE WHEN bm2.""TenantId"" = bt.target_tenantid THEN 1
                                   WHEN LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(bt.branch)) THEN 2
                                   ELSE 3 END
                            LIMIT 1
                        ) bm_to ON true
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Sales' AND tde.goodstype = 'S'

                        UNION ALL

                        -- 7. Store to Production Transfers
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(p.production_name, 'Unknown Production')::text as destination_name,
                            NULL::text as destination_tenant_id,
                            ing.""IngredientName""::text as itemname,
                            ing.""HsnCode""::text as hsncode,
                            ing.""IngCatID"" as category_id,
                            CAST(t.transfer_qty AS NUMERIC) as qty,
                            COALESCE(NULLIF(ing.""CostPerKg""::numeric, 0), COALESCE(ing.""LastPurRate""::numeric, 0)) as mrp,
                            ing.""TaxValue""::numeric as gst_rate,
                            NULL::text as bookno
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblstoreproductiontransfer p ON tde.goodstransferid = p.transfer_id
                        INNER JOIN tbltransstoreproductiontransfer t ON p.transfer_id = t.transfer_id
                        INNER JOIN tblingridents ing ON t.itemid = ing.""IngridID""
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Store' AND tde.goodstype = 'P'

                        UNION ALL

                        -- 8. Store to Branch Transfers
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(bm.""BranchName"", s.branch, 'Unknown Branch')::text as destination_name,
                            COALESCE(bm.""TenantId"", s.""TenantId"")::text as destination_tenant_id,
                            ing.""IngredientName""::text as itemname,
                            ing.""HsnCode""::text as hsncode,
                            ing.""IngCatID"" as category_id,
                            CAST(t.received_qty AS NUMERIC) as qty,
                            COALESCE(NULLIF(ing.""CostPerKg""::numeric, 0), COALESCE(ing.""LastPurRate""::numeric, 0)) as mrp,
                            ing.""TaxValue""::numeric as gst_rate,
                            NULL::text as bookno
                                                FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblstockgoodstransfer s ON TRIM(tde.goodstransferid::text) = TRIM(s.dc_no::text)
                        INNER JOIN tbltransstockgoodstransfer t ON s.dc_no = t.dc_no
                        INNER JOIN tblingridents ing ON t.itemid = ing.""IngridID""
                        LEFT JOIN LATERAL (
                            SELECT bm2.""BranchName"", bm2.""TenantId""
                            FROM tblbranchmaster bm2
                            WHERE bm2.""CompanyId"" = de.""CompanyId""
                              AND (
                                  bm2.""TenantId"" = s.""TenantId"" OR 
                                  LOWER(TRIM(bm2.""BranchCode"")) = LOWER(TRIM(s.branchcode)) OR 
                                  LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(s.branch)) OR 
                                  LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(s.branchcode))
                              )
                            ORDER BY 
                              CASE WHEN bm2.""TenantId"" = s.""TenantId"" THEN 1
                                   WHEN LOWER(TRIM(bm2.""BranchName"")) = LOWER(TRIM(s.branch)) THEN 2
                                   ELSE 3 END
                            LIMIT 1
                        ) bm ON true
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Store' AND (tde.goodstype = 'B' OR tde.goodstype IS NULL)

                        UNION ALL

                        -- 9. Store to Icing Transfers
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(ic.icing_name, 'Unknown Icing')::text as destination_name,
                            NULL::text as destination_tenant_id,
                            ing.""IngredientName""::text as itemname,
                            ing.""HsnCode""::text as hsncode,
                            ing.""IngCatID"" as category_id,
                            CAST(t.transfer_qty AS NUMERIC) as qty,
                            COALESCE(NULLIF(ing.""CostPerKg""::numeric, 0), COALESCE(ing.""LastPurRate""::numeric, 0)) as mrp,
                            ing.""TaxValue""::numeric as gst_rate,
                            NULL::text as bookno
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN tblstoretoicingtransfer ic ON tde.goodstransferid = ic.transfer_id
                        INNER JOIN tbltransstoretoicingtransfer t ON ic.transfer_id = t.transfer_id
                        INNER JOIN tblingridents ing ON t.itemid = ing.""IngridID""
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Store' AND tde.goodstype = 'I'

                        UNION ALL

                        -- 10. Store to Store Transfers
                        SELECT 
                            de.dispatchdate::timestamp as dispatchdate,
                            COALESCE(st.to_store_name, 'Unknown Store')::text as destination_name,
                            NULL::text as destination_tenant_id,
                            ing.""IngredientName""::text as itemname,
                            ing.""HsnCode""::text as hsncode,
                            ing.""IngCatID"" as category_id,
                            CAST(t.transfer_qty AS NUMERIC) as qty,
                            COALESCE(NULLIF(ing.""CostPerKg""::numeric, 0), COALESCE(ing.""LastPurRate""::numeric, 0)) as mrp,
                            ing.""TaxValue""::numeric as gst_rate,
                            NULL::text as bookno
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        INNER JOIN public.tblstoretransfer st ON tde.goodstransferid = st.transfer_id
                        INNER JOIN public.tbltransstoretransfer t ON st.transfer_id = t.transfer_id
                        INNER JOIN tblingridents ing ON t.itemid = ing.""IngridID""
                        WHERE tde.dispatchid = @dispatchId AND de.""CompanyId"" = @companyId AND de.""from"" = 'Store' AND tde.goodstype = 'S'
                    ) combined
                    ORDER BY destination_name, itemname";
                
                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@dispatchId", dispatchId);
                    cmd.Parameters.AddWithValue("@companyId", companyId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            list.Add(new DispatchItemDetailViewModel
                            {
                                Date = reader["dispatchdate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["dispatchdate"]),
                                Destination = reader["destination_name"]?.ToString() ?? "",
                                DestinationTenantId = reader["destination_tenant_id"]?.ToString() ?? "",
                                ItemName = reader["itemname"]?.ToString() ?? "",
                                HsnCode = reader["hsncode"]?.ToString() ?? "",
                                CategoryId = reader["category_id"] == DBNull.Value ? 0 : Convert.ToInt32(reader["category_id"]),
                                Qty = reader["qty"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["qty"]),
                                MRP = reader["mrp"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["mrp"]),
                                GstRate = reader["gst_rate"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["gst_rate"]),
                                BookNo = reader["bookno"]?.ToString() ?? ""
                            });
                        }
                    }
                }
            }
            return list;
        }

        public async Task<JsonResult> OnGetDispatchNosAsync(string fromDate, string toDate, string sourceFilter)
        {
            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new List<string>());

            var list = new List<string>();
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    var sql = new StringBuilder(@"
                        SELECT DISTINCT dispatchno 
                        FROM tbldispatchentry 
                        WHERE ""CompanyId"" = @cid AND dispatchno IS NOT NULL");

                    if (!string.IsNullOrEmpty(fromDate) && DateTime.TryParse(fromDate, out var fromD))
                    {
                        sql.Append(@" AND dispatchdate >= @fromDate");
                    }
                    if (!string.IsNullOrEmpty(toDate) && DateTime.TryParse(toDate, out var toD))
                    {
                        sql.Append(@" AND dispatchdate < @toDate + interval '1 day'");
                    }
                    if (!string.IsNullOrEmpty(sourceFilter))
                    {
                        var parts = sourceFilter.Split(':');
                        if (parts.Length == 2)
                        {
                            sql.Append(@" AND ""from"" = @sourceType AND productionid = @sourceId");
                        }
                    }

                    sql.Append(" ORDER BY dispatchno DESC");

                    using (var cmd = new NpgsqlCommand(sql.ToString(), conn))
                    {
                        cmd.Parameters.AddWithValue("@cid", companyId);
                        if (!string.IsNullOrEmpty(fromDate) && DateTime.TryParse(fromDate, out var fromDVal))
                            cmd.Parameters.AddWithValue("@fromDate", fromDVal);
                        if (!string.IsNullOrEmpty(toDate) && DateTime.TryParse(toDate, out var toDVal))
                            cmd.Parameters.AddWithValue("@toDate", toDVal);
                        if (!string.IsNullOrEmpty(sourceFilter))
                        {
                            var parts = sourceFilter.Split(':');
                            if (parts.Length == 2)
                            {
                                cmd.Parameters.AddWithValue("@sourceType", parts[0]);
                                if (Guid.TryParse(parts[1], out var srcGuid))
                                    cmd.Parameters.AddWithValue("@sourceId", srcGuid);
                                else
                                    cmd.Parameters.AddWithValue("@sourceId", DBNull.Value);
                            }
                        }

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                list.Add(reader.GetValue(0).ToString());
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnGetDispatchNosAsync AJAX handler");
            }

            return new JsonResult(list);
        }
    }

    public class SourceDepartmentItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; } // "Production", "Icing", "Store"
    }

    public class BranchDropdownItem
    {
        public string BranchCode { get; set; }
        public string BranchName { get; set; }
    }

    public class DispatchReportItem
    {
        public int DispatchId { get; set; }
        public string DispatchNo { get; set; }
        public string DispatchDate { get; set; }
        public string VehicleNo { get; set; }
        public string EmpName { get; set; }
        public string Source { get; set; }
        public string Branch { get; set; }
        public string ItemDetail { get; set; }
    }

}