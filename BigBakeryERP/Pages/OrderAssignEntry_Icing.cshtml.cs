using System;
using System.Collections.Generic;
using System.Linq;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class OrderAssignEntryIcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OrderAssignEntryIcingModel> _logger;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }
        public string UserRoleName { get; set; }

        public List<OrderAssignView> OrderList { get; set; }
        public List<BranchStockRequestView> BranchRequests { get; set; }
        public List<BranchItem> BranchList { get; set; }
        public StatusSummary Summary { get; set; }

        public List<SelectListItem> EmployeeList { get; set; }

        public OrderAssignEntryIcingModel(IConfiguration configuration, ILogger<OrderAssignEntryIcingModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new InvalidOperationException("Connection string 'MainDb' not found.");
            _logger = logger;
            _permissionService = permissionService;
            OrderList = new List<OrderAssignView>();
            BranchRequests = new List<BranchStockRequestView>();
            BranchList = new List<BranchItem>();
            Summary = new StatusSummary();
        }

        public async Task<IActionResult> OnGet()
        {
            if (!await _permissionService.CanViewAsync(User, "/OrderAssignEntry_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/OrderAssignEntry_Icing");
            CanEdit = await _permissionService.CanEditAsync(User, "/OrderAssignEntry_Icing");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/OrderAssignEntry_Icing");

            Guid tenantId = Guid.Empty;
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid))
            {
                tenantId = claimGuid;
                _logger.LogInformation("OrderAssignEntry - TenantId from claim: {TenantId}", tenantId);
            }
            else
            {
                _logger.LogWarning("OrderAssignEntry - TenantId could not be resolved from user claim.");
            }

            var companyId = GetCompanyIdFromTenant(tenantId);
            
            // Get role information for filtering
            string userRoleName = null;
            Guid? userEmployeeId = null;
            
            var empRoleIdClaim = User.FindFirst("EmpRoleId")?.Value;
            if (!string.IsNullOrEmpty(empRoleIdClaim) && int.TryParse(empRoleIdClaim, out int empRoleId) && empRoleId > 0)
            {
                // Get role name from tblRole
                userRoleName = GetRoleNameById(empRoleId, companyId);
                
                // Get employee ID from Users table (not UserId claim)
                var userIdClaim = User.FindFirst("UserId")?.Value;
                if (Guid.TryParse(userIdClaim, out var userId))
                {
                    // Query Users table to get the EmployeeId
                    using (var conn = new NpgsqlConnection(_conn))
                    {
                        conn.Open();
                        string query = "SELECT \"EmployeeId\" FROM \"Users\" WHERE \"UserId\" = @userId";
                        using (var cmd = new NpgsqlCommand(query, conn))
                        {
                            cmd.Parameters.AddWithValue("@userId", userId);
                            var result = cmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                userEmployeeId = (Guid)result;
                            }
                        }
                    }
                }
                
                _logger.LogInformation("OrderAssignEntry - User Role: {RoleName}, EmployeeId: {EmployeeId}", 
                    userRoleName ?? "NULL", userEmployeeId?.ToString() ?? "NULL");
            }
            
            // Store role name for frontend use
            UserRoleName = userRoleName ?? string.Empty;
            
            LoadBranches(companyId);
            LoadEmployees(companyId);
            LoadOrders(companyId, userRoleName, userEmployeeId);
            // LoadBranchRequests(companyId);
            CalculateSummary();

            return Page();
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
                    
                    // Debug: Check all employees and their EmpRoleId
                    string debugQuery = @"
                        SELECT e.""EmployeeName"", u.""EmpRoleId"", r.rolename
                        FROM tblemployee e
                        LEFT JOIN ""Users"" u ON e.""EmployeeId"" = u.""EmployeeId""
                        LEFT JOIN tblrole r ON u.""EmpRoleId"" = CAST(r.roleid AS VARCHAR)
                        WHERE e.""CompanyId"" = @companyId AND e.""IsActive"" = true
                        LIMIT 5";
                    
                    using (var cmd = new NpgsqlCommand(debugQuery, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyId", companyId);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var empName = reader["EmployeeName"]?.ToString() ?? "NULL";
                                var empRoleId = reader["EmpRoleId"]?.ToString() ?? "NULL";
                                var roleName = reader["rolename"]?.ToString() ?? "NULL";
                                _logger.LogInformation("DEBUG Employee: {Name}, EmpRoleId: {EmpRoleId}, RoleName: {RoleName}", 
                                    empName, empRoleId, roleName);
                            }
                        }
                    }
                    
                    // First try to fetch employees with Chef role
                    string query = @"
                        SELECT e.""EmployeeId"", e.""EmployeeName"", r.rolename
                        FROM tblemployee e
                        INNER JOIN ""Users"" u ON e.""EmployeeId"" = u.""EmployeeId""
                        INNER JOIN tblrole r ON u.""EmpRoleId"" = CAST(r.roleid AS VARCHAR)
                        WHERE e.""CompanyId"" = @companyId 
                        AND e.""IsActive"" = true 
                        AND r.rolename ILIKE '%Icing Chef%'
                        ORDER BY e.""EmployeeName""";
                    
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@companyId", companyId);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var roleName = reader["rolename"]?.ToString() ?? "";
                                _logger.LogInformation("Found Chef employee: {Name}, Role: {Role}", 
                                    reader["EmployeeName"], roleName);
                                
                                EmployeeList.Add(new SelectListItem
                                {
                                    Value = reader["EmployeeId"].ToString(),
                                    Text = reader["EmployeeName"].ToString()
                                });
                            }
                        }
                    }
                    
                    // If no Chef employees found, log warning and show all employees as fallback
                    if (EmployeeList.Count == 1) // Only has "Select Employee"
                    {
                        _logger.LogWarning("No employees with Chef role found. Loading all active employees as fallback.");
                        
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

        public async Task<IActionResult> OnPostChangeStatus(int orderId, string newStatus, Guid? employeeId)
        {
            if (orderId == 0 || string.IsNullOrEmpty(newStatus))
            {
                return new JsonResult(new { success = false, message = "Invalid parameters" });
            }

            if (!await _permissionService.CanEditAsync(User, "/OrderAssignEntry_Icing"))
            {
                return new JsonResult(new { success = false, message = "Access denied" });
            }

            // Simple check: allowed statuses
            var allowedStatuses = new[] { "Transit", "Completed", "Pending", "Accept & Assign" };
            if (!allowedStatuses.Contains(newStatus))
            {
                return new JsonResult(new { success = false, message = "Invalid status value" });
            }

            // Requirement: "Accept & Assign" must have an employeeId
            if (newStatus == "Accept & Assign" && (employeeId == null || employeeId == Guid.Empty))
            {
                 return new JsonResult(new { success = false, message = "Please select an employee to assign." });
            }


            var tenantId = GetTenantId();
            if (tenantId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Unauthorized" });
            }

            var companyId = GetCompanyIdFromTenant(tenantId);

            // --- HANDLE STOCK REQUESTS (Negative IDs) ---
            if (orderId < 0)
            {
                int requestId = Math.Abs(orderId);
                // Update tblpurchaserequest status
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    
                    // We only have 'status' in tblpurchaserequest.
                    string updateReq = @"UPDATE tblpurchaserequest SET status = @status WHERE requestno = @reqNo::text AND ""CompanyId"" = @cid";

                    using (var cmd = new NpgsqlCommand(updateReq, conn))
                    {
                         cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = newStatus;
                         cmd.Parameters.Add("@reqNo", NpgsqlDbType.Integer).Value = requestId; 
                         cmd.Parameters.Add("@cid", NpgsqlDbType.Uuid).Value = companyId;
                         await cmd.ExecuteNonQueryAsync();
                    }
                }
                return new JsonResult(new { success = true });
            }

            using (var conn = new NpgsqlConnection(_conn))
            {
                await conn.OpenAsync();
                using (var transaction = await conn.BeginTransactionAsync())
                {
                    try
                    {
                            // Fetch ProductionId and IcingId for current tenant
                            Guid? icingId = null;
                            const string icingSql = @"SELECT icingid, productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid LIMIT 1";
                            using (var pCmd = new NpgsqlCommand(icingSql, conn, transaction))
                            {
                                pCmd.Parameters.AddWithValue("@tid", tenantId);
                                using (var reader = await pCmd.ExecuteReaderAsync())
                                {
                                    if (await reader.ReadAsync())
                                    {
                                        Guid? dbIcingId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
                                        Guid? dbProdId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
                                        icingId = dbIcingId ?? dbProdId;
                                    }
                                }
                            }
                            if (icingId == null || icingId == Guid.Empty)
                            {
                                icingId = tenantId;
                            }
                            _logger.LogInformation("DEBUG: TenantId={TenantId}, Resolved icingId={IcingId}", tenantId, icingId);

                            // 1. Try Update - only update employeeid if provided
                            string updateQuery;
                            if (employeeId.HasValue && employeeId.Value != Guid.Empty)
                            {
                                // Update with employeeid (for Accept & Assign)
                                updateQuery = @"
                                    UPDATE tblordersummary 
                                    SET deliverstatus = @status, onlinecomment = @status, employeeid = @eid, 
                                        productionid = @pid
                                    WHERE orderid = @orderid AND ""CompanyId"" = @companyid";
                            }
                            else
                            {
                                // Update without changing employeeid (for Completed, Transit)
                                updateQuery = @"
                                    UPDATE tblordersummary 
                                    SET deliverstatus = @status, onlinecomment = @status, 
                                        productionid = @pid
                                    WHERE orderid = @orderid AND ""CompanyId"" = @companyid";
                            }

                            using (var cmd = new NpgsqlCommand(updateQuery, conn, transaction))
                            {
                                cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = newStatus;
                                cmd.Parameters.Add("@orderid", NpgsqlDbType.Integer).Value = orderId;
                                cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                                cmd.Parameters.Add("@pid", NpgsqlDbType.Uuid).Value = (object?)icingId ?? DBNull.Value;
                                
                                if (employeeId.HasValue && employeeId.Value != Guid.Empty)
                                {
                                    cmd.Parameters.Add("@eid", NpgsqlDbType.Uuid).Value = employeeId.Value;
                                }

                            int rowsAffected = await cmd.ExecuteNonQueryAsync();

                            if (rowsAffected > 0)
                            {
                                await transaction.CommitAsync();
                                return new JsonResult(new { success = true });
                            }
                        }

                        // 2. If Update failed (row likely missing), Insert new summary
                        // Fetch missing details from tblorder
                        string fetchQuery = @"
                            SELECT ""CompanyId"", ""TenantId"", orderno, orderdate, deliverydate, deliverytime, 
                                   bookno, ordercustomername, ordermobileno, orderalternativeno
                            FROM tblorder 
                            WHERE orderid = @orderid AND ""CompanyId"" = @companyid";

                        using (var fetchCmd = new NpgsqlCommand(fetchQuery, conn, transaction))
                        {
                            fetchCmd.Parameters.Add("@orderid", NpgsqlDbType.Integer).Value = orderId;
                            fetchCmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;

                            using (var reader = await fetchCmd.ExecuteReaderAsync())
                            {
                                if (await reader.ReadAsync())
                                {
                                    var ordCompanyId = reader["CompanyId"];
                                    var ordTenantId = reader["TenantId"];
                                    var orderNo = reader["orderno"];
                                    var orderDate = reader["orderdate"];
                                    var deliveryDate = reader["deliverydate"];
                                    var deliveryTime = reader["deliverytime"];
                                    var bookNo = reader["bookno"];
                                    var custName = reader["ordercustomername"];
                                    var mobile = reader["ordermobileno"];
                                    var altMobile = reader["orderalternativeno"];

                                    reader.Close(); // Close before next command

                                    string insertQuery = @"
                                        INSERT INTO tblordersummary (
                                            orderid, ""CompanyId"", ""TenantId"", orderno, orderdate, deliverydate,
                                            deliverytime, bookno, deliverstatus, ordercustomername, 
                                            ordermobileno, orderalternativeno, onlinesync, istransfer, isedittransfer, iedit, iscanceltransfer, iscancel, employeeid, productionid
                                        ) VALUES (
                                            @orderid, @companyid, @tenantid, @orderno, @orderdate, @deliverydate,
                                            @deliverytime, @bookno, @status, @custname,
                                            @mobile, @altmobile, 'No', 0, 0, 'No', 0, 0, @eid, @pid
                                        )";

                                    using (var insertCmd = new NpgsqlCommand(insertQuery, conn, transaction))
                                    {
                                        insertCmd.Parameters.Add("@orderid", NpgsqlDbType.Integer).Value = orderId;
                                        insertCmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = ordCompanyId;
                                        insertCmd.Parameters.Add("@tenantid", NpgsqlDbType.Uuid).Value = ordTenantId;
                                        insertCmd.Parameters.Add("@orderno", NpgsqlDbType.Text).Value = orderNo;
                                        insertCmd.Parameters.Add("@orderdate", NpgsqlDbType.Date).Value = orderDate;
                                        insertCmd.Parameters.Add("@deliverydate", NpgsqlDbType.Date).Value = deliveryDate;
                                        insertCmd.Parameters.Add("@deliverytime", NpgsqlDbType.Text).Value = deliveryTime;
                                        insertCmd.Parameters.Add("@bookno", NpgsqlDbType.Text).Value = bookNo;
                                        insertCmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = newStatus;
                                        insertCmd.Parameters.Add("@custname", NpgsqlDbType.Text).Value = custName;
                                        insertCmd.Parameters.Add("@mobile", NpgsqlDbType.Text).Value = mobile;
                                        insertCmd.Parameters.Add("@altmobile", NpgsqlDbType.Text).Value = altMobile;
                                        insertCmd.Parameters.Add("@eid", NpgsqlDbType.Uuid).Value = (object?)employeeId ?? DBNull.Value;
                                        insertCmd.Parameters.Add("@pid", NpgsqlDbType.Uuid).Value = (object?)icingId ?? DBNull.Value;
                                        
                                        await insertCmd.ExecuteNonQueryAsync();
                                        await transaction.CommitAsync();
                                        return new JsonResult(new { success = true });
                                    }
                                }
                                else
                                {
                                     return new JsonResult(new { success = false, message = "Order not found." });
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        await transaction.RollbackAsync();
                        _logger.LogError(ex, "Error updating status for Order {OrderId}", orderId);
                        return new JsonResult(new { success = false, message = "Server error" });
                    }
                }
            }
        }

        public async Task<IActionResult> OnGetOrderDetails(int orderId)
        {
            if (!await _permissionService.CanViewAsync(User, "/OrderAssignEntry_Icing"))
            {
                return new JsonResult(new { success = false, message = "Access denied" });
            }

            Guid tenantId = GetTenantId();
            Guid companyId = GetCompanyIdFromTenant(tenantId);
            var details = new List<OrderItemDetail>();

            try
            {
                // --- LOGIC FOR STOCK REQUESTS (Negative IDs) ---
                if (orderId < 0)
                {
                    int requestId = Math.Abs(orderId); // Convert back to positive for DB query
                    using (var conn = new NpgsqlConnection(_conn))
                    {
                        conn.Open();
                        string query = @"
                            SELECT 
                                c.category as cattype,
                                i.itemname,
                                t.order_qty as qty,
                                t.units as uom,
                                '' as messageoncake,
                                '' as flavourname,
                                '' as shapename,
                                '' as setnarration,
                                '' as message
                            FROM tbltranspurchaserequest t
                            JOIN tblitems i ON t.itemid = i.itemid
                            JOIN tblcategory c ON t.categoryid = c.categoryid
                            WHERE t.requestid = @reqId::text
                            ORDER BY i.itemname";

                        using (var cmd = new NpgsqlCommand(query, conn))
                        {
                            cmd.Parameters.AddWithValue("@reqId", requestId.ToString());

                            using (var reader = cmd.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    details.Add(new OrderItemDetail
                                    {
                                        OrderType = reader["cattype"]?.ToString() ?? "Stock Request",
                                        ItemName = reader["itemname"]?.ToString() ?? "",
                                        Qty = reader["qty"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["qty"]),
                                        UOM = reader["uom"]?.ToString() ?? "",
                                        Novelty = "",
                                        MSG = ""
                                    });
                                }
                            }
                        }
                    }
                }
                else 
                {
                    // --- EXISTING LOGIC FOR ORDERS ---
                    using (var conn = new NpgsqlConnection(_conn))
                    {
                        conn.Open();
                        string query = @"
                            SELECT 
                                t.cattype,
                                t.setnarration,
                                t.qty,
                                'Nos' as uom,
                                t.messageoncake,
                                t.splinstruction,
                                f.flavourname as flavourname,
                                s.shapename,
                                o.message
                            FROM tbltransorder t
                            INNER JOIN tblorder o ON t.orderid = o.orderid
                            LEFT JOIN tblflavourmaster f ON t.flavour = f.flavourid
                            LEFT JOIN tblshapemaster s ON t.shapeid = s.shapeid
                            WHERE t.orderid = @orderid AND o.""CompanyId"" = @companyid
                            ORDER BY t.cattype";

                        using (var cmd = new NpgsqlCommand(query, conn))
                        {
                            cmd.Parameters.AddWithValue("@orderid", orderId);
                            cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;

                            using (var reader = cmd.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    string catType = reader["cattype"]?.ToString() ?? "";
                                    string flavour = reader["flavourname"]?.ToString() ?? "";
                                    string shape = reader["shapename"]?.ToString() ?? "";
                                    string displayItem = "";

                                    // For Food Items, flavour column stores itemId (not a flavourid),
                                    // so always display from setnarration
                                    if (catType == "Food Item" || catType == "Addon")
                                    {
                                        displayItem = reader["setnarration"]?.ToString() ?? "";
                                    }
                                    else
                                    {
                                        if (!string.IsNullOrEmpty(flavour)) displayItem = flavour;
                                        if (!string.IsNullOrEmpty(shape)) displayItem += (string.IsNullOrEmpty(displayItem) ? "" : " / ") + shape;
                                        if (string.IsNullOrEmpty(displayItem)) displayItem = reader["setnarration"]?.ToString() ?? "";
                                    }

                                    details.Add(new OrderItemDetail
                                    {
                                        OrderType = reader["cattype"]?.ToString() ?? "",
                                        ItemName = displayItem,
                                        Qty = reader["qty"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["qty"]),
                                        UOM = reader["uom"]?.ToString() ?? "",
                                        Novelty = reader["messageoncake"]?.ToString() ?? "",
                                        MSG = reader["message"]?.ToString() ?? ""
                                    });
                                }
                            }
                        }
                    }
                }

                return new JsonResult(new { success = true, data = details });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading order details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> OnGetOrderMedia(int orderId)
        {
            try
            {
                var tenantId = GetTenantId();
                if (tenantId == Guid.Empty)
                {
                    return new JsonResult(new { success = false, message = "Unauthorized" });
                }
                var companyId = GetCompanyIdFromTenant(tenantId);

                var images = new List<string>();
                string? audioUrl = null;

                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    string query = @"
                        SELECT uploadphoto, reference1, reference2, modelimgpath
                        FROM tbltransorder
                        WHERE orderid = @orderid";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@orderid", orderId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                var photo = reader["uploadphoto"]?.ToString();
                                var ref1 = reader["reference1"]?.ToString();
                                var ref2 = reader["reference2"]?.ToString();
                                var modelImg = reader["modelimgpath"]?.ToString();

                                if (!string.IsNullOrEmpty(photo) && !images.Contains(photo)) images.Add(photo);
                                if (!string.IsNullOrEmpty(ref1) && !images.Contains(ref1)) images.Add(ref1);
                                if (!string.IsNullOrEmpty(ref2) && !images.Contains(ref2)) images.Add(ref2);
                                if (!string.IsNullOrEmpty(modelImg) && !images.Contains(modelImg)) images.Add(modelImg);
                            }
                        }
                    }
                }

                var uploadsFolder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "voicemsg");
                if (Directory.Exists(uploadsFolder))
                {
                    var matchingFiles = Directory.GetFiles(uploadsFolder, $"voice_{orderId}.*");
                    if (matchingFiles.Length > 0)
                    {
                        var fileName = Path.GetFileName(matchingFiles[0]);
                        audioUrl = $"/uploads/voicemsg/{fileName}";
                    }
                }

                return new JsonResult(new
                {
                    success = true,
                    images = images,
                    audio = audioUrl
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading order media for OrderId: {OrderId}", orderId);
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        private void LoadBranches(Guid companyId)
        {
            BranchList = new List<BranchItem>();
            if (companyId == Guid.Empty) return;

            using (var conn = new NpgsqlConnection(_conn))
            {
                try
                {
                    conn.Open();
                    string query = @"
                        SELECT ""TenantId"", ""BranchName"", ""BranchCode"" 
                        FROM tblbranchmaster 
                        WHERE ""CompanyId"" = @companyid 
                        ORDER BY  ""BranchName"" ";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                BranchList.Add(new BranchItem
                                {
                                    BranchId = reader["TenantId"] == DBNull.Value ? Guid.Empty : (Guid)reader["TenantId"],
                                    BranchName = reader["BranchName"]?.ToString() ?? "",
                                    BranchCode = reader["BranchCode"]?.ToString() ?? ""
                                });
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading branches");
                }
            }
        }

        private void LoadOrders(Guid companyId, string userRoleName = null, Guid? userEmployeeId = null)
        {
            OrderList = new List<OrderAssignView>();
            if (companyId == Guid.Empty) return;

            using (var conn = new NpgsqlConnection(_conn))
            {
                // Fetch ProductionId for current tenant
                Guid? icingId = null;
                var tenantId = GetTenantId();

                try
                {
                    conn.Open();

                    if (tenantId != Guid.Empty)
                    {
                        using (var pCmd = new NpgsqlCommand(@"SELECT icingid, productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid LIMIT 1", conn))
                        {
                            pCmd.Parameters.AddWithValue("@tid", tenantId);
                            using (var reader = pCmd.ExecuteReader())
                            {
                                if (reader.Read())
                                {
                                    Guid? dbIcingId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
                                    Guid? dbProdId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
                                    icingId = dbIcingId ?? dbProdId;
                                }
                            }
                        }
                        if (icingId == null || icingId == Guid.Empty)
                        {
                            icingId = tenantId;
                        }
                    }

                    // --- 1. LOAD NORMAL ORDERS ---
                    string query = @"
                        SELECT 
                            o.orderid,
                            o.bookno,
                            o.orderno,
                            o.orderdate,
                            o.message,
                            o.deliverydate,
                            o.deliverytime,
                            COALESCE(bm.""BranchCode"", '') as branchcode,
                            COALESCE(bm.""BranchName"", '') as branchname,
                            COALESCE(os.deliverstatus, 'Pending') as deliverstatus,
                            COALESCE(e.""EmployeeName"", '') as assignedemployeename
                        FROM tblorder o
                        LEFT JOIN tblordersummary os ON o.orderid = os.orderid
                        LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId""
                        LEFT JOIN tblemployee e ON os.employeeid = e.""EmployeeId""
                        WHERE o.""CompanyId"" = @companyid 
                        AND (o.deliverydate < @endDate AND (o.deliverydate >= @startDate OR COALESCE(os.deliverstatus, 'Pending') NOT IN ('Completed', 'Transit')))
                        AND o.pbranch = 'I'";

                    if (icingId.HasValue)
                    {
                        query += " AND (os.productionid = @pid OR (os.productionid IS NULL AND bm.icingid = @pid))";
                    }

                    if (!string.IsNullOrEmpty(userRoleName))
                    {
                        if (userRoleName.Contains("Manager", StringComparison.OrdinalIgnoreCase))
                        {
                            // Production Manager: Show ALL orders
                        }
                        else if (userRoleName.Contains("Chef", StringComparison.OrdinalIgnoreCase))
                        {
                            // Production Chef: Show only assigned orders
                            if (userEmployeeId.HasValue)
                            {
                                query += " AND os.employeeid = @employeeid AND COALESCE(os.deliverstatus, 'Pending') IN ('Accept & Assign', 'Completed', 'Transit')";
                            }
                        }
                    }

                    query += " ORDER BY o.deliverydate DESC, o.deliverytime DESC";

                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        cmd.Parameters.Add("@startDate", NpgsqlDbType.Date).Value = DateTime.Today;
                        cmd.Parameters.Add("@endDate", NpgsqlDbType.Date).Value = DateTime.Today.AddDays(2);

                        if (icingId.HasValue)
                        {
                            cmd.Parameters.Add("@pid", NpgsqlDbType.Uuid).Value = icingId.Value;
                        }

                        if (userEmployeeId.HasValue)
                        {
                            cmd.Parameters.Add("@employeeid", NpgsqlDbType.Uuid).Value = userEmployeeId.Value;
                        }

                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                OrderList.Add(new OrderAssignView
                                {
                                    OrderId = reader["orderid"] == DBNull.Value ? 0 : Convert.ToInt32(reader["orderid"]),
                                    BranchCode = reader["branchcode"]?.ToString() ?? "",
                                    BranchName = reader["branchname"]?.ToString() ?? "",
                                    BookNo = reader["bookno"]?.ToString() ?? "",
                                    OrderNo = reader["orderno"]?.ToString() ?? "",
                                    OrderDate = reader["orderdate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["orderdate"]),
                                    DeliveryDate = reader["deliverydate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["deliverydate"]),
                                    DeliveryTime = reader["deliverytime"]?.ToString() ?? "",
                                    DeliveryStatus = reader["deliverstatus"]?.ToString() ?? "Pending",
                                    MessageInstruction = reader["message"]?.ToString() ?? "",
                                    AssignedEmployeeName = reader["assignedemployeename"]?.ToString() ?? "",
                                    Items = new List<OrderItemDetail>()
                                });
                            }
                        }
                    }

                    // Load items for normal orders
                    foreach (var order in OrderList)
                    {
                        string itemQuery = @"
                            SELECT 
                                t.cattype,
                                t.setnarration,
                                t.qty,
                                'Nos' as uom,
                                t.messageoncake,
                                t.splinstruction,
                                f.flavourname as flavourname,
                                s.shapename
                            FROM tbltransorder t
                            LEFT JOIN tblflavourmaster f ON t.flavour = f.flavourid
                            LEFT JOIN tblshapemaster s ON t.shapeid = s.shapeid
                            WHERE t.orderid = @orderid
                            ORDER BY t.cattype";

                        using (var itemCmd = new NpgsqlCommand(itemQuery, conn))
                        {
                            itemCmd.Parameters.AddWithValue("@orderid", order.OrderId);

                            using (var itemReader = itemCmd.ExecuteReader())
                            {
                                while (itemReader.Read())
                                {
                                    string catType2 = itemReader["cattype"]?.ToString() ?? "";
                                    string flavour = itemReader["flavourname"]?.ToString() ?? "";
                                    string shape = itemReader["shapename"]?.ToString() ?? "";
                                    string displayItem = "";

                                    // For Food Items, flavour column stores itemId (not a flavourid),
                                    // so always display from setnarration
                                    if (catType2 == "Food Item" || catType2 == "Addon")
                                    {
                                        displayItem = itemReader["setnarration"]?.ToString() ?? "";
                                    }
                                    else
                                    {
                                        if (!string.IsNullOrEmpty(flavour)) displayItem = flavour;
                                        if (!string.IsNullOrEmpty(shape)) displayItem += (string.IsNullOrEmpty(displayItem) ? "" : " / ") + shape;
                                        if (string.IsNullOrEmpty(displayItem)) displayItem = itemReader["setnarration"]?.ToString() ?? "";
                                    }

                                    order.Items.Add(new OrderItemDetail
                                    {
                                        OrderType = itemReader["cattype"]?.ToString() ?? "",
                                        ItemName = displayItem,
                                        Qty = itemReader["qty"] == DBNull.Value ? 0 : Convert.ToDecimal(itemReader["qty"]),
                                        UOM = itemReader["uom"]?.ToString() ?? "",
                                        Novelty = itemReader["messageoncake"]?.ToString() ?? "",
                                        MSG = order.MessageInstruction
                                    });
                                }
                            }
                        }
                    }

                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading orders");
                }
            }
        }

        private void LoadBranchRequests(Guid companyId)
        {
            if (companyId == Guid.Empty) return;

            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();

                    string reqQuery = @"
                        SELECT 
                            r.requestno,
                            r.requestdate,
                            r.status,
                            r.branch
                        FROM tblpurchaserequest r
                        WHERE r.""CompanyId"" = @companyid
                        AND r.prodbranch = 'I'
                        AND r.status NOT IN ('Completed', 'Cancelled')
                        AND r.requestdate >= @startDate AND r.requestdate <= @endDate
                        ORDER BY r.requestdate DESC";

                    using (var cmd = new NpgsqlCommand(reqQuery, conn))
                    {
                        cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                        cmd.Parameters.Add("@startDate", NpgsqlDbType.Date).Value = DateTime.Today.AddDays(-30);
                        cmd.Parameters.Add("@endDate", NpgsqlDbType.Date).Value = DateTime.Today.AddDays(7); 

                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var req = new BranchStockRequestView
                                {
                                    RequestNo = reader["requestno"]?.ToString() ?? "",
                                    RequestDate = reader["requestdate"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(reader["requestdate"]),
                                    Status = reader["status"]?.ToString() ?? "",
                                    Branch = reader["branch"]?.ToString() ?? ""
                                };
                                BranchRequests.Add(req);
                            }
                        }
                    }

                    // Load Items for requests
                    foreach (var req in BranchRequests)
                    {
                        string itemQuery = @"
                            SELECT 
                                i.itemname,
                                tr.order_qty,
                                tr.units
                            FROM tbltranspurchaserequest tr
                            JOIN tblitems i ON tr.itemid = i.itemid
                            JOIN tblcategory c ON tr.categoryid = c.categoryid
                            WHERE CAST(tr.requestid AS TEXT) = @reqNo
                            AND c.category = 'ReadyMade Cakes'";
                        
                        using (var cmd = new NpgsqlCommand(itemQuery, conn))
                        {
                            cmd.Parameters.AddWithValue("@reqNo", req.RequestNo);
                            using (var rdr = cmd.ExecuteReader())
                            {
                                while (rdr.Read())
                                {
                                    string iName = rdr["itemname"]?.ToString() ?? "";
                                    string qty = rdr["order_qty"]?.ToString() ?? "0";
                                    string uom = rdr["units"]?.ToString() ?? "";
                                    req.Items.Add($"{iName} ({qty} {uom})");
                                }
                            }
                        }
                    }

                    // Remove requests with no matching items
                    BranchRequests.RemoveAll(r => r.Items.Count == 0);
                }
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Error loading branch requests");
            }
        }

        private string GetRoleNameById(int roleId, Guid companyId)
        {
            try
            {
                using (var conn = new NpgsqlConnection(_conn))
                {
                    conn.Open();
                    string query = @"SELECT rolename FROM tblrole WHERE roleid = @roleid AND companyid = @companyid";
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@roleid", roleId);
                        cmd.Parameters.AddWithValue("@companyid", companyId);
                        var result = cmd.ExecuteScalar();
                        return result?.ToString() ?? string.Empty;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching role name for RoleId: {RoleId}", roleId);
                return string.Empty;
            }
        }

        private void CalculateSummary()
        {
            Summary = new StatusSummary
            {
                Transit = OrderList.FindAll(o => o.DeliveryStatus == "Transit").Count,
                Completed = OrderList.FindAll(o => o.DeliveryStatus == "Completed").Count,
                Pending = OrderList.FindAll(o => o.DeliveryStatus == "Pending").Count,
                AcceptAssign = OrderList.FindAll(o => o.DeliveryStatus == "Accept & Assign").Count
            };
        }

        private Guid GetTenantId()
        {
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid))
            {
                return claimGuid;
            }
            return Guid.Empty;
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
            }
            return Guid.Empty;
        }

    }



    public class OrderAssignView
    {
        public int OrderId { get; set; }
        public string BranchCode { get; set; } = "";
        public string BranchName { get; set; } = "";
        public string BookNo { get; set; } = "";
        public string OrderNo { get; set; } = "";
        public DateTime OrderDate { get; set; }
        public DateTime DeliveryDate { get; set; }
        public string DeliveryTime { get; set; } = "";
        public string DeliveryStatus { get; set; } = "";
        public string MessageInstruction { get; set; } = "";
        public string AssignedEmployeeName { get; set; } = "";
        public List<OrderItemDetail> Items { get; set; } = new List<OrderItemDetail>();
    }

    public class OrderItemDetail
    {
        public string OrderType { get; set; } = "";
        public string ItemName { get; set; } = "";
        public decimal Qty { get; set; }
        public string UOM { get; set; } = "";
        public string Novelty { get; set; } = "";
        public string MSG { get; set; } = "";
    }

    public class BranchItem
    {
        public Guid BranchId { get; set; }
        public string BranchName { get; set; } = "";
        public string BranchCode { get; set; } = "";
    }

    public class StatusSummary
    {
        public int Transit { get; set; }
        public int Completed { get; set; }
        public int Pending { get; set; }
        public int AcceptAssign { get; set; }
    }

    public class BranchStockRequestView
    {
        public string RequestNo { get; set; }
        public DateTime RequestDate { get; set; }
        public string Branch { get; set; }
        public string Status { get; set; }
        public List<string> Items { get; set; } = new List<string>();
    }
}
