using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class PurchaseOrderGridItem
    {
        public int PurchaseOrderId { get; set; }
        public int OrderNo { get; set; }
        public DateTime OrderDate { get; set; }
        public string SupplierName { get; set; }
        public decimal Subtotal { get; set; }
        public decimal CGST { get; set; }
        public decimal SGST { get; set; }
        public decimal IGST { get; set; }
        public decimal Total { get; set; }
        public string Status { get; set; }
        public DateTime EntryDate { get; set; }
        public bool IsApproved { get; set; }
    }

    [IgnoreAntiforgeryToken]
    public class PurchaseOrderGridStoreModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<PurchaseOrderGridStoreModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<PurchaseOrderGridItem> OrderList { get; set; } = new();
        public bool IsManager { get; set; }

        public PurchaseOrderGridStoreModel(IConfiguration configuration, ILogger<PurchaseOrderGridStoreModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private async Task<Guid?> GetStoreIdAsync()
        {
            var tenantIdClaim = User.FindFirst("TenantId");
            if (tenantIdClaim == null || !Guid.TryParse(tenantIdClaim.Value, out Guid tenantId))
                return null;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Get storeid from tblbranchmaster -> tblproduction
                string sql = @"
                    SELECT p.storeid 
                    FROM tblbranchmaster b
                    JOIN tblproduction p ON b.productionid = p.productionid
                    WHERE b.""TenantId"" = @tid";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@tid", tenantId);

                var result = await cmd.ExecuteScalarAsync();
                if (result != null && result != DBNull.Value)
                {
                    if (result is Guid g) return g;
                    if (Guid.TryParse(result.ToString(), out Guid parsed)) return parsed;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting store ID");
            }
            return null;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/PurchaseOrderGrid_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            IsManager = await CheckIsManagerAsync();
            await LoadOrders();
            return Page();
        }

        private async Task<bool> CheckIsManagerAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return false;

            // Get role information - same as OrderAssignEntry
            var empRoleIdClaim = User.FindFirst("EmpRoleId")?.Value;
            if (string.IsNullOrEmpty(empRoleIdClaim) || !int.TryParse(empRoleIdClaim, out int empRoleId) || empRoleId <= 0)
            {
                _logger.LogWarning("CheckIsManagerAsync: EmpRoleId claim not found or invalid");
                return false;
            }

            _logger.LogInformation("CheckIsManagerAsync: EmpRoleId = {EmpRoleId}", empRoleId);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Get role name from tblRole - same as OrderAssignEntry
                string query = @"SELECT rolename FROM tblrole WHERE roleid = @roleid AND companyid = @companyid";
                
                await using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@roleid", empRoleId);
                cmd.Parameters.AddWithValue("@companyid", companyId);
                
                var result = await cmd.ExecuteScalarAsync();
                
                if (result != null && result != DBNull.Value)
                {
                    string roleName = result.ToString();
                    _logger.LogInformation("CheckIsManagerAsync: Found roleName = '{RoleName}'", roleName);
                    
                    // Check if role contains "Manager" - same as OrderAssignEntry line 563
                    bool isManager = roleName.Contains("Manager", StringComparison.OrdinalIgnoreCase);
                    _logger.LogInformation("CheckIsManagerAsync: IsManager = {IsManager}", isManager);
                    
                    return isManager;
                }
                else
                {
                    _logger.LogWarning("CheckIsManagerAsync: No role found for EmpRoleId {EmpRoleId}", empRoleId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking user role");
            }
            return false;
        }

        private async Task LoadOrders()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            var storeId = await GetStoreIdAsync();
            if (!storeId.HasValue)
            {
                _logger.LogWarning("No store ID found for current user");
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        po.""purchaseorderId"",
                        po.""OrderNo"",
                        po.""OrderDate""::date,
                        COALESCE(c.companyname, 'Unknown') AS SupplierName,
                        COALESCE(po.""Subtotal"", 0) AS Subtotal,
                        COALESCE(po.""CGST"", 0) AS CGST,
                        COALESCE(po.""SGST"", 0) AS SGST,
                        COALESCE(po.""IGST"", 0) AS IGST,
                        COALESCE(po.""Total"", 0) AS Total,
                        COALESCE(po.""Status"", 'Pending') AS Status,
                        po.""EntryDate""::timestamp,
                        COALESCE(po.isapproved, false) AS IsApproved
                    FROM tblkitchenpurchaseorder po
                    LEFT JOIN tblcontactmaster c ON po.""SupplierId"" = c.contactid
                    WHERE po.""CompanyId"" = @CompanyId
                      AND po.storeid = @StoreId
                    ORDER BY po.""OrderDate"" DESC, po.""OrderNo"" DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@StoreId", storeId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    OrderList.Add(new PurchaseOrderGridItem
                    {
                        PurchaseOrderId = reader.GetInt32(0),
                        OrderNo = reader.GetInt32(1),
                        OrderDate = reader.GetDateTime(2),
                        SupplierName = reader.GetString(3),
                        Subtotal = reader.GetDecimal(4),
                        CGST = reader.GetDecimal(5),
                        SGST = reader.GetDecimal(6),
                        IGST = reader.GetDecimal(7),
                        Total = reader.GetDecimal(8),
                        Status = reader.GetString(9),
                        EntryDate = reader.GetDateTime(10),
                        IsApproved = reader.GetBoolean(11)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading purchase orders");
            }
        }

        public async Task<IActionResult> OnPostApproveAsync(int orderId)
        {
            if (!await _permissionService.CanEditAsync(User, "/PurchaseOrderGrid_Store"))
            {
                 return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to approve orders." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Company ID not found" });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    UPDATE tblkitchenpurchaseorder
                    SET isapproved = true
                    WHERE ""purchaseorderId"" = @OrderId
                      AND ""CompanyId"" = @CompanyId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@OrderId", orderId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                int rowsAffected = await cmd.ExecuteNonQueryAsync();

                if (rowsAffected > 0)
                {
                    return new JsonResult(new { success = true, message = "Order approved successfully" });
                }
                else
                {
                    return new JsonResult(new { success = false, message = "Order not found or already approved" });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error approving purchase order");
                return new JsonResult(new { success = false, message = "Error approving order: " + ex.Message });
            }
        }

        public async Task<IActionResult> OnGetOrderDetailsAsync(int orderId)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Company ID not found" });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        i.""IngredientName"",
                        t.""Qty"",
                        t.""Units"",
                        t.""Rate"",
                        t.""Tax"",
                        t.""Amount""
                    FROM ""tbltranskitchenpurchaseorder"" t
                    LEFT JOIN ""tblingridents"" i ON t.""IngredientId"" = i.""IngridID""
                    WHERE t.""PurchaseorderId"" = @OrderId
                      AND t.""CompanyId"" = @CompanyId";

                var items = new List<object>();
                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", orderId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        items.Add(new
                        {
                            IngredientName = reader.IsDBNull(0) ? "Unknown" : reader.GetString(0),
                            Qty = reader.IsDBNull(1) ? 0 : reader.GetDouble(1),
                            Units = reader.IsDBNull(2) ? "" : reader.GetString(2),
                            Rate = reader.IsDBNull(3) ? 0 : reader.GetDouble(3),
                            Tax = reader.IsDBNull(4) ? 0 : reader.GetDouble(4),
                            Amount = reader.IsDBNull(5) ? 0 : reader.GetDouble(5)
                        });
                    }
                }

                // Fetch Header Totals
                decimal subtotal = 0, cgst = 0, sgst = 0, igst = 0, total = 0;
                var sqlHeader = @"SELECT ""Subtotal"", ""CGST"", ""SGST"", ""IGST"", ""Total"" 
                                  FROM tblkitchenpurchaseorder 
                                  WHERE ""purchaseorderId"" = @OrderId AND ""CompanyId"" = @CompanyId";
                
                await using (var cmdH = new NpgsqlCommand(sqlHeader, con))
                {
                    cmdH.Parameters.AddWithValue("@OrderId", orderId);
                    cmdH.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var readerH = await cmdH.ExecuteReaderAsync();
                    if (await readerH.ReadAsync())
                    {
                        subtotal = readerH.IsDBNull(0) ? 0 : readerH.GetDecimal(0);
                        cgst = readerH.IsDBNull(1) ? 0 : readerH.GetDecimal(1);
                        sgst = readerH.IsDBNull(2) ? 0 : readerH.GetDecimal(2);
                        igst = readerH.IsDBNull(3) ? 0 : readerH.GetDecimal(3);
                        total = readerH.IsDBNull(4) ? 0 : readerH.GetDecimal(4);
                    }
                }

                return new JsonResult(new { 
                    success = true, 
                    items = items,
                    subtotal = subtotal,
                    cgst = cgst,
                    sgst = sgst,
                    igst = igst,
                    total = total
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading order details");
                return new JsonResult(new { success = false, message = "Error loading order details: " + ex.Message });
            }
        }
    }
}
