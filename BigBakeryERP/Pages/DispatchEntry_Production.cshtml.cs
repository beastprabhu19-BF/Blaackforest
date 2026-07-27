using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration; // Added
using Microsoft.Extensions.Logging; // Added
using Npgsql; // Added
using NpgsqlTypes; // Added
using BigBakeryERP.Services; // Added
using System.Threading.Tasks; // Added
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DispatchEntryProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DispatchEntryProductionModel> _logger;
        private readonly IPermissionService _permissionService;

        [BindProperty]
        public DispatchInput Input { get; set; }

        public List<DispatchRecord> DispatchList { get; set; }
        public List<SelectListItem> VehicleList { get; set; }
        public List<SelectListItem> EmployeeList { get; set; }
        
        // Mock data for checkboxes
        public List<CheckItem> ProductionTransferItems { get; set; }
        public List<CheckItem> IcingTransferItems { get; set; }
        public List<CheckItem> OrderCakeItems { get; set; }
        public List<CheckItem> ProdToProdTransferItems { get; set; }
        public List<CheckItem> ProdGoodsTransferItems { get; set; }


        public DispatchEntryProductionModel(IConfiguration configuration, ILogger<DispatchEntryProductionModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            DispatchList = new List<DispatchRecord>();
            VehicleList = new List<SelectListItem>();
            EmployeeList = new List<SelectListItem>();
            ProductionTransferItems = new List<CheckItem>();
            IcingTransferItems = new List<CheckItem>();
            OrderCakeItems = new List<CheckItem>();
            ProdToProdTransferItems = new List<CheckItem>();
            ProdGoodsTransferItems = new List<CheckItem>();
        }

        public async Task<IActionResult> OnGet()
        {
            if (!await _permissionService.CanViewAsync(User, "/DispatchEntry_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Initialize mock data inputs
            Input = new DispatchInput();

            // 1. Get CompanyId
            Guid tenantId = Guid.Empty;
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid))
            {
                tenantId = claimGuid;
            }
            var companyId = GetCompanyIdFromTenant(tenantId);

            // 2. Load Dropdowns (Real DB)
            LoadVehicles(companyId);
            LoadEmployees(companyId);


            // 3. Load Dispatch List (Real DB)
            LoadDispatchList(companyId);

            // 4. Set Next Dispatch No
            long nextNo = GetNextDispatchNo(companyId);
            Input.DispatchNo = nextNo.ToString();

            // 5. Load Production Transfers (Real DB)
            LoadProductionTransfers(companyId); 
            LoadIcingTransfers(companyId);
            LoadOrderCakes(companyId, tenantId);
            LoadProdGoodsTransfers(companyId);
            LoadProdToProdTransfers(companyId);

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
                        AND (r.rolename ILIKE '%Production Manager%' OR r.rolename ILIKE '%Chef%')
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

                    // Fallback to all active employees if no production managers or chefs found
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



        private void LoadOrderCakes(Guid companyId, Guid tenantId)
        {
            OrderCakeItems = new List<CheckItem>();
            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();

                    // Fetch ProductionId
                    Guid? productionId = null;
                    if (tenantId != Guid.Empty)
                    {
                        using (var pCmd = new NpgsqlCommand(@"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid", conn))
                        {
                            pCmd.Parameters.AddWithValue("@tid", tenantId);
                            var pRes = pCmd.ExecuteScalar();
                            if (pRes != null && pRes != DBNull.Value) productionId = (Guid)pRes;
                        }
                    }

                    // Logic: Status='Transit' in tblordersummary AND pbranch='P'
                    string query = @"
                        SELECT o.orderid, o.orderno, bm.""BranchCode""
                        FROM tblorder o
                        INNER JOIN tblordersummary os ON o.orderid = os.orderid
                        LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                        WHERE o.""CompanyId"" = @companyid 
                        AND os.deliverstatus = 'Transit'
                        AND o.pbranch = 'P'
                        AND (os.productionid = @pid OR (@pid IS NULL AND os.productionid IS NULL))
                        ORDER BY o.orderno";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        cmd.Parameters.AddWithValue("@pid", (object?)productionId ?? DBNull.Value);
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
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading order cakes");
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
                    // Get ProductionId for current tenant
                    Guid? productionId = null;
                    var claimVal = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(claimVal, out var tenantId))
                    {
                        string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                        using (var prodCmd = new NpgsqlCommand(prodSql, conn))
                        {
                            prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var result = prodCmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                productionId = (Guid)result;
                            }
                        }
                    }

                    string query = @"
                        SELECT dispatchid, dispatchdate, vehicleno, employee, 
                               checkintime, checkouttime, checkinstatus, checkoutstatus
                        FROM tbldispatchentry
                        WHERE ""CompanyId"" = @companyid
                          AND ""from"" = 'Production'";

                    if (productionId.HasValue)
                    {
                        query += " AND productionid = @productionid";
                    }

                    query += " ORDER BY dispatchdate DESC LIMIT 50";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        if (productionId.HasValue)
                        {
                            cmd.Parameters.Add("@productionid", NpgsqlDbType.Uuid).Value = productionId.Value;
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
                                // Total time logic could go here if needed, for now just matching format

                                DispatchList.Add(new DispatchRecord
                                {
                                    Id = Convert.ToInt32(reader["dispatchid"]),
                                    DispatchDate = dDate.ToString("dd/MM/yyyy HH:mm:ss"),
                                    VehicleNo = reader["vehicleno"]?.ToString() ?? "",
                                    EmpName = reader["employee"]?.ToString() ?? "",
                                    CheckInStatus = reader["checkinstatus"]?.ToString() == "Y", // Assuming 'Y' for true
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
                // Fallback attempt: check "CompanyId" claim directly if Tenant lookup fails
                var companyClaim = User.FindFirst("CompanyId")?.Value;
                if (Guid.TryParse(companyClaim, out Guid companyId)) return companyId;
            }
            return Guid.Empty;
        }

        private void LoadIcingTransfers(Guid companyId)
        {
            IcingTransferItems = new List<CheckItem>();
            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    Guid? productionId = null;
                    if (Guid.TryParse(User.FindFirst("TenantId")?.Value, out var tenantId))
                    {
                        string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                        using (var prodCmd = new NpgsqlCommand(prodSql, conn))
                        {
                            prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var result = prodCmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value) productionId = (Guid)result;
                        }
                    }

                    string query = @"
                        SELECT t.transferid::text, t.dc_no, i.icingname
                        FROM tblprodicingtransfer t
                        JOIN tblicing i ON t.icingid = i.icingid
                        WHERE t.""CompanyId"" = @Cid AND (t.productionid = @Pid OR @Pid IS NULL) AND COALESCE(t.dispatched, false) = false
                        
                        UNION ALL
                        
                        SELECT 'dir_' || t.transfer_id::text, t.dc_no, t.to_icing_name as icingname
                        FROM tblproductiontoicingdirect t
                        WHERE t.""CompanyId"" = @Cid AND (t.from_productionid = @Pid OR @Pid IS NULL) AND t.status = 'Transferred'
                        
                        ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Cid", companyId);
                        cmd.Parameters.AddWithValue("@Pid", productionId ?? (object)DBNull.Value);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                IcingTransferItems.Add(new CheckItem
                                {
                                    Id = reader[0].ToString(),
                                    Name = $"{reader[1]} - {reader[2]}",
                                    IsChecked = false,
                                    BranchCode = reader[2].ToString()
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading icing transfers."); }
        }

        private void LoadProductionTransfers(Guid companyId)
        {
            ProductionTransferItems = new List<CheckItem>();
            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    
                    // Get ProductionId for current tenant
                    Guid? productionId = null;
                    var claimVal = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(claimVal, out var tenantId))
                    {
                        string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                        using (var prodCmd = new NpgsqlCommand(prodSql, conn))
                        {
                            prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var result = prodCmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                productionId = (Guid)result;
                            }
                        }
                    }
                    
                    // Query: Get undispatched transfers where transferby = 'P' and matches productionid
                    // Display: "dc_no - branchcode"
                    // KEY: p_id
                    string query = @"
                        SELECT p_id, dc_no, branchcode
                        FROM tblgoodstransfer
                        WHERE ""CompanyId"" = @companyid
                          AND transferby = 'P'
                          AND dispatched = false";
                    
                    // Add productionid filter if available
                    if (productionId.HasValue)
                    {
                        query += " AND productionid = @productionid";
                    }
                    
                    query += " ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        if (productionId.HasValue)
                        {
                            cmd.Parameters.Add("@productionid", NpgsqlDbType.Uuid).Value = productionId.Value;
                        }
                        
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string id = reader["p_id"].ToString();
                                string dcNo = reader["dc_no"]?.ToString() ?? "";
                                string bCode = reader["branchcode"]?.ToString() ?? "";
                                
                                string displayName = $"{dcNo} - {bCode}";

                                ProductionTransferItems.Add(new CheckItem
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
                _logger.LogError(ex, "Error loading production transfers");
            }
        }

        private void LoadProdGoodsTransfers(Guid companyId)
        {
            ProdGoodsTransferItems = new List<CheckItem>();
            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    
                    Guid? productionId = null;
                    var claimVal = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(claimVal, out var tenantId))
                    {
                        string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                        using (var prodCmd = new NpgsqlCommand(prodSql, conn))
                        {
                            prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var result = prodCmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value) productionId = (Guid)result;
                        }
                    }
                    
                    string query = @"
                        SELECT transfer_id, dc_no, to_production_name
                        FROM tblproductiontransfer
                        WHERE ""CompanyId"" = @companyid
                          AND status = 'Transferred'";
                    
                    if (productionId.HasValue)
                    {
                        query += " AND from_productionid = @productionid";
                    }
                    
                    query += " ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        if (productionId.HasValue)
                        {
                            cmd.Parameters.Add("@productionid", NpgsqlDbType.Uuid).Value = productionId.Value;
                        }
                        
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string id = reader["transfer_id"].ToString();
                                string dcNo = reader["dc_no"]?.ToString() ?? "";
                                string toProd = reader["to_production_name"]?.ToString() ?? "";
                                
                                string displayName = $"{dcNo} - {toProd}";

                                ProdGoodsTransferItems.Add(new CheckItem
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
                _logger.LogError(ex, "Error loading production goods transfers");
            }
        }

        private void LoadProdToProdTransfers(Guid companyId)
        {
            ProdToProdTransferItems = new List<CheckItem>();
            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    
                    Guid? productionId = null;
                    var claimVal = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(claimVal, out var tenantId))
                    {
                        string prodSql = "SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                        using (var prodCmd = new NpgsqlCommand(prodSql, conn))
                        {
                            prodCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var result = prodCmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                productionId = (Guid)result;
                            }
                        }
                    }
                    
                    string query = @"
                        SELECT t.transferid, t.transferid::text AS dc_no, p.productionname AS to_production_name
                        FROM tblproductionproductiontransfer t
                        LEFT JOIN tblproduction p ON t.toproductionid = p.productionid
                        WHERE t.""CompanyId"" = @companyid
                          AND t.status = 'Transferred'";
                    
                    if (productionId.HasValue)
                    {
                        query += " AND t.fromproductionid = @productionid";
                    }
                    
                    query += " ORDER BY dc_no DESC";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        if (productionId.HasValue)
                        {
                            cmd.Parameters.Add("@productionid", NpgsqlDbType.Uuid).Value = productionId.Value;
                        }
                        
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string id = reader["transferid"].ToString();
                                string dcNo = reader["dc_no"]?.ToString() ?? "";
                                string toProd = reader["to_production_name"]?.ToString() ?? "";
                                
                                string displayName = $"{dcNo} - {toProd}";

                                ProdToProdTransferItems.Add(new CheckItem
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
                _logger.LogError(ex, "Error loading production to production transfers");
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            _logger.LogInformation("OnPostAsync Started. DispatchNo: {DispatchNo}, VehicleId: {VehicleId}, EmployeeId: {EmployeeId}", 
                Input?.DispatchNo, Input?.VehicleId, Input?.EmployeeId);

            // Reload dropdowns/lists in case of redisplay
            Guid tenantId = Guid.Empty;
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid)) tenantId = claimGuid;
            var companyId = GetCompanyIdFromTenant(tenantId);
            
            LoadVehicles(companyId);
            LoadEmployees(companyId);
 
            // LoadDispatchList(companyId); // Optional: reload only if returning Page
            LoadProductionTransfers(companyId);
            LoadOrderCakes(companyId, tenantId);
            LoadProdToProdTransfers(companyId);

            if (!ModelState.IsValid)
            {
                _logger.LogWarning("ModelState is Invalid.");
                foreach (var state in ModelState)
                {
                    foreach (var error in state.Value.Errors)
                    {
                        _logger.LogWarning("Key: {Key}, Error: {Error}", state.Key, error.ErrorMessage);
                    }
                }
                return Page();
            }

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    _logger.LogInformation("Database connection opened.");

                    using (var transaction = await conn.BeginTransactionAsync())
                    {
                        try
                        {
                            // 1. Fetch Names for Vehicle and Employee using IDs (since schema stores names)
                            string vehicleNo = "";
                            string empName = "";

                            // Get Vehicle No
                            using (var cmdV = new NpgsqlCommand(@"SELECT ""VehicleNumber"" FROM tblvehiclemaster WHERE ""VehicleID"" = @vid", conn, transaction))
                            {
                                if (int.TryParse(Input.VehicleId, out int vid))
                                {
                                    cmdV.Parameters.AddWithValue("@vid", vid);
                                    var res = await cmdV.ExecuteScalarAsync();
                                    vehicleNo = res?.ToString() ?? "";
                                    _logger.LogInformation("Fetched VehicleNo: {VehicleNo} for ID: {Vid}", vehicleNo, vid);
                                }
                                else
                                {
                                     _logger.LogWarning("Invalid VehicleId input: {VehicleId}", Input.VehicleId);
                                }
                            }

                            // Get Employee Name
                            using (var cmdE = new NpgsqlCommand(@"SELECT ""EmployeeName"" FROM tblemployee WHERE ""EmployeeId"" = @eid", conn, transaction))
                            {
                                if (Guid.TryParse(Input.EmployeeId, out Guid eid))
                                {
                                    cmdE.Parameters.AddWithValue("@eid", eid);
                                    var res = await cmdE.ExecuteScalarAsync();
                                    empName = res?.ToString() ?? "";
                                    _logger.LogInformation("Fetched EmployeeName: {EmpName} for ID: {Eid}", empName, eid);
                                }
                                else
                                {
                                    _logger.LogWarning("Invalid EmployeeId input: {EmployeeId}", Input.EmployeeId);
                                }
                            }

                            // Get ProductionId (re-fetch inside transaction or reuse if fetched, fetching here for safety inside transaction scope if needed, or before)
                            Guid? productionId = null;
                            if (Guid.TryParse(User.FindFirst("TenantId")?.Value, out var tId))
                            {
                                using (var pCmd = new NpgsqlCommand("SELECT productionid FROM tblbranchmaster WHERE \"TenantId\" = @tid", conn, transaction))
                                {
                                    pCmd.Parameters.AddWithValue("@tid", tId);
                                    var res = await pCmd.ExecuteScalarAsync();
                                    if (res != null && res != DBNull.Value) productionId = (Guid)res;
                                }
                            }

                            // 2. Insert into tbldispatchentry
                            int newDispatchId = 0;
                            // UPDATED: Added "from" and "productionid" column
                            string insertDispatch = @"
                                INSERT INTO tbldispatchentry (
                                    dispatchno, dispatchdate, vehicleno, employee, 
                                    checkinstatus, checkoutstatus, invoicestatus, ""CompanyId"", ""from"", productionid
                                ) VALUES (
                                    @dno, @date, @vno, @emp, 
                                    'N', 'N', 'N', @cid, 'Production', @pid
                                ) RETURNING dispatchid";

                            using (var cmd = new NpgsqlCommand(insertDispatch, conn, transaction))
                            {
                                cmd.Parameters.AddWithValue("@dno", int.Parse(Input.DispatchNo));
                                cmd.Parameters.AddWithValue("@date", DateTime.Now);
                                cmd.Parameters.AddWithValue("@vno", vehicleNo);
                                cmd.Parameters.AddWithValue("@emp", empName);
                                cmd.Parameters.AddWithValue("@cid", companyId);
                                cmd.Parameters.AddWithValue("@pid", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                                
                                newDispatchId = (int)await cmd.ExecuteScalarAsync();
                                _logger.LogInformation("Inserted DispatchEntry. New ID: {NewDispatchId}", newDispatchId);
                            }

                            // 3. Insert into tbltransdispatchentry
                            string insertTrans = @"
                                INSERT INTO tbltransdispatchentry (
                                    dispatchid, goodstransferid, goodstype, bcode
                                ) VALUES (
                                    @did, @gid, @gtype, @bcode
                                )";

                            // Update Dispatch Status Query (p_id)
                            string updateDispatchStatus = @"
                                UPDATE tblgoodstransfer 
                                SET dispatched = true 
                                WHERE p_id = @gid";

                            int itemCount = 0;
                            // Process items from Request.Form
                            _logger.LogInformation("Processing Request.Form keys. Count: {Count}", Request.Form.Keys.Count);
                            
                            foreach (var key in Request.Form.Keys)
                            {
                                if (key.StartsWith("prod_"))
                                {
                                    // production item
                                    string idStr = key.Substring(5); // remove "prod_"
                                    int gId = int.Parse(idStr);
                                    _logger.LogInformation("Found Production Item: {Id}", idStr);
                                    
                                    using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                    {
                                        cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                        cmdT.Parameters.AddWithValue("@gid", gId);
                                        cmdT.Parameters.AddWithValue("@gtype", "P");
                                        cmdT.Parameters.AddWithValue("@bcode", ""); 
                                        await cmdT.ExecuteNonQueryAsync();
                                    }

                                    // Mark as dispatched
                                    using (var cmdU = new NpgsqlCommand(updateDispatchStatus, conn, transaction))
                                    {
                                        cmdU.Parameters.AddWithValue("@gid", gId);
                                        await cmdU.ExecuteNonQueryAsync();
                                    }

                                    itemCount++;
                                }
                                else if (key.StartsWith("icing_"))
                                {
                                    // icing transfer item
                                    string idStr = key.Substring(6); // remove "icing_"
                                    _logger.LogInformation("Found Icing Item: {Id}", idStr);

                                    if (idStr.StartsWith("dir_"))
                                    {
                                        int gId = int.Parse(idStr.Substring(4)); // remove "dir_"
                                        using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                        {
                                            cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                            cmdT.Parameters.AddWithValue("@gid", gId);
                                            cmdT.Parameters.AddWithValue("@gtype", "D"); // 'D' for Direct Production to Icing Transfer
                                            cmdT.Parameters.AddWithValue("@bcode", ""); 
                                            await cmdT.ExecuteNonQueryAsync();
                                        }

                                        // Update Production to Icing Direct Transfer Status
                                        string updateDirectStatus = "UPDATE tblproductiontoicingdirect SET status = 'Dispatched' WHERE transfer_id = @gid";
                                        using (var cmdStatus = new NpgsqlCommand(updateDirectStatus, conn, transaction))
                                        {
                                            cmdStatus.Parameters.AddWithValue("@gid", gId);
                                            await cmdStatus.ExecuteNonQueryAsync();
                                        }
                                    }
                                    else
                                    {
                                        int gId = int.Parse(idStr);
                                        using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                        {
                                            cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                            cmdT.Parameters.AddWithValue("@gid", gId);
                                            cmdT.Parameters.AddWithValue("@gtype", "I");
                                            cmdT.Parameters.AddWithValue("@bcode", ""); 
                                            await cmdT.ExecuteNonQueryAsync();
                                        }

                                        // Update Icing Transfer Status
                                        string updateIcingStatus = "UPDATE tblprodicingtransfer SET dispatched = true WHERE transferid = @gid";
                                        using (var cmdStatus = new NpgsqlCommand(updateIcingStatus, conn, transaction))
                                        {
                                            cmdStatus.Parameters.AddWithValue("@gid", gId);
                                            await cmdStatus.ExecuteNonQueryAsync();
                                        }
                                    }
                                    itemCount++;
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

                                    // Mark Order as Dispatched (so it leaves Transit)
                                    string updateOrderStatus = @"UPDATE tblordersummary SET deliverstatus = 'Dispatched' WHERE orderid = @oid";
                                    using (var cmdO = new NpgsqlCommand(updateOrderStatus, conn, transaction))
                                    {
                                        cmdO.Parameters.AddWithValue("@oid", int.Parse(idStr));
                                        await cmdO.ExecuteNonQueryAsync();
                                    }
                                    itemCount++;
                                }
                                else if (key.StartsWith("prodgoods_"))
                                {
                                    // production goods transfer
                                    string idStr = key.Substring(10); // remove "prodgoods_"
                                    int gId = int.Parse(idStr);
                                    _logger.LogInformation("Found Production Goods Transfer Item: {Id}", idStr);
                                    
                                    using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                    {
                                        cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                        cmdT.Parameters.AddWithValue("@gid", gId);
                                        cmdT.Parameters.AddWithValue("@gtype", "T"); // 'T' for Production Goods Transfer
                                        cmdT.Parameters.AddWithValue("@bcode", ""); 
                                        await cmdT.ExecuteNonQueryAsync();
                                    }

                                    // Mark as dispatched
                                    string updateProdGoodsStatus = @"UPDATE tblproductiontransfer SET status = 'Dispatched' WHERE transfer_id = @gid";
                                    using (var cmdU = new NpgsqlCommand(updateProdGoodsStatus, conn, transaction))
                                    {
                                        cmdU.Parameters.AddWithValue("@gid", gId);
                                        await cmdU.ExecuteNonQueryAsync();
                                    }

                                    itemCount++;
                                }
                                else if (key.StartsWith("prodtoprod_"))
                                {
                                    // production to production transfer
                                    string idStr = key.Substring(11); // remove "prodtoprod_"
                                    int gId = int.Parse(idStr);
                                    _logger.LogInformation("Found Production to Production Transfer Item: {Id}", idStr);
                                    
                                    using (var cmdT = new NpgsqlCommand(insertTrans, conn, transaction))
                                    {
                                        cmdT.Parameters.AddWithValue("@did", newDispatchId);
                                        cmdT.Parameters.AddWithValue("@gid", gId);
                                        cmdT.Parameters.AddWithValue("@gtype", "R"); // 'R' for Requested Inter-Production Transfer
                                        cmdT.Parameters.AddWithValue("@bcode", ""); 
                                        await cmdT.ExecuteNonQueryAsync();
                                    }

                                    // Mark as dispatched
                                    string updateProdToProdStatus = @"UPDATE tblproductionproductiontransfer SET status = 'Dispatched' WHERE transferid = @gid";
                                    using (var cmdU = new NpgsqlCommand(updateProdToProdStatus, conn, transaction))
                                    {
                                        cmdU.Parameters.AddWithValue("@gid", gId);
                                        await cmdU.ExecuteNonQueryAsync();
                                    }

                                    itemCount++;
                                }

                            }
                            
                            _logger.LogInformation("Processed {ItemCount} items.", itemCount);

                            await transaction.CommitAsync();
                            _logger.LogInformation("Transaction Committed Successfully.");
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
                            -- Production Transfers
                            SELECT 
                                COALESCE(p.productionname, 'Production')::text as from_branch,
                                COALESCE(g.branch, 'Unknown Branch')::text as to_branch,
                                g.dc_no::text as dc_no,
                                c.category::text as categoryname,
                                i.itemname::text as itemname,
                                CAST(t.received_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", t.units)::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblproduction p ON de.productionid = p.productionid
                            INNER JOIN tblgoodstransfer g ON tde.goodstransferid::int = g.p_id
                            INNER JOIN tbltransgoodstransfer t ON g.dc_no = t.dc_no AND g.""CompanyId"" = t.""CompanyId""
                            INNER JOIN tblitems i ON t.itemid = i.itemid
                            LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN t.units ~ '^[0-9]+$' THEN CAST(t.units AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = t.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'P'

                            UNION ALL

                            -- Icing Transfers
                            SELECT 
                                COALESCE(p.productionname, 'Production')::text as from_branch,
                                COALESCE(i.icingname, 'Unknown Icing')::text as to_branch,
                                ipt.dc_no::text as dc_no,
                                c.category::text as categoryname,
                                itm.itemname::text as itemname,
                                CAST(dt.received_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", dt.units)::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblproduction p ON de.productionid = p.productionid
                            INNER JOIN tblprodicingtransfer ipt ON tde.goodstransferid::int = ipt.transferid
                            INNER JOIN tbltransprodicingtransfer dt ON ipt.dc_no = dt.dc_no AND ipt.""CompanyId"" = dt.""CompanyId"" AND ipt.icingid = dt.icingid
                            INNER JOIN tblicing i ON ipt.icingid = i.icingid
                            INNER JOIN tblitems itm ON dt.itemid = itm.itemid
                            LEFT JOIN tblcategory c ON dt.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN dt.units ~ '^[0-9]+$' THEN CAST(dt.units AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = dt.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'I'

                            UNION ALL

                            -- Direct Production to Icing Transfers
                            SELECT 
                                COALESCE(p.productionname, 'Production')::text as from_branch,
                                COALESCE(pt.to_icing_name, 'Unknown Icing')::text as to_branch,
                                pt.dc_no::text as dc_no,
                                c.category::text as categoryname,
                                itm.itemname::text as itemname,
                                CAST(dt.transfer_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", dt.unit)::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblproduction p ON de.productionid = p.productionid
                            INNER JOIN tblproductiontoicingdirect pt ON tde.goodstransferid::int = pt.transfer_id
                            INNER JOIN tbltransproductiontoicingdirect dt ON pt.dc_no = dt.dc_no AND pt.""CompanyId"" = dt.""CompanyId""
                            INNER JOIN tblitems itm ON dt.itemid = itm.itemid
                            LEFT JOIN tblcategory c ON dt.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN dt.unit ~ '^[0-9]+$' THEN CAST(dt.unit AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = dt.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'D'

                            UNION ALL

                            -- Cake Orders
                            SELECT 
                                COALESCE(p.productionname, 'Production')::text as from_branch,
                                COALESCE(bm.""BranchName"", tde.bcode, 'Unknown Branch')::text as to_branch,
                                o.orderno::text as dc_no,
                                tro.cattype::text as categoryname,
                                tro.setnarration::text as itemname,
                                CAST(tro.qty AS NUMERIC) as quantity,
                                'PCS'::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblproduction p ON de.productionid = p.productionid
                            INNER JOIN tblorder o ON tde.goodstransferid::int = o.orderid
                            INNER JOIN tbltransorder tro ON o.orderid = tro.orderid
                            LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'O'

                            UNION ALL

                            -- Production to Production Transfers
                            SELECT 
                                COALESCE(p.productionname, 'Production')::text as from_branch,
                                COALESCE(to_p.productionname, 'Unknown Production')::text as to_branch,
                                pt.transferid::text as dc_no,
                                c.category::text as categoryname,
                                i.itemname::text as itemname,
                                CAST(t.transfer_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", i.uom, t.units, 'Nos')::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblproduction p ON de.productionid = p.productionid
                            INNER JOIN tblproductionproductiontransfer pt ON tde.goodstransferid::int = pt.transferid
                            LEFT JOIN tblproduction to_p ON pt.toproductionid = to_p.productionid
                            INNER JOIN tbltransproductionproductiontransfer t ON pt.transferid = t.transferid AND pt.""CompanyId"" = t.""CompanyId""
                            INNER JOIN tblitems i ON t.itemid = i.itemid
                            LEFT JOIN tblcategory c ON t.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'R'

                            UNION ALL

                            -- Production Goods Transfers
                            SELECT 
                                COALESCE(p.productionname, 'Production')::text as from_branch,
                                COALESCE(pt.to_production_name, 'Unknown Production')::text as to_branch,
                                pt.dc_no::text as dc_no,
                                c.category::text as categoryname,
                                i.itemname::text as itemname,
                                CAST(t.transfer_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", i.uom, 'Nos')::text as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                            LEFT JOIN tblproduction p ON de.productionid = p.productionid
                            INNER JOIN tblproductiontransfer pt ON tde.goodstransferid::int = pt.transfer_id
                            INNER JOIN tbltransproductiontransfer t ON pt.dc_no = t.dc_no AND pt.""CompanyId"" = t.""CompanyId""
                            INNER JOIN tblitems i ON t.itemid = i.itemid
                            LEFT JOIN tblcategory c ON t.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'T'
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

                    // Group by Branch Names in Memory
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
                _logger.LogError(ex, "Error fetching branch-wise dispatch details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // AJAX Handler: Order Print (Cake Orders)
        public async Task<IActionResult> OnGetOrderPrintAsync(int dispatchId)
        {
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();

                    // Get all Orders in this dispatch
                    string query = @"
                        SELECT DISTINCT 
                            COALESCE(p.productionname, 'Production') as from_branch,
                            tde.goodstransferid as orderid,
                            o.orderno,
                            COALESCE(bm.""BranchName"", tde.bcode, 'Unknown Branch') as destination_name
                        FROM tbltransdispatchentry tde
                        INNER JOIN tbldispatchentry de ON tde.dispatchid = de.dispatchid
                        LEFT JOIN tblproduction p ON de.productionid = p.productionid
                        INNER JOIN tblorder o ON tde.goodstransferid::int = o.orderid
                        LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                        WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'O'
                        ORDER BY o.orderno";

                    var tempOrders = new List<dynamic>();
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@dispatchId", dispatchId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                tempOrders.Add(new
                                {
                                    OrderId = reader["orderid"].ToString(),
                                    OrderNo = reader["orderno"].ToString(),
                                    FromBranch = reader["from_branch"].ToString(),
                                    ToBranch = reader["destination_name"].ToString()
                                });
                            }
                        }
                    }

                    var orderGroups = new List<object>();
                    foreach (var order in tempOrders)
                    {
                        string itemsQuery = @"
                                SELECT 
                                    cattype as categoryname,
                                    setnarration as itemname,
                                    qty as quantity,
                                    'PCS' as uom
                                FROM tbltransorder
                                WHERE orderid = @orderid";

                        var items = new List<object>();
                        using (var itemCmd = new NpgsqlCommand(itemsQuery, conn))
                        {
                            itemCmd.Parameters.AddWithValue("@orderid", int.Parse(order.OrderId));
                            using (var itemReader = await itemCmd.ExecuteReaderAsync())
                            {
                                while (await itemReader.ReadAsync())
                                {
                                    items.Add(new
                                    {
                                        CategoryName = itemReader["categoryname"]?.ToString() ?? "Order",
                                        ItemName = itemReader["itemname"]?.ToString() ?? "Special Cake",
                                        Quantity = itemReader["quantity"] != DBNull.Value ? Convert.ToDecimal(itemReader["quantity"]) : 0,
                                        UOM = itemReader["uom"]?.ToString() ?? "PCS"
                                    });
                                }
                            }
                        }

                        orderGroups.Add(new
                        {
                            OrderNo = order.OrderNo,
                            FromBranch = order.FromBranch,
                            ToBranch = order.ToBranch,
                            Items = items
                        });
                    }

                    return new JsonResult(new { success = true, data = orderGroups });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Order print details");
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
                            -- Production Transfers
                            SELECT 
                                c.category as categoryname,
                                i.itemname as itemname,
                                CAST(t.received_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", t.units) as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tblgoodstransfer g ON tde.goodstransferid::int = g.p_id
                            INNER JOIN tbltransgoodstransfer t ON g.dc_no = t.dc_no AND g.""CompanyId"" = t.""CompanyId""
                            INNER JOIN tblitems i ON t.itemid = i.itemid
                            LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN t.units ~ '^[0-9]+$' THEN CAST(t.units AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = t.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'P'

                            UNION ALL

                            -- Direct Production to Icing Transfers
                            SELECT 
                                c.category as categoryname,
                                itm.itemname as itemname,
                                CAST(dt.transfer_qty AS NUMERIC) as quantity,
                                COALESCE(u.""UomName"", dt.unit) as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tblproductiontoicingdirect pt ON tde.goodstransferid::int = pt.transfer_id
                            INNER JOIN tbltransproductiontoicingdirect dt ON pt.dc_no = dt.dc_no AND pt.""CompanyId"" = dt.""CompanyId""
                            INNER JOIN tblitems itm ON dt.itemid = itm.itemid
                            LEFT JOIN tblcategory c ON dt.categoryid = c.categoryid
                            LEFT JOIN public.tbluom u ON (CASE WHEN dt.unit ~ '^[0-9]+$' THEN CAST(dt.unit AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = dt.""CompanyId""
                            WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'D'

                            UNION ALL

                            -- Cake Orders
                            SELECT 
                                cattype as categoryname,
                                setnarration as itemname,
                                CAST(qty AS NUMERIC) as quantity,
                                'PCS' as uom
                            FROM tbltransdispatchentry tde
                            INNER JOIN tbltransorder o ON tde.goodstransferid::int = o.orderid
                             WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'O'

                             UNION ALL

                             -- Production to Production Transfers
                             SELECT 
                                 c.category as categoryname,
                                 i.itemname as itemname,
                                 CAST(t.transfer_qty AS NUMERIC) as quantity,
                                 COALESCE(u.""UomName"", i.uom, 'Nos') as uom
                             FROM tbltransdispatchentry tde
                             INNER JOIN tblproductiontransfer pt ON tde.goodstransferid::int = pt.transfer_id
                             INNER JOIN tbltransproductiontransfer t ON pt.dc_no = t.dc_no AND pt.""CompanyId"" = t.""CompanyId""
                             INNER JOIN tblitems i ON t.itemid = i.itemid
                             LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                             LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                             WHERE tde.dispatchid = @dispatchId AND tde.goodstype = 'T'
                         ) combined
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
                _logger.LogError(ex, "Error fetching cumulative dispatch details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }

    public class DispatchInput
    {
        public string DispatchNo { get; set; }
        public string VehicleId { get; set; }
        public string EmployeeId { get; set; }
    }

    public class DispatchRecord
    {
        public int Id { get; set; }
        public string DispatchDate { get; set; }
        public string VehicleNo { get; set; }
        public string EmpName { get; set; }
        public bool CheckInStatus { get; set; }
        public bool CheckOutStatus { get; set; }
        public string TimeDetail { get; set; }
    }

    public class CheckItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsChecked { get; set; }
        public string BranchCode { get; set; } // Added for saving
    }
}
