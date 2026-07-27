using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration; 
using Microsoft.Extensions.Logging; 
using Npgsql; 
using NpgsqlTypes; 
using Microsoft.AspNetCore.Authorization;
using BigBakeryERP.Services; 
using System.Threading.Tasks; 

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DispatchEntryIcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DispatchEntryIcingModel> _logger;
        private readonly IPermissionService _permissionService;

        [BindProperty]
        public DispatchInput Input { get; set; }

        public List<DispatchRecord> DispatchList { get; set; }
        public List<SelectListItem> VehicleList { get; set; }
        public List<SelectListItem> EmployeeList { get; set; }
        
        // Mock data for checkboxes
        public List<CheckItem> IcingTransferItems { get; set; }
        public List<CheckItem> OrderCakeItems { get; set; }
        public List<CheckItem> InterIcingTransferItems { get; set; }


        public DispatchEntryIcingModel(IConfiguration configuration, ILogger<DispatchEntryIcingModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            DispatchList = new List<DispatchRecord>();
            VehicleList = new List<SelectListItem>();
            EmployeeList = new List<SelectListItem>();
            IcingTransferItems = new List<CheckItem>();
            OrderCakeItems = new List<CheckItem>();
            InterIcingTransferItems = new List<CheckItem>();
        }

        public async Task<IActionResult> OnGet()
        {
            if (!await _permissionService.CanViewAsync(User, "/DispatchEntry_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Initialize mock data inputs
            Input = new DispatchInput();

            // 1. Get CompanyId & IcingId
            Guid tenantId = Guid.Empty;
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid))
            {
                tenantId = claimGuid;
            }
            var companyId = GetCompanyIdFromTenant(tenantId);
            var icingId = GetIcingIdFromTenant(tenantId);

            _logger.LogInformation("DispatchEntry_Icing OnGet: tenantId={TenantId}, companyId={CompanyId}, icingId={IcingId}", tenantId, companyId, icingId);

            // 2. Load Dropdowns (Real DB)
            LoadVehicles(companyId);
            LoadEmployees(companyId);
            LoadOrderCakes(companyId, icingId);

            // 3. Load Dispatch List (Real DB)
            LoadDispatchList(companyId, icingId);

            // 4. Set Next Dispatch No
            long nextNo = GetNextDispatchNo(companyId);
            Input.DispatchNo = nextNo.ToString();
            // 5. Load Icing Transfers (Real Data + Debug)
            LoadIcingTransfers(companyId, icingId);

            return Page();
        }

        private void LoadVehicles(Guid companyId)
        {
            VehicleList = new List<SelectListItem>
            {
                new SelectListItem { Value = "", Text = "Select Vehicle" }
            };

            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    // User requested: VehicleID , VehicleNumber , CompanyId
                    string query = @"SELECT ""VehicleID"", ""VehicleNumber"" FROM tblvehiclemaster WHERE ""CompanyId"" = @companyId";
                    
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyId", NpgsqlDbType.Uuid).Value = companyId;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                VehicleList.Add(new SelectListItem
                                {
                                    Value = reader["VehicleID"].ToString(),
                                    Text = reader["VehicleNumber"].ToString()
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading vehicles");
            }
        }

        private void LoadEmployees(Guid companyId)
        {
            EmployeeList = new List<SelectListItem>
            {
                new SelectListItem { Value = "", Text = "Select Employee" }
            };

            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    string query = @"
                        SELECT e.""EmployeeId"", e.""EmployeeName""
                        FROM tblemployee e
                        INNER JOIN ""Users"" u ON e.""EmployeeId"" = u.""EmployeeId""
                        INNER JOIN tblrole r ON u.""EmpRoleId"" = CAST(r.roleid AS VARCHAR)
                        WHERE e.""CompanyId"" = @companyId 
                        AND e.""IsActive"" = true 
                        AND (r.rolename ILIKE '%Icing%' OR r.rolename ILIKE '%Chef%')
                        ORDER BY e.""EmployeeName""";
                    
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyId", NpgsqlDbType.Uuid).Value = companyId;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                EmployeeList.Add(new SelectListItem
                                {
                                    Value = reader["EmployeeId"].ToString(),
                                    Text = reader["EmployeeName"].ToString()
                                });
                            }
                        }
                    }

                    // Fallback to all active employees if no icing staff or chefs found
                    if (EmployeeList.Count == 1)
                    {
                        string fallbackQuery = @"SELECT ""EmployeeId"", ""EmployeeName"" FROM tblemployee WHERE ""CompanyId"" = @companyId AND ""IsActive"" = true ORDER BY ""EmployeeName""";
                        using (var cmd = new NpgsqlCommand(fallbackQuery, conn))
                        {
                            cmd.Parameters.Add("@companyId", NpgsqlDbType.Uuid).Value = companyId;
                            using (var reader = cmd.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    EmployeeList.Add(new SelectListItem
                                    {
                                        Value = reader["EmployeeId"].ToString(),
                                        Text = reader["EmployeeName"].ToString()
                                    });
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading employees");
            }
        }

        private void LoadOrderCakes(Guid companyId, Guid? icingId)
        {
            OrderCakeItems = new List<CheckItem>();
            if (companyId == Guid.Empty) return;

            _logger.LogInformation("LoadOrderCakes started: companyId={CompanyId}, icingId={IcingId}", companyId, icingId);
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();

                    // Restrict logic to the branch's primary icing unit ID
                    string query = @"
                        SELECT o.orderid, o.orderno, bm.""BranchCode""
                        FROM tblorder o
                        INNER JOIN tblordersummary os ON o.orderid = os.orderid
                        LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                        WHERE o.""CompanyId"" = @companyid 
                        AND os.deliverstatus IN ('Transit', 'Icing', 'Production')
                        AND o.pbranch = 'I'
                        AND (os.productionid = @icingId OR (os.productionid IS NULL AND bm.icingid = @icingId) OR @icingId IS NULL)
                        ORDER BY o.orderno";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        cmd.Parameters.Add("@icingId", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)icingId ?? DBNull.Value;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string orderId = reader["orderid"].ToString();
                                string orderNo = reader["orderno"].ToString();
                                string branchCode = reader["BranchCode"]?.ToString() ?? "";
                                string displayName = $"{orderNo} - {branchCode}";

                                OrderCakeItems.Add(new CheckItem
                                {
                                    Id = orderId,
                                    Name = displayName,
                                    IsChecked = false,
                                    BranchCode = branchCode
                                });
                            }
                        }
                    }
                }
                _logger.LogInformation("LoadOrderCakes finished: Loaded {Count} items", OrderCakeItems.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading order cakes in LoadOrderCakes: {Message}", ex.Message);
            }
        }

        private void LoadDispatchList(Guid companyId, Guid? icingId)
        {
            DispatchList = new List<DispatchRecord>();
            if (companyId == Guid.Empty) return;

            _logger.LogInformation("LoadDispatchList started: companyId={CompanyId}, icingId={IcingId}", companyId, icingId);
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();

                    // Restrict filter to the branch's primary icing unit ID
                    string query = @"
                        SELECT dispatchid, dispatchdate, vehicleno, employee, 
                                checkintime, checkouttime, checkinstatus, checkoutstatus
                        FROM tbldispatchentry
                        WHERE ""CompanyId"" = @companyid
                          AND ""from"" = 'Icing'
                          AND (productionid = @icingId OR @icingId IS NULL)
                        ORDER BY dispatchdate DESC
                        LIMIT 50"; 

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        cmd.Parameters.Add("@icingId", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)icingId ?? DBNull.Value;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var dDate = reader["dispatchdate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["dispatchdate"]);
                                var checkIn = reader["checkintime"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(reader["checkintime"]);
                                var checkOut = reader["checkouttime"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(reader["checkouttime"]);
                                
                                string timeDetail = "";
                                if (checkIn.HasValue) timeDetail += checkIn.Value.ToString("dd/MM/yyyy HH:mm:ss");
                                timeDetail += " / ";
                                if (checkOut.HasValue) timeDetail += checkOut.Value.ToString("dd/MM/yyyy HH:mm:ss");
                                
                                DispatchList.Add(new DispatchRecord
                                {
                                    Id = Convert.ToInt32(reader["dispatchid"]),
                                    DispatchDate = dDate.ToString("dd/MM/yyyy HH:mm:ss"),
                                    VehicleNo = reader["vehicleno"]?.ToString() ?? "",
                                    EmpName = reader["employee"]?.ToString() ?? "",
                                    CheckInStatus = reader["checkinstatus"]?.ToString() == "Y", 
                                    CheckOutStatus = reader["checkoutstatus"]?.ToString() == "Y",
                                    TimeDetail = timeDetail
                                });
                            }
                        }
                    }
                }
                _logger.LogInformation("LoadDispatchList finished: Loaded {Count} dispatches", DispatchList.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading dispatch list: {Message}", ex.Message);
            }
        }

        private long GetNextDispatchNo(Guid companyId)
        {
            long nextNo = 1;
            if (companyId == Guid.Empty) return nextNo;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    string query = @"SELECT MAX(dispatchno) FROM tbldispatchentry WHERE ""CompanyId"" = @companyid";
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        var result = cmd.ExecuteScalar();
                        if (result != null && result != DBNull.Value)
                        {
                            nextNo = Convert.ToInt64(result) + 1;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching next dispatch no");
            }
            return nextNo;
        }

        private Guid GetCompanyIdFromTenant(Guid tenantId)
        {
            if (tenantId == Guid.Empty) return Guid.Empty;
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching CompanyId from TenantId");
                var companyClaim = User.FindFirst("CompanyId")?.Value;
                if (Guid.TryParse(companyClaim, out Guid companyId)) return companyId;
            }
            return Guid.Empty;
        }

        private Guid? GetIcingIdFromTenant(Guid tenantId)
        {
            if (tenantId == Guid.Empty) return null;
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    string query = @"SELECT icingid, productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid LIMIT 1";
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@tid", tenantId);
                        using (var reader = cmd.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                Guid? icingId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
                                if (icingId == Guid.Empty) icingId = null;

                                Guid? productionId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
                                if (productionId == Guid.Empty) productionId = null;

                                return icingId ?? productionId ?? tenantId;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching icingid from TenantId");
            }
            return null;
        }

        private void LoadIcingTransfers(Guid companyId, Guid? icingId)
        {
            IcingTransferItems = new List<CheckItem>();
            InterIcingTransferItems = new List<CheckItem>();
            if (companyId == Guid.Empty) return;

            _logger.LogInformation("LoadIcingTransfers started: companyId={CompanyId}, icingId={IcingId}", companyId, icingId);
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();

                    // Restrict to the branch's primary icing unit ID
                    string query = @"
                        SELECT p_id, dc_no, branchcode
                        FROM tblgoodstransfer
                        WHERE ""CompanyId"" = @companyid
                          AND transferby = 'I'
                          AND (dispatched = false OR dispatched IS NULL)
                          AND (productionid = @icingId OR @icingId IS NULL)
                        ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        cmd.Parameters.Add("@icingId", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)icingId ?? DBNull.Value;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string id = reader["p_id"].ToString();
                                string dcNo = reader["dc_no"]?.ToString() ?? "";
                                string bCode = reader["branchcode"]?.ToString() ?? "";
                                
                                string displayName = $"{dcNo} - {bCode}";

                                IcingTransferItems.Add(new CheckItem
                                {
                                    Id = id,
                                    Name = displayName,
                                    IsChecked = false
                                });
                            }
                        }
                    }
                }
                _logger.LogInformation("LoadIcingTransfers finished: Loaded {Count} items", IcingTransferItems.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading icing transfers: {Message}", ex.Message);
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            _logger.LogInformation("OnPostAsync Started (Icing). DispatchNo: {DispatchNo}", Input?.DispatchNo);

            Guid tenantId = Guid.Empty;
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid)) tenantId = claimGuid;
            var companyId = GetCompanyIdFromTenant(tenantId);
            var icingId = GetIcingIdFromTenant(tenantId);
            
            LoadVehicles(companyId);
            LoadEmployees(companyId);
            LoadOrderCakes(companyId, icingId); 
            LoadIcingTransfers(companyId, icingId);

            if (!ModelState.IsValid)
            {
                return Page();
            }

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    
                    using (var transaction = await conn.BeginTransactionAsync())
                    {
                        try
                        {
                            string vehicleNo = "";
                            string empName = "";

                            using (var cmdV = new NpgsqlCommand(@"SELECT ""VehicleNumber"" FROM tblvehiclemaster WHERE ""VehicleID"" = @vid", conn, transaction))
                            {
                                if (int.TryParse(Input.VehicleId, out int vid))
                                {
                                    cmdV.Parameters.AddWithValue("@vid", vid);
                                    var res = await cmdV.ExecuteScalarAsync();
                                    vehicleNo = res?.ToString() ?? "";
                                }
                            }

                            using (var cmdE = new NpgsqlCommand(@"SELECT ""EmployeeName"" FROM tblemployee WHERE ""EmployeeId"" = @eid", conn, transaction))
                            {
                                if (Guid.TryParse(Input.EmployeeId, out Guid eid))
                                {
                                    cmdE.Parameters.AddWithValue("@eid", eid);
                                    var res = await cmdE.ExecuteScalarAsync();
                                    empName = res?.ToString() ?? "";
                                }
                            }

                            // Fetch Branch Identifiers
                            Guid? dbIcingId = null;
                            Guid? productionId = null;
                            using (var cmdP = new NpgsqlCommand(@"SELECT icingid, productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid", conn, transaction))
                            {
                                cmdP.Parameters.AddWithValue("@tid", tenantId);
                                using (var pReader = await cmdP.ExecuteReaderAsync())
                                {
                                    if (await pReader.ReadAsync())
                                    {
                                        if (!pReader.IsDBNull(0)) dbIcingId = pReader.GetGuid(0);
                                        if (!pReader.IsDBNull(1)) productionId = pReader.GetGuid(1);
                                    }
                                }
                            }

                            int newDispatchId = 0;
                            // UPDATED: Added "from" and "productionid" columns
                            string insertDispatch = @"
                                INSERT INTO tbldispatchentry (
                                    dispatchno, dispatchdate, vehicleno, employee, 
                                    checkinstatus, checkoutstatus, invoicestatus, ""CompanyId"", ""from"", productionid
                                ) VALUES (
                                    @dno, @date, @vno, @emp, 
                                    'N', 'N', 'N', @cid, 'Icing', @pid
                                ) RETURNING dispatchid";

                            using (var cmd = new NpgsqlCommand(insertDispatch, conn, transaction))
                            {
                                cmd.Parameters.AddWithValue("@dno", int.Parse(Input.DispatchNo));
                                cmd.Parameters.AddWithValue("@date", DateTime.Now);
                                cmd.Parameters.AddWithValue("@vno", vehicleNo);
                                cmd.Parameters.AddWithValue("@emp", empName);
                                cmd.Parameters.AddWithValue("@cid", companyId);
                                cmd.Parameters.AddWithValue("@pid", (object?)dbIcingId ?? (object?)productionId ?? (object?)tenantId ?? DBNull.Value);
                                
                                newDispatchId = (int)await cmd.ExecuteScalarAsync();
                            }

                            string insertTrans = @"
                                INSERT INTO tbltransdispatchentry (
                                    dispatchid, goodstransferid, goodstype, bcode
                                ) VALUES (
                                    @did, @gid, @gtype, @bcode
                                )";
                            
                            // UPDATED: p_id
                            string updateDispatchStatus = @"
                                UPDATE tblgoodstransfer 
                                SET dispatched = true 
                                WHERE p_id = @gid";

                            foreach (var key in Request.Form.Keys)
                            {
                                if (key.StartsWith("prod_")) 
                                {
                                    // Icing Item
                                    string idStr = key.Substring(5); 
                                    int gId = int.Parse(idStr);

                                    using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                    {
                                        cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                        cmdT.Parameters.AddWithValue("@gid", gId);
                                        cmdT.Parameters.AddWithValue("@gtype", "I"); 
                                        cmdT.Parameters.AddWithValue("@bcode", ""); 
                                        await cmdT.ExecuteNonQueryAsync();
                                    }

                                    // Mark as dispatched
                                    using (var cmdU = new NpgsqlCommand(updateDispatchStatus, conn, transaction))
                                    {
                                        cmdU.Parameters.AddWithValue("@gid", gId);
                                        await cmdU.ExecuteNonQueryAsync();
                                    }
                                }
                                else if (key.StartsWith("order_"))
                                {
                                    // order item
                                    string idStr = key.Substring(6); 
                                    var orderItem = OrderCakeItems.FirstOrDefault(x => x.Id == idStr);
                                    string bcode = orderItem?.BranchCode ?? ""; 

                                    using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                    {
                                        cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                        cmdT.Parameters.AddWithValue("@gid", int.Parse(idStr));
                                        cmdT.Parameters.AddWithValue("@gtype", "O");
                                        cmdT.Parameters.AddWithValue("@bcode", bcode);
                                        await cmdT.ExecuteNonQueryAsync();
                                    }

                                    // UPDATED: Mark Order as Dispatched (so it leaves Transit)
                                    string updateOrderStatus = @"UPDATE tblordersummary SET deliverstatus = 'Dispatched' WHERE orderid = @oid";
                                    using (var cmdO = new NpgsqlCommand(updateOrderStatus, conn, transaction))
                                    {
                                        cmdO.Parameters.AddWithValue("@oid", int.Parse(idStr));
                                        await cmdO.ExecuteNonQueryAsync();
                                    }
                                }
                            }
                            
                            await transaction.CommitAsync();
                            return RedirectToPage();
                        }
                        catch (Exception ex)
                        {
                            await transaction.RollbackAsync();
                            _logger.LogError(ex, "Transaction failed inside OnPostAsync");
                            throw;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving dispatch in OnPostAsync main catch block");
            }

            return Page();
        }
        // AJAX Handler: Branch-wise Print (Combining Bakery and Orders)
        public async Task<IActionResult> OnGetDispatchDetailsBranchWiseAsync(int dispatchId)
        {
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();

                    string query = @"
                        SELECT from_branch, to_branch, dc_no, categoryname, itemname, quantity, uom, type
                        FROM (
                            -- Icing Transfers (Bakery)
                            SELECT 
                                COALESCE(i_src.icingname, 'Icing')::text as from_branch,
                                COALESCE(g.branch, 'Unknown Branch')::text as to_branch,
                                g.dc_no::text as dc_no,
                                c.category::text as categoryname,
                                i.itemname::text as itemname,
                                CAST(t.received_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", t.units)::text as uom,
                                'Bakery'::text as type
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblicing i_src ON de.productionid = i_src.icingid
                            INNER JOIN tblgoodstransfer g ON tde.goodstransferid::int = g.p_id
                            INNER JOIN tbltransgoodstransfer t ON g.dc_no = t.dc_no AND g.""CompanyId"" = t.""CompanyId""
                            INNER JOIN tblitems i ON t.itemid = i.itemid
                            LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN t.units ~ '^[0-9]+$' THEN CAST(t.units AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = t.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'I'

                            UNION ALL

                            -- Order Cake Transfers
                            SELECT 
                                COALESCE(i_src.icingname, 'Icing')::text as from_branch,
                                COALESCE(bm.""BranchName"", tde.bcode, 'Unknown Branch')::text as to_branch,
                                o.orderno::text as dc_no,
                                cattype::text as categoryname,
                                setnarration::text as itemname,
                                CAST(qty AS NUMERIC) as quantity,
                                'PCS'::text as uom,
                                'Order'::text as type
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblicing i_src ON de.productionid = i_src.icingid
                            INNER JOIN tblorder o ON tde.goodstransferid::int = o.orderid
                            INNER JOIN tbltransorder tord ON o.orderid = tord.orderid
                            LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'O'
                        ) combined
                        ORDER BY to_branch, dc_no, categoryname";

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
                                    DcNo = reader["dc_no"].ToString(),
                                    CategoryName = reader["categoryname"]?.ToString() ?? "N/A",
                                    ItemName = reader["itemname"]?.ToString() ?? "",
                                    Quantity = reader["quantity"] != DBNull.Value ? Convert.ToDecimal(reader["quantity"]) : 0,
                                    UOM = reader["uom"]?.ToString() ?? "",
                                    Type = reader["type"].ToString()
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
                _logger.LogError(ex, "Error fetching Icing Branch-wise details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // AJAX Handler: Cumulative Print
        public async Task<IActionResult> OnGetCumulativePrintAsync(int dispatchId)
        {
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();

                    // Combined Query for both Icing Transfers and Orders
                    string query = @"
                        SELECT categoryname, itemname, SUM(quantity) as quantity, uom
                        FROM (
                            -- Icing Transfers
                            SELECT 
                                c.category::text as categoryname,
                                i.itemname::text as itemname,
                                CAST(t.received_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", t.units)::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tblgoodstransfer g ON tde.goodstransferid::int = g.p_id
                            INNER JOIN tbltransgoodstransfer t ON g.dc_no = t.dc_no AND g.""CompanyId"" = t.""CompanyId""
                            INNER JOIN tblitems i ON t.itemid = i.itemid
                            LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN t.units ~ '^[0-9]+$' THEN CAST(t.units AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = t.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'I'

                            UNION ALL

                            -- Cake Orders
                            SELECT 
                                tr.cattype::text as categoryname,
                                tr.setnarration::text as itemname,
                                CAST(tr.qty AS NUMERIC) as quantity,
                                'PCS'::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbltransorder tr ON tde.goodstransferid::int = tr.orderid
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'O'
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
                _logger.LogError(ex, "Error fetching Cumulative print details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }
}
