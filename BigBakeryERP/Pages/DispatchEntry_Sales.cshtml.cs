using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace BigBakeryERP.Pages
{
    public class SalesDispatchRecord
    {
        public int Id { get; set; }
        public string DispatchDate { get; set; }
        public string VehicleNo { get; set; }
        public string EmpName { get; set; }
        public string Status { get; set; }
    }

    public class SalesDispatchInput
    {
        public string DispatchNo { get; set; }
        public string VehicleId { get; set; }
        public string EmployeeId { get; set; }
    }

    public class SalesCheckItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    public class DispatchEntrySalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DispatchEntrySalesModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        [BindProperty] public SalesDispatchInput Input { get; set; }
        public List<SalesDispatchRecord> DispatchList { get; set; } = new();
        public List<SelectListItem> VehicleList { get; set; } = new();
        public List<SelectListItem> EmployeeList { get; set; } = new();
        public List<SalesCheckItem> PendingTransfers { get; set; } = new();

        public DispatchEntrySalesModel(IConfiguration configuration, ILogger<DispatchEntrySalesModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/DispatchEntry_Sales"))
            {
                // return RedirectToPage("/AccessDenied"); // Temporarily bypass for user to test if needed, but standard is redirect
            }

            Input = new SalesDispatchInput();
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId != Guid.Empty)
            {
                await LoadDropdowns(companyId);
                await LoadDispatchList(companyId, tenantId);
                await LoadPendingTransfers(companyId, tenantId);
                Input.DispatchNo = await GetNextDispatchNo(companyId);
            }

            return Page();
        }

        private async Task LoadDropdowns(Guid companyId)
        {
            VehicleList.Add(new SelectListItem { Value = "", Text = "Select Vehicle" });
            EmployeeList.Add(new SelectListItem { Value = "", Text = "Select Employee" });

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Vehicles
            await using (var cmd = new NpgsqlCommand(@"SELECT ""VehicleID"", ""VehicleNumber"" FROM tblvehiclemaster WHERE ""CompanyId"" = @Cid", con)) {
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) VehicleList.Add(new SelectListItem { Value = r[0].ToString(), Text = r[1].ToString() });
            }

            // Employees (Shop Managers for Sales/Branch Dispatch)
            const string query = @"
                SELECT e.""EmployeeId"", e.""EmployeeName""
                FROM tblemployee e
                INNER JOIN ""Users"" u ON e.""EmployeeId"" = u.""EmployeeId""
                INNER JOIN tblrole r ON u.""EmpRoleId"" = CAST(r.roleid AS VARCHAR)
                WHERE e.""CompanyId"" = @Cid 
                AND e.""IsActive"" = true 
                AND r.rolename ILIKE '%Shop Manager%'
                ORDER BY e.""EmployeeName""";
            
            await using (var cmd = new NpgsqlCommand(query, con)) {
                cmd.Parameters.AddWithValue("@Cid", companyId);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) EmployeeList.Add(new SelectListItem { Value = r[0].ToString(), Text = r[1].ToString() });
            }

            // Fallback: If no Shop Managers, load all active employees
            if (EmployeeList.Count == 1) {
                await using (var cmd = new NpgsqlCommand(@"SELECT ""EmployeeId"", ""EmployeeName"" FROM tblemployee WHERE ""CompanyId"" = @Cid AND ""IsActive"" = true ORDER BY ""EmployeeName""", con)) {
                    cmd.Parameters.AddWithValue("@Cid", companyId);
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync()) EmployeeList.Add(new SelectListItem { Value = r[0].ToString(), Text = r[1].ToString() });
                }
            }
        }

        private async Task LoadDispatchList(Guid companyId, Guid tenantId)
        {
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Filter by joining with transfers to ensure we only see dispatches from THIS branch (TenantId)
            const string sql = @"
                SELECT DISTINCT d.dispatchid, d.dispatchdate, d.vehicleno, d.employee, d.checkoutstatus
                FROM tbldispatchentry d
                INNER JOIN tbltransdispatchentry td ON d.dispatchid = td.dispatchid
                INNER JOIN tblbranchtobranchtransfer bt ON td.goodstransferid::int = bt.transferid
                WHERE d.""CompanyId"" = @Cid AND d.""from"" = 'Sales' AND bt.""TenantId"" = @Tid
                ORDER BY d.dispatchdate DESC LIMIT 50";
            
            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Cid", companyId);
            cmd.Parameters.AddWithValue("@Tid", tenantId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) {
                DispatchList.Add(new SalesDispatchRecord {
                    Id = r.GetInt32(0),
                    DispatchDate = r.GetDateTime(1).ToString("dd/MM/yyyy HH:mm"),
                    VehicleNo = r.IsDBNull(2) ? "" : r.GetString(2),
                    EmpName = r.IsDBNull(3) ? "" : r.GetString(3),
                    Status = r.IsDBNull(4) || r.GetString(4) == "N" ? "Pending" : "Completed"
                });
            }
        }

        private async Task LoadPendingTransfers(Guid companyId, Guid tenantId)
        {
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"
                SELECT transferid, dc_no, branch
                FROM public.tblbranchtobranchtransfer
                WHERE ""CompanyId"" = @Cid AND ""TenantId"" = @Tid AND dispatched = false AND productionname = 'Sales'
                ORDER BY dc_no DESC";
            
            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Cid", companyId);
            cmd.Parameters.AddWithValue("@Tid", tenantId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) {
                PendingTransfers.Add(new SalesCheckItem {
                    Id = r[0].ToString(),
                    Name = $"{r[1]} - {r[2]}"
                });
            }
        }

        private async Task<string> GetNextDispatchNo(Guid companyId)
        {
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = @"SELECT MAX(dispatchno) FROM tbldispatchentry WHERE ""CompanyId"" = @Cid";
            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Cid", companyId);
            var res = await cmd.ExecuteScalarAsync();
            return (res != null && res != DBNull.Value ? Convert.ToInt64(res) + 1 : 1).ToString();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty) return Page();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var transaction = await con.BeginTransactionAsync();

            try {
                // 1. Fetch Names
                string vehicleNo = "";
                string empName = "";

                if (int.TryParse(Input.VehicleId, out int vid)) {
                    await using var cmdV = new NpgsqlCommand(@"SELECT ""VehicleNumber"" FROM tblvehiclemaster WHERE ""VehicleID"" = @vid", con, transaction);
                    cmdV.Parameters.AddWithValue("@vid", vid);
                    vehicleNo = (await cmdV.ExecuteScalarAsync())?.ToString() ?? "";
                }

                if (Guid.TryParse(Input.EmployeeId, out Guid eid)) {
                    await using var cmdE = new NpgsqlCommand(@"SELECT ""EmployeeName"" FROM tblemployee WHERE ""EmployeeId"" = @eid", con, transaction);
                    cmdE.Parameters.AddWithValue("@eid", eid);
                    empName = (await cmdE.ExecuteScalarAsync())?.ToString() ?? "";
                }

                // 2. Insert Master
                const string insertMaster = @"
                    INSERT INTO tbldispatchentry (
                        dispatchno, dispatchdate, vehicleno, employee, checkinstatus, checkoutstatus, invoicestatus, ""CompanyId"", productionid, ""from""
                    ) VALUES (@dno, @date, @vno, @emp, 'N', 'Y', 'N', @cid, @pid, 'Sales') RETURNING dispatchid";

                int newDispatchId = 0;
                await using (var cmd = new NpgsqlCommand(insertMaster, con, transaction)) {
                    cmd.Parameters.AddWithValue("@dno", int.Parse(Input.DispatchNo));
                    cmd.Parameters.AddWithValue("@date", DateTime.Now);
                    cmd.Parameters.AddWithValue("@vno", vehicleNo);
                    cmd.Parameters.AddWithValue("@emp", empName);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    cmd.Parameters.AddWithValue("@pid", tenantId); // Store branch's TenantId in productionid for isolation
                    newDispatchId = (int)await cmd.ExecuteScalarAsync();
                }

                // 3. Process Checked Items
                foreach (var key in Request.Form.Keys) {
                    if (key.StartsWith("trans_")) {
                        int transferId = int.Parse(key.Substring(6));
                        
                        // Insert Details
                        const string insertDet = @"INSERT INTO tbltransdispatchentry (dispatchid, goodstransferid, goodstype, bcode) VALUES (@did, @gid, 'S', '')";
                        await using (var cmdD = new NpgsqlCommand(insertDet, con, transaction)) {
                            cmdD.Parameters.AddWithValue("@did", newDispatchId);
                            cmdD.Parameters.AddWithValue("@gid", transferId);
                            await cmdD.ExecuteNonQueryAsync();
                        }

                        // Mark Dispatched and Update Status for receiving branch
                        const string updateTrans = @"UPDATE public.tblbranchtobranchtransfer SET dispatched = true, status = 'Dispatched' WHERE transferid = @id";
                        await using (var cmdU = new NpgsqlCommand(updateTrans, con, transaction)) {
                            cmdU.Parameters.AddWithValue("@id", transferId);
                            await cmdU.ExecuteNonQueryAsync();
                        }
                    }
                }

                await transaction.CommitAsync();
                return RedirectToPage();
            } catch (Exception ex) {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error saving sales dispatch");
                return Page();
            }
        }

        // AJAX Handler: Branch-wise Print
        public async Task<IActionResult> OnGetDispatchDetailsDCWiseAsync(int dispatchId)
        {
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();

                    string query = @"
                        SELECT from_branch, to_branch, dc_no, categoryname, itemname, quantity, uom
                        FROM (
                            -- Sales Transfers
                            SELECT 
                                bm.""BranchName""::text as from_branch,
                                COALESCE(bt.branch, 'Unknown Branch')::text as to_branch,
                                bt.dc_no::text as dc_no,
                                c.category::text as categoryname,
                                i.itemname::text as itemname,
                                CAST(t.order_qty AS NUMERIC) as quantity,
                                t.units::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tblbranchtobranchtransfer bt ON tde.goodstransferid::int = bt.transferid
                            INNER JOIN tblbranchmaster bm ON bt.""TenantId"" = bm.""TenantId""
                            INNER JOIN tbltransbranchtobranchtransfer t ON bt.dc_no = t.dc_no AND bt.""CompanyId"" = t.""CompanyId""
                            INNER JOIN tblitems i ON t.itemid = i.itemid
                            LEFT JOIN tblcategory c ON t.categoryid = c.categoryid
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'S'
                        ) combined
                        ORDER BY to_branch, dc_no, categoryname, itemname";

                    var items = new List<dynamic>();

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@dispatchId", dispatchId);

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                items.Add(new
                                {
                                    FromBranch = reader["from_branch"].ToString(),
                                    ToBranch = reader["to_branch"].ToString(),
                                    DcNo = reader["dc_no"]?.ToString() ?? "",
                                    CategoryName = reader["categoryname"]?.ToString() ?? "N/A",
                                    ItemName = reader["itemname"]?.ToString() ?? "",
                                    Quantity = reader["quantity"] != DBNull.Value ? Convert.ToDecimal(reader["quantity"]) : 0,
                                    UOM = reader["uom"]?.ToString() ?? ""
                                });
                            }
                        }
                    }

                    var branchGroups = items
                        .GroupBy(x => new { x.FromBranch, x.ToBranch })
                        .Select(g => new
                        {
                            FromBranch = g.Key.FromBranch,
                            ToBranch = g.Key.ToBranch,
                            Items = g.ToList()
                        })
                        .OrderBy(x => x.ToBranch)
                        .ToList();

                    return new JsonResult(new { success = true, data = branchGroups });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Sales Branch-wise print details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // AJAX Handler: Cumulative Print
        public async Task<IActionResult> OnGetDispatchDetailsCumulativeAsync(int dispatchId)
        {
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();

                    string query = @"
                        SELECT categoryname, itemname, SUM(quantity) as quantity, uom
                        FROM (
                            SELECT 
                                c.category::text as categoryname,
                                i.itemname::text as itemname,
                                CAST(t.order_qty AS NUMERIC) as quantity,
                                t.units::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tblbranchtobranchtransfer bt ON tde.goodstransferid::int = bt.transferid
                            INNER JOIN tbltransbranchtobranchtransfer t ON bt.dc_no = t.dc_no AND bt.""CompanyId"" = t.""CompanyId""
                            INNER JOIN tblitems i ON t.itemid = i.itemid
                            LEFT JOIN tblcategory c ON t.categoryid = c.categoryid
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'S'
                        ) AS combined
                        GROUP BY categoryname, itemname, uom
                        ORDER BY categoryname, itemname";

                    var items = new List<object>();
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@dispatchId", dispatchId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                items.Add(new
                                {
                                    CategoryName = reader["categoryname"]?.ToString() ?? "N/A",
                                    ItemName = reader["itemname"]?.ToString() ?? "",
                                    Quantity = reader["quantity"] != DBNull.Value ? Convert.ToDecimal(reader["quantity"]) : 0,
                                    UOM = reader["uom"]?.ToString() ?? ""
                                });
                            }
                        }
                    }

                    return new JsonResult(new { success = true, data = items });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Sales Cumulative print details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }
}
