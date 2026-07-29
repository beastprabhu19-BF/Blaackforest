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
    public class OrderAssignEntryProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OrderAssignEntryProductionModel> _logger;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }
        public string UserRoleName { get; set; }

        public List<OrderAssignView> OrderList { get; set; }
        public List<BranchItem> BranchList { get; set; }
        public StatusSummary Summary { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime SelectedDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public string DateType { get; set; } = "DeliveryDate";

        public OrderAssignEntryProductionModel(IConfiguration configuration, ILogger<OrderAssignEntryProductionModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new InvalidOperationException("Connection string 'MainDb' not found.");
            _logger = logger;
            _permissionService = permissionService;
            OrderList = new List<OrderAssignView>();
            BranchList = new List<BranchItem>();
            Summary = new StatusSummary();
        }

        public async Task<IActionResult> OnGet()
        {
            if (!await _permissionService.CanViewAsync(User, "/OrderAssignEntry_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/OrderAssignEntry_Production");
            CanEdit = await _permissionService.CanEditAsync(User, "/OrderAssignEntry_Production");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/OrderAssignEntry_Production");

            Guid tenantId = Guid.Empty;
            var claimVal = User.FindFirst("TenantId")?.Value;
            if (Guid.TryParse(claimVal, out var claimGuid))
            {
                tenantId = claimGuid;
            }

            var companyId = await GetCompanyIdFromTenant(tenantId);
            
            string userRoleName = null;
            Guid? userEmployeeId = null;
            
            var empRoleIdClaim = User.FindFirst("EmpRoleId")?.Value;
            if (!string.IsNullOrEmpty(empRoleIdClaim) && int.TryParse(empRoleIdClaim, out int empRoleId) && empRoleId > 0)
            {
                userRoleName = await GetRoleNameById(empRoleId, companyId);
                var userIdClaim = User.FindFirst("UserId")?.Value;
                if (Guid.TryParse(userIdClaim, out var userId))
                {
                    using (var conn = new NpgsqlConnection(_conn))
                    {
                        await conn.OpenAsync();
                        string query = "SELECT \"EmployeeId\" FROM \"Users\" WHERE \"UserId\" = @userId";
                        using (var cmd = new NpgsqlCommand(query, conn))
                        {
                            cmd.Parameters.AddWithValue("@userId", userId);
                            var result = await cmd.ExecuteScalarAsync();
                            if (result != null && result != DBNull.Value)
                            {
                                userEmployeeId = (Guid)result;
                            }
                        }
                    }
                }
            }
            
            UserRoleName = userRoleName ?? string.Empty;
            
            await LoadBranches(companyId);
            await LoadOrders(companyId, userRoleName, userEmployeeId);
            CalculateSummary();

            return Page();
        }


        public async Task<IActionResult> OnPostChangeStatus(int orderId, string newStatus, Guid? employeeId)
        {
            if (orderId == 0 || string.IsNullOrEmpty(newStatus)) return new JsonResult(new { success = false, message = "Invalid parameters" });
            if (!await _permissionService.CanEditAsync(User, "/OrderAssignEntry_Production")) return new JsonResult(new { success = false, message = "Access denied" });

            var allowedStatuses = new[] { "Transit", "Completed", "Pending", "Accept & Assign" };
            if (!allowedStatuses.Contains(newStatus)) return new JsonResult(new { success = false, message = "Invalid status value" });

            var tenantId = GetTenantId();
            if (tenantId == Guid.Empty) return new JsonResult(new { success = false, message = "Unauthorized" });

            var companyId = await GetCompanyIdFromTenant(tenantId);

            if (orderId < 0)
            {
                int requestId = Math.Abs(orderId);
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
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
                        Guid? productionId = null;
                        const string prodSql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
                        using (var pCmd = new NpgsqlCommand(prodSql, conn, transaction))
                        {
                            pCmd.Parameters.AddWithValue("@tid", tenantId);
                            var pRes = await pCmd.ExecuteScalarAsync();
                            if (pRes != null && pRes != DBNull.Value) productionId = (Guid)pRes;
                        }

                        string updateQuery = (employeeId.HasValue && employeeId.Value != Guid.Empty) ?
                            @"UPDATE tblordersummary SET deliverstatus = @status, onlinecomment = @status, employeeid = @eid, productionid = COALESCE(productionid, @pid) WHERE orderid = @orderid AND ""CompanyId"" = @companyid" :
                            @"UPDATE tblordersummary SET deliverstatus = @status, onlinecomment = @status, productionid = COALESCE(productionid, @pid) WHERE orderid = @orderid AND ""CompanyId"" = @companyid";

                        using (var cmd = new NpgsqlCommand(updateQuery, conn, transaction))
                        {
                            cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = newStatus;
                            cmd.Parameters.Add("@orderid", NpgsqlDbType.Integer).Value = orderId;
                            cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                            cmd.Parameters.Add("@pid", NpgsqlDbType.Uuid).Value = (object?)productionId ?? DBNull.Value;
                            if (employeeId.HasValue && employeeId.Value != Guid.Empty) cmd.Parameters.Add("@eid", NpgsqlDbType.Uuid).Value = employeeId.Value;

                            int rowsAffected = await cmd.ExecuteNonQueryAsync();
                            if (rowsAffected > 0)
                            {
                                await transaction.CommitAsync();
                                return new JsonResult(new { success = true });
                            }
                        }

                        string fetchQuery = @"SELECT ""CompanyId"", ""TenantId"", orderno, orderdate, deliverydate, deliverytime, bookno, ordercustomername, ordermobileno, orderalternativeno FROM tblorder WHERE orderid = @orderid AND ""CompanyId"" = @companyid";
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
                                    reader.Close();

                                    string insertQuery = @"INSERT INTO tblordersummary (orderid, ""CompanyId"", ""TenantId"", orderno, orderdate, deliverydate, deliverytime, bookno, deliverstatus, ordercustomername, ordermobileno, orderalternativeno, onlinesync, istransfer, isedittransfer, iedit, iscanceltransfer, iscancel, employeeid, productionid) VALUES (@orderid, @companyid, @tenantid, @orderno, @orderdate, @deliverydate, @deliverytime, @bookno, @status, @custname, @mobile, @altmobile, 'No', 0, 0, 'No', 0, 0, @eid, @pid)";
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
                                        insertCmd.Parameters.Add("@pid", NpgsqlDbType.Uuid).Value = (object?)productionId ?? DBNull.Value;
                                        await insertCmd.ExecuteNonQueryAsync();
                                        await transaction.CommitAsync();
                                        return new JsonResult(new { success = true });
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        await transaction.RollbackAsync();
                        _logger.LogError(ex, "Error updating status for Order {OrderId}", orderId);
                    }
                }
            }
            return new JsonResult(new { success = false, message = "Server error" });
        }

        public async Task<IActionResult> OnGetOrderDetails(int orderId)
        {
            if (!await _permissionService.CanViewAsync(User, "/OrderAssignEntry_Production")) return new JsonResult(new { success = false, message = "Access denied" });
            Guid tenantId = GetTenantId();
            var details = new List<OrderItemDetail>();

            try
            {
                Guid companyId = await GetCompanyIdFromTenant(tenantId);
                string query = (orderId < 0) ? @"SELECT t.cattype, t.setnarration, t.qty, 'Nos' as uom, '' as messageoncake, '' as flavourname, '' as shapename, '' as splinstruction, '' as message FROM tbltranspurchaserequest t WHERE t.requestno = @id::text AND t.""CompanyId"" = @companyid ORDER BY t.cattype" :
                                            @"SELECT t.cattype, t.setnarration, t.qty, 'Nos' as uom, t.messageoncake, t.splinstruction, f.flavourname, s.shapename, o.message FROM tbltransorder t INNER JOIN tblorder o ON t.orderid = o.orderid LEFT JOIN tblflavourmaster f ON t.flavour = f.flavourid LEFT JOIN tblshapemaster s ON t.shapeid = s.shapeid WHERE t.orderid = @id AND o.""CompanyId"" = @companyid ORDER BY t.cattype";

                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@id", orderId);
                        cmd.Parameters.AddWithValue("@companyid", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                string catType = reader["cattype"]?.ToString() ?? "";
                                string displayItem = (catType == "Food Item" || catType == "Addon") ? reader["setnarration"]?.ToString() ?? "" :
                                                    (reader["flavourname"]?.ToString() ?? "") + (string.IsNullOrEmpty(reader["shapename"]?.ToString()) ? "" : " / " + reader["shapename"]?.ToString());
                                if (string.IsNullOrEmpty(displayItem)) displayItem = reader["setnarration"]?.ToString() ?? "";

                                details.Add(new OrderItemDetail { OrderType = catType, ItemName = displayItem, Qty = reader["qty"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["qty"]), UOM = reader["uom"]?.ToString() ?? "", Novelty = (orderId < 0) ? "" : reader["messageoncake"]?.ToString() ?? "", MSG = (orderId < 0) ? "" : reader["splinstruction"]?.ToString() ?? "" });
                            }
                        }
                    }
                }
                return new JsonResult(new { success = true, data = details });
            }
            catch (Exception ex) { return new JsonResult(new { success = false, message = ex.Message }); }
        }

        private async Task LoadBranches(Guid companyId)
        {
            BranchList = new List<BranchItem>();
            if (companyId == Guid.Empty) return;
            using (var conn = new NpgsqlConnection(_conn))
            {
                await conn.OpenAsync();
                string query = @"SELECT ""TenantId"", ""BranchName"", ""BranchCode"" FROM tblbranchmaster WHERE ""CompanyId"" = @companyid ORDER BY ""BranchName""";
                using (var cmd = new NpgsqlCommand(query, conn))
                {
                    cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            BranchList.Add(new BranchItem { BranchId = (Guid)reader["TenantId"], BranchName = reader["BranchName"].ToString(), BranchCode = reader["BranchCode"].ToString() });
                        }
                    }
                }
            }
        }

        private async Task LoadOrders(Guid companyId, string userRoleName, Guid? userEmployeeId)
        {
            OrderList = new List<OrderAssignView>();
            if (companyId == Guid.Empty) return;
            using (var conn = new NpgsqlConnection(_conn))
            {
                await conn.OpenAsync();
                Guid? productionId = null;
                var tenantId = GetTenantId();
                if (tenantId != Guid.Empty)
                {
                    using (var pCmd = new NpgsqlCommand(@"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid", conn))
                    {
                        pCmd.Parameters.AddWithValue("@tid", tenantId);
                        var res = pCmd.ExecuteScalar();
                        if (res != null && res != DBNull.Value) productionId = (Guid)res;
                    }
                }

                string dateColumn = DateType == "OrderDate" ? "o.orderdate" : "o.deliverydate";
                string query = $@"SELECT o.orderid, o.bookno, o.orderno, o.orderdate, o.message, o.deliverydate, o.deliverytime, COALESCE(bm.""BranchCode"", '') as branchcode, COALESCE(bm.""BranchName"", '') as branchname, COALESCE(os.deliverstatus, 'Pending') as deliverstatus, COALESCE(e.""EmployeeName"", '') as assignedemployeename 
                                FROM tblorder o 
                                LEFT JOIN tblordersummary os ON o.orderid = os.orderid 
                                LEFT JOIN tblbranchmaster bm ON o.""TenantId"" = bm.""TenantId"" 
                                LEFT JOIN tblemployee e ON os.employeeid = e.""EmployeeId"" 
                                WHERE o.""CompanyId"" = @companyid 
                                AND ({dateColumn}::date = @selectedDate OR (o.deliverydate < @selectedDate AND COALESCE(os.deliverstatus, 'Pending') NOT IN ('Completed', 'Transit')))
                                AND o.pbranch = 'P'";

                if (productionId.HasValue) 
                {
                    query += " AND (os.productionid = @pid OR (os.productionid IS NULL AND bm.productionid = @pid))";
                }
                
                if (!string.IsNullOrEmpty(userRoleName) && userRoleName.Contains("Chef") && userEmployeeId.HasValue) 
                {
                    query += " AND os.employeeid = @employeeid AND COALESCE(os.deliverstatus, 'Pending') IN ('Accept & Assign', 'Completed', 'Transit')";
                }
                query += " ORDER BY o.deliverydate DESC, o.deliverytime DESC";

                using (var cmd = new NpgsqlCommand(query, conn))
                {
                    cmd.Parameters.Add("@companyid", NpgsqlDbType.Uuid).Value = companyId;
                    cmd.Parameters.Add("@selectedDate", NpgsqlDbType.Date).Value = SelectedDate.Date;
                    if (productionId.HasValue) cmd.Parameters.Add("@pid", NpgsqlDbType.Uuid).Value = productionId.Value;
                    if (userEmployeeId.HasValue) cmd.Parameters.Add("@employeeid", NpgsqlDbType.Uuid).Value = userEmployeeId.Value;

                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            OrderList.Add(new OrderAssignView { OrderId = Convert.ToInt32(reader["orderid"]), BranchCode = reader["branchcode"].ToString(), BranchName = reader["branchname"].ToString(), BookNo = reader["bookno"].ToString(), OrderNo = reader["orderno"].ToString(), OrderDate = Convert.ToDateTime(reader["orderdate"]), DeliveryDate = Convert.ToDateTime(reader["deliverydate"]), DeliveryTime = reader["deliverytime"].ToString(), DeliveryStatus = reader["deliverstatus"].ToString(), MessageInstruction = reader["message"].ToString(), AssignedEmployeeName = reader["assignedemployeename"].ToString(), Items = new List<OrderItemDetail>() });
                        }
                    }
                }

                // 4. LOAD ITEM DETAILS FOR EACH ORDER
                foreach (var order in OrderList)
                {
                    try
                    {
                        using (var itemConn = new NpgsqlConnection(_conn))
                        {
                            await itemConn.OpenAsync();
                            string itemQuery = @"SELECT cattype, setnarration, qty, messageoncake, splinstruction, flavour, shapeid 
                                               FROM tbltransorder 
                                               WHERE orderid = @orderid 
                                               ORDER BY cattype";
                            
                            using (var itemCmd = new NpgsqlCommand(itemQuery, itemConn))
                            {
                                itemCmd.Parameters.AddWithValue("@orderid", order.OrderId);
                                using (var itemReader = await itemCmd.ExecuteReaderAsync())
                                {
                                    while (await itemReader.ReadAsync())
                                    {
                                        string catType = itemReader["cattype"]?.ToString() ?? "";
                                        string narration = itemReader["setnarration"]?.ToString() ?? "";
                                        decimal qty = itemReader["qty"] == DBNull.Value ? 0 : Convert.ToDecimal(itemReader["qty"]);
                                        
                                        // Simple display item name
                                        string displayItem = narration;
                                        if (string.IsNullOrEmpty(displayItem)) displayItem = catType;

                                        order.Items.Add(new OrderItemDetail 
                                        { 
                                            OrderType = catType, 
                                            ItemName = displayItem, 
                                            Qty = qty, 
                                            UOM = "Nos",
                                            Novelty = itemReader["messageoncake"]?.ToString() ?? "",
                                            MSG = itemReader["splinstruction"]?.ToString() ?? ""
                                        });
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error loading items for order {OrderId}", order.OrderId);
                    }
                }
            }
        }


        private void CalculateSummary()
        {
            Summary.Pending = OrderList.Count(o => o.DeliveryStatus == "Pending");
            Summary.AcceptAssign = OrderList.Count(o => o.DeliveryStatus == "Accept & Assign");
            Summary.Completed = OrderList.Count(o => o.DeliveryStatus == "Completed");
            Summary.Transit = OrderList.Count(o => o.DeliveryStatus == "Transit");
        }

        private Guid GetTenantId() { var claimVal = User.FindFirst("TenantId")?.Value; return Guid.TryParse(claimVal, out var g) ? g : Guid.Empty; }
        private async Task<Guid> GetCompanyIdFromTenant(Guid tenantId)
        {
            if (tenantId == Guid.Empty) return Guid.Empty;
            using (var conn = new NpgsqlConnection(_conn))
            {
                await conn.OpenAsync();
                using (var cmd = new NpgsqlCommand(@"SELECT ""CompanyId"" FROM tblbranchmaster WHERE ""TenantId"" = @tid", conn))
                {
                    cmd.Parameters.AddWithValue("@tid", tenantId);
                    var res = await cmd.ExecuteScalarAsync();
                    return (res != null && res != DBNull.Value) ? (Guid)res : Guid.Empty;
                }
            }
        }
        private async Task<string> GetRoleNameById(int roleId, Guid companyId)
        {
            using (var conn = new NpgsqlConnection(_conn))
            {
                await conn.OpenAsync();
                using (var cmd = new NpgsqlCommand("SELECT rolename FROM tblrole WHERE roleid = @roleid AND companyid = @cid", conn))
                {
                    cmd.Parameters.AddWithValue("@roleid", roleId);
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    var result = await cmd.ExecuteScalarAsync();
                    return result?.ToString();
                }
            }
        }
    }

}
