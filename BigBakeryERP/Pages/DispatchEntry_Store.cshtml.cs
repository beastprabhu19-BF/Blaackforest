using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration; 
using Microsoft.Extensions.Logging; 
using Npgsql; 
using NpgsqlTypes; 
using BigBakeryERP.Services; 
using System.Threading.Tasks; 
using Microsoft.AspNetCore.Authorization;
using System.Linq;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DispatchEntryStoreModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DispatchEntryStoreModel> _logger;
        private readonly IPermissionService _permissionService;

        [BindProperty]
        public DispatchInput Input { get; set; }

        public List<DispatchRecord> DispatchList { get; set; }
        public List<SelectListItem> VehicleList { get; set; }
        public List<SelectListItem> EmployeeList { get; set; }
        
        // Data for checkboxes - SEPARATED
        public List<CheckItem> ProductionTransferItems { get; set; }
        public List<CheckItem> BranchTransferItems { get; set; }
        public List<CheckItem> IcingTransferItems { get; set; }
        public List<CheckItem> StoreToStoreTransferItems { get; set; }


        public DispatchEntryStoreModel(IConfiguration configuration, ILogger<DispatchEntryStoreModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            DispatchList = new List<DispatchRecord>();
            VehicleList = new List<SelectListItem>();
            EmployeeList = new List<SelectListItem>();
            ProductionTransferItems = new List<CheckItem>();
            BranchTransferItems = new List<CheckItem>();
            IcingTransferItems = new List<CheckItem>();
            StoreToStoreTransferItems = new List<CheckItem>();
        }

        public async Task<IActionResult> OnGet()
        {
            // permission check for Store dispatch page
            if (!await _permissionService.CanViewAsync(User, "/DispatchEntry_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Initialize inputs
            Input = new DispatchInput();

            // 1. Get CompanyId
            Guid tenantId = Guid.Empty;
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid))
            {
                tenantId = claimGuid;
            }
            var companyId = GetCompanyIdFromTenant(tenantId);

            // 2. Load Dropdowns
            LoadVehicles(companyId);
            LoadEmployees(companyId);

            // 3. Load Dispatch List
            LoadDispatchList(companyId);

            // 4. Set Next Dispatch No
            long nextNo = GetNextDispatchNo(companyId);
            Input.DispatchNo = nextNo.ToString();

            // 5. Load Store Transfers
            LoadStoreTransfers(companyId); 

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
                    string query = @"SELECT ""VehicleID"", ""VehicleNumber"" FROM tblvehiclemaster WHERE ""CompanyId"" = @companyId";
                    
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyId", companyId);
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
                        AND r.rolename ILIKE '%Store Manager%'
                        ORDER BY e.""EmployeeName""";
                    
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyId", companyId);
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

                    // Fallback to all active employees if no Store Managers found
                    if (EmployeeList.Count == 1)
                    {
                        string fallbackQuery = @"SELECT ""EmployeeId"", ""EmployeeName"" FROM tblemployee WHERE ""CompanyId"" = @companyId AND ""IsActive"" = true ORDER BY ""EmployeeName""";
                        using (var cmd = new NpgsqlCommand(fallbackQuery, conn))
                        {
                            cmd.Parameters.AddWithValue("@companyId", companyId);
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

        private void LoadDispatchList(Guid companyId)
        {
            DispatchList = new List<DispatchRecord>();
            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    Guid? storeId = null;
                    var claimVal = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(claimVal, out var tenantId))
                    {
                        string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                        using (var prodCmd = new NpgsqlCommand(storeSql, conn))
                        {
                            prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var result = prodCmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                storeId = (Guid)result;
                            }
                        }
                    }

                    string query = @"
                        SELECT dispatchid, dispatchdate, vehicleno, employee, 
                               checkintime, checkouttime, checkinstatus, checkoutstatus
                        FROM tbldispatchentry
                        WHERE ""CompanyId"" = @companyid
                          AND ""from"" = 'Store'";

                     if (storeId.HasValue)
                     {
                         // query += " AND storeid = @storeid"; 
                     }

                    query += " ORDER BY dispatchdate DESC LIMIT 50";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyid", companyId);
                        if (storeId.HasValue)
                        {
                            // cmd.Parameters.Add("@storeid", NpgsqlDbType.Uuid).Value = storeId.Value;
                        }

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
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading dispatch list");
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
                        cmd.Parameters.AddWithValue("@companyid", companyId);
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

        private void LoadStoreTransfers(Guid companyId)
        {
            ProductionTransferItems = new List<CheckItem>();
            BranchTransferItems = new List<CheckItem>();
            IcingTransferItems = new List<CheckItem>();
            StoreToStoreTransferItems = new List<CheckItem>();

            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    
                    Guid? storeId = null;
                    var claimVal = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(claimVal, out var tenantId))
                    {
                        string storeSql = "SELECT storeid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                        using (var prodCmd = new NpgsqlCommand(storeSql, conn))
                        {
                            prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var result = prodCmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                storeId = (Guid)result;
                            }
                        }
                    }

                    // 1. Production Transfers (tblstoreproductiontransfer)
                    // PK is transfer_id
                    // Using status column: Initial status is 'Transferred'
                    string prodQuery = @"
                        SELECT transfer_id, dc_no, production_name
                        FROM tblstoreproductiontransfer
                        WHERE ""CompanyId"" = @companyid
                          AND status = 'Transferred'";
                    
                    if (storeId.HasValue) prodQuery += " AND storeid = @storeid";
                    prodQuery += " ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(prodQuery, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyid", companyId);
                        if (storeId.HasValue) cmd.Parameters.AddWithValue("@storeid", storeId.Value);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string id = "PROD_" + reader["transfer_id"].ToString();
                                string dcNo = reader["dc_no"]?.ToString() ?? "";
                                string prodName = reader["production_name"]?.ToString() ?? "";
                                
                                string displayName = $"{dcNo} - {prodName} (Prod)";

                                ProductionTransferItems.Add(new CheckItem
                                {
                                    Id = id,
                                    Name = displayName,
                                    IsChecked = false
                                });
                            }
                        }
                    }

                    // 2. Branch Transfers (tblstockgoodstransfer)
                    // PK is likely NOT transfer_id. Using dc_no as unique identifier for now.
                    // Using status column: Initial status is 'Transferred'
                    string branchQuery = @"
                        SELECT dc_no, branch
                        FROM tblstockgoodstransfer
                        WHERE ""CompanyId"" = @companyid
                          AND status = 'Transferred'";
                    
                    if (storeId.HasValue) branchQuery += " AND storeid = @storeid";
                    branchQuery += " ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(branchQuery, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyid", companyId);
                        if (storeId.HasValue) cmd.Parameters.AddWithValue("@storeid", storeId.Value);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                // We use dc_no as the ID part. It acts as the key.
                                string dcNo = reader["dc_no"]?.ToString() ?? "";
                                string id = "STOCK_" + dcNo;
                                string branchName = reader["branch"]?.ToString() ?? "";
                                
                                string displayName = $"{dcNo} - {branchName} (Branch)";

                                BranchTransferItems.Add(new CheckItem
                                {
                                    Id = id,
                                    Name = displayName,
                                    IsChecked = false
                                });
                            }
                        }
                    }

                    // 3. Icing Transfers (tblstoretoicingtransfer)
                    string icingQuery = @"
                        SELECT transfer_id, dc_no, icing_name
                        FROM tblstoretoicingtransfer
                        WHERE ""CompanyId"" = @companyid
                          AND status = 'Transferred'";
                    
                    if (storeId.HasValue) icingQuery += " AND storeid = @storeid";
                    icingQuery += " ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(icingQuery, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyid", companyId);
                        if (storeId.HasValue) cmd.Parameters.AddWithValue("@storeid", storeId.Value);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string id = "ICING_" + reader["transfer_id"].ToString();
                                string dcNo = reader["dc_no"]?.ToString() ?? "";
                                string icingName = reader["icing_name"]?.ToString() ?? "";
                                
                                string displayName = $"{dcNo} - {icingName} (Icing)";

                                IcingTransferItems.Add(new CheckItem
                                {
                                    Id = id,
                                    Name = displayName,
                                    IsChecked = false
                                });
                            }
                        }
                    }

                    // 4. Store to Store Transfers (tblstoretransfer)
                    string storeQuery = @"
                        SELECT transfer_id, dc_no, to_store_name
                        FROM public.tblstoretransfer
                        WHERE ""CompanyId"" = @companyid
                          AND status = 'Transferred'";
                    
                    if (storeId.HasValue) storeQuery += " AND from_storeid = @storeid";
                    storeQuery += " ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(storeQuery, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyid", companyId);
                        if (storeId.HasValue) cmd.Parameters.AddWithValue("@storeid", storeId.Value);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string id = "S2S_" + reader["transfer_id"].ToString();
                                string dcNo = reader["dc_no"]?.ToString() ?? "";
                                string toName = reader["to_store_name"]?.ToString() ?? "";
                                
                                string displayName = $"{dcNo} - {toName} (Store)";

                                StoreToStoreTransferItems.Add(new CheckItem
                                {
                                    Id = id,
                                    Name = displayName,
                                    IsChecked = false
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading store transfers");
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            Guid tenantId = Guid.Empty;
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid)) tenantId = claimGuid;
            var companyId = GetCompanyIdFromTenant(tenantId);
            
            LoadVehicles(companyId);
            LoadEmployees(companyId);
            LoadStoreTransfers(companyId);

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

                            // Insert into tbldispatchentry
                            // Store context: "from" = 'Store'. 
                            int newDispatchId = 0;
                            string insertDispatch = @"
                                INSERT INTO tbldispatchentry (
                                    dispatchno, dispatchdate, vehicleno, employee, 
                                    checkinstatus, checkoutstatus, invoicestatus, ""CompanyId"", ""from"", productionid
                                ) VALUES (
                                    @dno, @date, @vno, @emp, 
                                    'N', 'N', 'N', @cid, 'Store', @pid
                                ) RETURNING dispatchid";

                            using (var cmd = new NpgsqlCommand(insertDispatch, conn, transaction))
                            {
                                cmd.Parameters.AddWithValue("@dno", int.Parse(Input.DispatchNo));
                                cmd.Parameters.AddWithValue("@date", DateTime.Now);
                                cmd.Parameters.AddWithValue("@vno", vehicleNo);
                                cmd.Parameters.AddWithValue("@emp", empName);
                                cmd.Parameters.AddWithValue("@cid", companyId);
                                cmd.Parameters.AddWithValue("@pid", tenantId); // Using tenantId as productionid (Source ID)
                                
                                newDispatchId = (int)await cmd.ExecuteScalarAsync();
                            }

                            string insertTrans = @"
                                INSERT INTO tbltransdispatchentry (
                                    dispatchid, goodstransferid, goodstype, bcode
                                ) VALUES (
                                    @did, @gid, @gtype, @bcode
                                )";

                            string updateProdStatus = @"
                                UPDATE tblstoreproductiontransfer
                                SET status = 'Dispatched' 
                                WHERE transfer_id = @gid";

                            string updateStockStatus = @"
                                UPDATE tblstockgoodstransfer
                                SET status = 'Dispatched' 
                                WHERE dc_no = @dcNo";

                            string updateIcingStatus = @"
                                UPDATE tblstoretoicingtransfer
                                SET status = 'Dispatched' 
                                WHERE transfer_id = @gid";

                            string updateS2SStatus = @"
                                UPDATE public.tblstoretransfer
                                SET status = 'Dispatched' 
                                WHERE transfer_id = @gid";

                            foreach (var key in Request.Form.Keys)
                            {
                                if (key.StartsWith("store_"))
                                {
                                    string idStr = key.Substring(6); // remove "store_"
                                    // idStr will be PROD_123 or STOCK_5
                                    
                                    string[] parts = idStr.Split('_');
                                    if(parts.Length == 2)
                                    {
                                        string type = parts[0]; // PROD or STOCK
                                        string value = parts[1]; // ID or DC No
                                        
                                        string goodsType = "";
                                        
                                        if (type == "PROD")
                                        {
                                            // PROD uses integer transfer_id
                                            if(int.TryParse(value, out int gId))
                                            {
                                                goodsType = "P"; 
                                                
                                                // Record mapping
                                                using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                                {
                                                    cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                                    cmdT.Parameters.AddWithValue("@gid", gId); // Transfer ID
                                                    cmdT.Parameters.AddWithValue("@gtype", goodsType);
                                                    cmdT.Parameters.AddWithValue("@bcode", ""); 
                                                    await cmdT.ExecuteNonQueryAsync();
                                                }

                                                // Update status
                                                using (var cmdU = new NpgsqlCommand(updateProdStatus, conn, transaction))
                                                {
                                                    cmdU.Parameters.AddWithValue("@gid", gId);
                                                    await cmdU.ExecuteNonQueryAsync();
                                                }
                                            }
                                        }
                                        else if (type == "STOCK")
                                        {
                                            // STOCK uses dc_no string.
                                            // dispatch entry table expects int goodstransferid.
                                            // We assume dc_no is parsable to int (as verified in generation logic).
                                            // If it contains "DC-", we must strip it or handle it.
                                            // Generation logic in StoreAcceptTransfer: COALESCE(MAX(CAST(dc_no AS INTEGER)), 0) + 1
                                            // So it looks like it IS just a number stored as text.
                                            // If it fails to parse, we log/skip?
                                            
                                            // We update based on string dc_no
                                            if (int.TryParse(value, out int dcNb))
                                            {
                                                goodsType = "B";

                                                // Record mapping (Using INT version of DC No as ID)
                                                using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                                {
                                                    cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                                    cmdT.Parameters.AddWithValue("@gid", dcNb); // Using DC No as ID
                                                    cmdT.Parameters.AddWithValue("@gtype", goodsType);
                                                    cmdT.Parameters.AddWithValue("@bcode", ""); 
                                                    await cmdT.ExecuteNonQueryAsync();
                                                }

                                                // Update status (Using String version of DC No)
                                                using (var cmdU = new NpgsqlCommand(updateStockStatus, conn, transaction))
                                                {
                                                    cmdU.Parameters.AddWithValue("@dcNo", value); // Pass original string
                                                    await cmdU.ExecuteNonQueryAsync();
                                                }
                                            }
                                        }
                                        else if (type == "ICING")
                                        {
                                            if(int.TryParse(value, out int gId))
                                            {
                                                goodsType = "I"; // Using 'I' for Icing

                                                // Record mapping
                                                using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                                {
                                                    cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                                    cmdT.Parameters.AddWithValue("@gid", gId); 
                                                    cmdT.Parameters.AddWithValue("@gtype", goodsType);
                                                    cmdT.Parameters.AddWithValue("@bcode", ""); 
                                                    await cmdT.ExecuteNonQueryAsync();
                                                }

                                                // Update status
                                                using (var cmdU = new NpgsqlCommand(updateIcingStatus, conn, transaction))
                                                {
                                                    cmdU.Parameters.AddWithValue("@gid", gId);
                                                    await cmdU.ExecuteNonQueryAsync();
                                                }
                                            }
                                        }
                                        else if (type == "S2S")
                                        {
                                            if(int.TryParse(value, out int gId))
                                            {
                                                goodsType = "S"; // Using 'S' for Store to Store

                                                // Record mapping
                                                using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                                {
                                                    cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                                    cmdT.Parameters.AddWithValue("@gid", gId); 
                                                    cmdT.Parameters.AddWithValue("@gtype", goodsType);
                                                    cmdT.Parameters.AddWithValue("@bcode", ""); 
                                                    await cmdT.ExecuteNonQueryAsync();
                                                }

                                                // Update status
                                                using (var cmdU = new NpgsqlCommand(updateS2SStatus, conn, transaction))
                                                {
                                                    cmdU.Parameters.AddWithValue("@gid", gId);
                                                    await cmdU.ExecuteNonQueryAsync();
                                                }
                                            }
                                        }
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
                _logger.LogError(ex, "Error saving dispatch");
            }

            return Page();
        }

        // AJAX Handler: Branch-wise Print (formerly DC-wise)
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
                            -- Production transfers
                            SELECT 
                                COALESCE(s_src.storename, bm_src.""BranchName"", 'Store')::text as from_branch,
                                COALESCE(p.production_name, 'Unknown Production')::text as to_branch,
                                p.dc_no::text as dc_no,
                                c.""IngreCategory""::text as categoryname,
                                i.""IngredientName""::text as itemname,
                                CAST(t.transfer_qty AS NUMERIC) as quantity,
                                t.unit::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblbranchmaster bm_src ON de.productionid = bm_src.""TenantId""
                            LEFT JOIN tblstore s_src ON (de.productionid = s_src.storeid OR bm_src.storeid = s_src.storeid)
                            INNER JOIN tblstoreproductiontransfer p ON tde.goodstransferid::int = p.transfer_id
                            INNER JOIN tbltransstoreproductiontransfer t ON p.transfer_id = t.transfer_id
                            INNER JOIN tblingridents i ON t.itemid = i.""IngridID""
                            LEFT JOIN tblingridentscategory c ON t.categoryid = c.""IngCatID""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'P'

                            UNION ALL

                            -- Branch transfers
                            SELECT 
                                COALESCE(s_src.storename, bm_src.""BranchName"", 'Store')::text as from_branch,
                                COALESCE(s.branch, 'Unknown Branch')::text as to_branch,
                                s.dc_no::text as dc_no,
                                c.""IngreCategory""::text as categoryname,
                                i.""IngredientName""::text as itemname,
                                CAST(t.received_qty AS NUMERIC) as quantity,
                                t.units::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblbranchmaster bm_src ON de.productionid = bm_src.""TenantId""
                            LEFT JOIN tblstore s_src ON (de.productionid = s_src.storeid OR bm_src.storeid = s_src.storeid)
                            INNER JOIN tblstockgoodstransfer s ON TRIM(tde.goodstransferid::text) = TRIM(s.dc_no::text)
                            INNER JOIN tbltransstockgoodstransfer t ON s.dc_no = t.dc_no
                            INNER JOIN tblingridents i ON t.itemid = i.""IngridID""
                            LEFT JOIN tblingridentscategory c ON t.categoryid = c.""IngCatID""
                            WHERE tde.dispatchid = @dispatchId AND (tde.goodstype = 'B' OR tde.goodstype IS NULL)

                            UNION ALL

                            -- Icing transfers
                            SELECT 
                                COALESCE(s_src.storename, bm_src.""BranchName"", 'Store')::text as from_branch,
                                COALESCE(ic.icing_name, 'Unknown Icing')::text as to_branch,
                                ic.dc_no::text as dc_no,
                                c.""IngreCategory""::text as categoryname,
                                i.""IngredientName""::text as itemname,
                                CAST(t.transfer_qty AS NUMERIC) as quantity,
                                t.unit::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblbranchmaster bm_src ON de.productionid = bm_src.""TenantId""
                            LEFT JOIN tblstore s_src ON (de.productionid = s_src.storeid OR bm_src.storeid = s_src.storeid)
                            INNER JOIN tblstoretoicingtransfer ic ON tde.goodstransferid::int = ic.transfer_id
                            INNER JOIN tbltransstoretoicingtransfer t ON ic.transfer_id = t.transfer_id
                            INNER JOIN tblingridents i ON t.itemid = i.""IngridID""
                            LEFT JOIN tblingridentscategory c ON t.categoryid = c.""IngCatID""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'I'

                            UNION ALL

                            -- Store transfers
                            SELECT 
                                COALESCE(s_src.storename, bm_src.""BranchName"", 'Store')::text as from_branch,
                                COALESCE(st.to_store_name, 'Unknown Store')::text as to_branch,
                                st.dc_no::text as dc_no,
                                c.""IngreCategory""::text as categoryname,
                                i.""IngredientName""::text as itemname,
                                CAST(t.transfer_qty AS NUMERIC) as quantity,
                                t.unit::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblbranchmaster bm_src ON de.productionid = bm_src.""TenantId""
                            LEFT JOIN tblstore s_src ON (de.productionid = s_src.storeid OR bm_src.storeid = s_src.storeid)
                            INNER JOIN public.tblstoretransfer st ON tde.goodstransferid::int = st.transfer_id
                            INNER JOIN public.tbltransstoretransfer t ON st.transfer_id = t.transfer_id
                            INNER JOIN tblingridents i ON t.itemid = i.""IngridID""
                            LEFT JOIN tblingridentscategory c ON t.categoryid = c.""IngCatID""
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

                    // Group by BranchName in Memory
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
                _logger.LogError(ex, "Error fetching Branch-wise print details");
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
                                c.""IngreCategory""::text as categoryname,
                                i.""IngredientName""::text as itemname,
                                CAST(t.transfer_qty AS NUMERIC) as quantity,
                                t.unit::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tblstoreproductiontransfer spt ON tde.goodstransferid::int = spt.transfer_id
                            INNER JOIN tbltransstoreproductiontransfer t ON spt.transfer_id = t.transfer_id
                            INNER JOIN tblingridents i ON t.itemid = i.""IngridID""
                            LEFT JOIN tblingridentscategory c ON t.categoryid = c.""IngCatID""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'P'
                            
                            UNION ALL
                            
                            SELECT 
                                c.""IngreCategory""::text as categoryname,
                                i.""IngredientName""::text as itemname,
                                CAST(t.received_qty AS NUMERIC) as quantity,
                                t.units::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tblstockgoodstransfer sgt ON TRIM(tde.goodstransferid::text) = TRIM(sgt.dc_no::text)
                            INNER JOIN tbltransstockgoodstransfer t ON sgt.dc_no = t.dc_no
                            INNER JOIN tblingridents i ON t.itemid = i.""IngridID""
                            LEFT JOIN tblingridentscategory c ON t.categoryid = c.""IngCatID""
                            WHERE tde.dispatchid = @dispatchId AND (tde.goodstype = 'B' OR tde.goodstype IS NULL)

                            UNION ALL

                            SELECT 
                                c.""IngreCategory""::text as categoryname,
                                i.""IngredientName""::text as itemname,
                                CAST(t.transfer_qty AS NUMERIC) as quantity,
                                t.unit::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tblstoretoicingtransfer ic ON tde.goodstransferid::int = ic.transfer_id
                            INNER JOIN tbltransstoretoicingtransfer t ON ic.transfer_id = t.transfer_id
                            INNER JOIN tblingridents i ON t.itemid = i.""IngridID""
                            LEFT JOIN tblingridentscategory c ON t.categoryid = c.""IngCatID""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'I'

                            UNION ALL

                            SELECT 
                                c.""IngreCategory""::text as categoryname,
                                i.""IngredientName""::text as itemname,
                                CAST(t.transfer_qty AS NUMERIC) as quantity,
                                t.unit::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN public.tblstoretransfer st ON tde.goodstransferid::int = st.transfer_id
                            INNER JOIN public.tbltransstoretransfer t ON st.transfer_id = t.transfer_id
                            INNER JOIN tblingridents i ON t.itemid = i.""IngridID""
                            LEFT JOIN tblingridentscategory c ON t.categoryid = c.""IngCatID""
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
                _logger.LogError(ex, "Error fetching Cumulative print details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }

}
