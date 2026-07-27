using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BCrypt.Net;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    [Authorize] // Ensure user is logged in
    public class EmployeeMasterModel : PageModel
    {
        private readonly string? _conn;
        private readonly ILogger<EmployeeMasterModel> _logger;
        private readonly IPermissionService _permissionService;

        public EmployeeMasterModel(IConfiguration configuration, ILogger<EmployeeMasterModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            BranchList = new List<BranchMaster>();
            RoleList = new List<ModelRole>();
            EmployeeList = new List<EmployeeMaster>();
        }

        [BindProperty]
        public EmployeeMaster? Employee { get; set; }

        [BindProperty]
        public int SelectedRoleId { get; set; }

        public List<BranchMaster> BranchList { get; set; }
        public List<ModelRole> RoleList { get; set; }
        public List<EmployeeMaster> EmployeeList { get; set; }
        public bool IsListMode { get; set; } = true;

        public async Task<IActionResult> OnGetAsync(Guid? id, string? action)
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Employee_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Check if user is tenant (User role) and deny access to master pages
            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadBranches();
            LoadRoles();

            if (id.HasValue && id.Value != Guid.Empty)
            {
                // Edit Mode
                IsListMode = false;
                LoadEmployee(id.Value);
            }
            else if (action == "create")
            {
                // Create Mode
                IsListMode = false;
                Employee = new EmployeeMaster();
            }
            else
            {
                // List Mode
                IsListMode = true;
                LoadEmployees();
            }

            return Page();
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;

            return Guid.Empty;
        }

        private void LoadEmployees()
        {
            EmployeeList = new List<EmployeeMaster>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                
                // Joined with tblbranchmaster to get Branch Name if needed
                // Joined with Users and tblRole to get Role Name
                string query = @"
                    SELECT e.""EmployeeId"", e.""EmployeeCode"", e.""EmployeeName"", e.""MobileNo"", 
                           e.""Email"", e.""Designation"", e.""Department"", e.""IsActive"",
                           b.""BranchName"", r.RoleName
                    FROM tblemployee e
                    LEFT JOIN tblbranchmaster b ON e.""TenantId"" = b.""TenantId""
                    LEFT JOIN public.""Users"" u ON e.""EmployeeId"" = u.""EmployeeId""
                    LEFT JOIN tblRole r ON u.""EmpRoleId"" = CAST(r.RoleId AS VARCHAR)
                    WHERE e.""CompanyId"" = @CompanyId
                    ORDER BY e.""EmployeeName""";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    EmployeeList.Add(new EmployeeMaster
                    {
                        EmployeeId = reader.GetGuid(reader.GetOrdinal("EmployeeId")),
                        EmployeeCode = reader.IsDBNull(reader.GetOrdinal("EmployeeCode")) ? null : reader.GetString(reader.GetOrdinal("EmployeeCode")),
                        EmployeeName = reader.GetString(reader.GetOrdinal("EmployeeName")),
                        MobileNo = reader.IsDBNull(reader.GetOrdinal("MobileNo")) ? null : reader.GetString(reader.GetOrdinal("MobileNo")),
                        Email = reader.IsDBNull(reader.GetOrdinal("Email")) ? null : reader.GetString(reader.GetOrdinal("Email")),
                        Designation = reader.IsDBNull(reader.GetOrdinal("Designation")) ? null : reader.GetString(reader.GetOrdinal("Designation")),
                        IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive")),
                        RoleName = reader.IsDBNull(reader.GetOrdinal("RoleName")) ? null : reader.GetString(reader.GetOrdinal("RoleName"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading employees.");
            }
        }

        private void LoadEmployee(Guid id)
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();

                string query = @"SELECT * FROM tblemployee WHERE ""EmployeeId"" = @EmployeeId";
                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@EmployeeId", id);

                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    Employee = new EmployeeMaster
                    {
                        EmployeeId = reader.GetGuid(reader.GetOrdinal("EmployeeId")),
                        TenantId = reader.GetGuid(reader.GetOrdinal("TenantId")),
                        EmployeeCode = reader.IsDBNull(reader.GetOrdinal("EmployeeCode")) ? null : reader.GetString(reader.GetOrdinal("EmployeeCode")),
                        EmployeeName = reader.GetString(reader.GetOrdinal("EmployeeName")),
                        MobileNo = reader.IsDBNull(reader.GetOrdinal("MobileNo")) ? null : reader.GetString(reader.GetOrdinal("MobileNo")),
                        Email = reader.IsDBNull(reader.GetOrdinal("Email")) ? null : reader.GetString(reader.GetOrdinal("Email")),
                        Designation = reader.IsDBNull(reader.GetOrdinal("Designation")) ? null : reader.GetString(reader.GetOrdinal("Designation")),
                        Department = reader.IsDBNull(reader.GetOrdinal("Department")) ? null : reader.GetString(reader.GetOrdinal("Department")),
                        WorkAddress = reader.IsDBNull(reader.GetOrdinal("WorkAddress")) ? null : reader.GetString(reader.GetOrdinal("WorkAddress")),
                        WorkPhone = reader.IsDBNull(reader.GetOrdinal("WorkPhone")) ? null : reader.GetString(reader.GetOrdinal("WorkPhone")),
                        WorkMobile = reader.IsDBNull(reader.GetOrdinal("WorkMobile")) ? null : reader.GetString(reader.GetOrdinal("WorkMobile")),
                        WorkEmail = reader.IsDBNull(reader.GetOrdinal("WorkEmail")) ? null : reader.GetString(reader.GetOrdinal("WorkEmail")),
                        Unit = reader.IsDBNull(reader.GetOrdinal("Unit")) ? null : reader.GetString(reader.GetOrdinal("Unit")),
                        JobPosition = reader.IsDBNull(reader.GetOrdinal("JobPosition")) ? null : reader.GetString(reader.GetOrdinal("JobPosition")),
                        EmploymentType = reader.IsDBNull(reader.GetOrdinal("EmploymentType")) ? null : reader.GetString(reader.GetOrdinal("EmploymentType")),
                        CompanyLocation = reader.IsDBNull(reader.GetOrdinal("CompanyLocation")) ? null : reader.GetString(reader.GetOrdinal("CompanyLocation")),
                        DateOfJoining = reader.IsDBNull(reader.GetOrdinal("DateOfJoining")) ? (DateTime?)null : reader.GetDateTime(reader.GetOrdinal("DateOfJoining")),
                        IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
                    };
                }
                reader.Close();

                // Fetch User Details (UserName, Role)
                string userQuery = @"SELECT ""UserName"", ""EmpRoleId"" FROM public.""Users"" WHERE ""EmployeeId"" = @EmployeeId";
                using var userCmd = new NpgsqlCommand(userQuery, con);
                userCmd.Parameters.AddWithValue("@EmployeeId", id);
                using var userReader = userCmd.ExecuteReader();
                if (userReader.Read())
                {
                    if (Employee != null)
                    {
                        Employee.UserName = userReader.IsDBNull(0) ? null : userReader.GetString(0);
                    }
                    if (!userReader.IsDBNull(1))
                    {
                        var roleIdObj = userReader.GetValue(1);
                        if (roleIdObj != DBNull.Value)
                        {
                            if (roleIdObj is int intVal)
                            {
                                SelectedRoleId = intVal;
                            }
                            else if (int.TryParse(roleIdObj.ToString(), out int parsedVal))
                            {
                                SelectedRoleId = parsedVal;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading employee details.");
            }
        }

        private void LoadBranches()
        {
            BranchList = new List<BranchMaster>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();

                string query = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";
                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
                using var reader = cmd.ExecuteReader();

                while (reader.Read())
                {
                    BranchList.Add(new BranchMaster
                    {
                        TenantId = reader.GetGuid(0),
                        BranchName = reader["BranchName"] as string
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches.");
            }
        }

        private void LoadRoles()
        {
            RoleList = new List<ModelRole>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();

                string query = @"
                    SELECT r.RoleId, r.RoleName, r.DeptId, r.DesgnId, r.IsActive, r.CompanyId,
                           d.""DepartmentName"", dg.""Designation"" as DesignationName
                    FROM tblRole r
                    LEFT JOIN tblDepartment d ON r.DeptId = d.""DepartmentId""
                    LEFT JOIN tblDesignation dg ON r.DesgnId = dg.""DesignationId""
                    WHERE r.CompanyId = @CompanyId
                    ORDER BY r.RoleName";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    RoleList.Add(new ModelRole
                    {
                        RoleId = reader.GetInt32(reader.GetOrdinal("RoleId")),
                        RoleName = reader.GetString(reader.GetOrdinal("RoleName")),
                        DeptId = reader.GetInt32(reader.GetOrdinal("DeptId")),
                        DesgnId = reader.GetInt32(reader.GetOrdinal("DesgnId")),
                        IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive")),
                        CompanyId = reader.GetGuid(reader.GetOrdinal("CompanyId")),
                        DepartmentName = reader.IsDBNull(reader.GetOrdinal("DepartmentName")) ? "" : reader.GetString(reader.GetOrdinal("DepartmentName")),
                        DesignationName = reader.IsDBNull(reader.GetOrdinal("DesignationName")) ? "" : reader.GetString(reader.GetOrdinal("DesignationName"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading roles.");
            }
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            if (Employee == null)
            {
                TempData["ErrorMessage"] = "Employee data is missing!";
                return RedirectToPage("/Employee_Master");
            }

            // Ensure Email is same as WorkEmail
            if (string.IsNullOrEmpty(Employee.Email))
                Employee.Email = Employee.WorkEmail;

            // Check Permissions
            if (Employee.EmployeeId != Guid.Empty)
            {
                if (!await _permissionService.CanEditAsync(User, "/Employee_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit employees.";
                    return RedirectToPage("/Employee_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Employee_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add employees.";
                    return RedirectToPage("/Employee_Master");
                }
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                _logger.LogInformation("Database connection opened for saving employee.");

                using var transaction = con.BeginTransaction();

                try 
                {
                    var companyId = GetCompanyId();
                    Guid employeeId;

                    if (Employee.EmployeeId == Guid.Empty)
                    {
                        // INSERT
                        employeeId = Guid.NewGuid();
                        Employee.EmployeeId = employeeId;

                        string insertQuery = @"
                            INSERT INTO tblemployee(
                                ""EmployeeId"", ""TenantId"", ""CompanyId"",
                                ""EmployeeCode"", ""EmployeeName"", ""MobileNo"", ""Email"",
                                ""Designation"", ""Department"", ""WorkAddress"", ""WorkPhone"",
                                ""WorkMobile"", ""WorkEmail"", ""Unit"", ""JobPosition"",
                                ""EmploymentType"", ""CompanyLocation"", ""DateOfJoining"",
                                ""IsActive"", ""CreatedAt"", ""UpdatedAt""
                            )
                            VALUES (
                                @EmployeeId, @TenantId, @CompanyId,
                                @EmployeeCode, @EmployeeName, @MobileNo, @Email,
                                @Designation, @Department, @WorkAddress, @WorkPhone,
                                @WorkMobile, @WorkEmail, @Unit, @JobPosition,
                                @EmploymentType, @CompanyLocation, @DateOfJoining,
                                @IsActive, @CreatedAt, NULL
                            )";

                        using var cmd = new NpgsqlCommand(insertQuery, con, transaction);
                        cmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                        cmd.Parameters.AddWithValue("@TenantId", Employee.TenantId);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        cmd.Parameters.AddWithValue("@EmployeeCode", (object?)Employee.EmployeeCode ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@EmployeeName", (object?)Employee.EmployeeName ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@MobileNo", (object?)Employee.WorkMobile ?? DBNull.Value); 
                        cmd.Parameters.AddWithValue("@Email", (object?)Employee.Email ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Designation", (object?)Employee.Designation ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Department", (object?)Employee.Department ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@WorkAddress", (object?)Employee.WorkAddress ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@WorkPhone", (object?)Employee.WorkPhone ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@WorkMobile", (object?)Employee.WorkMobile ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@WorkEmail", (object?)Employee.WorkEmail ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Unit", (object?)Employee.Unit ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@JobPosition", (object?)Employee.JobPosition ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@EmploymentType", (object?)Employee.EmploymentType ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@CompanyLocation", (object?)Employee.CompanyLocation ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@DateOfJoining", (object?)Employee.DateOfJoining ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@IsActive", true);
                        cmd.Parameters.AddWithValue("@CreatedAt", DateTime.Now);
                        
                        cmd.ExecuteNonQuery();

                        // Insert User
                        string hashedPassword = string.IsNullOrEmpty(Employee.PasswordHash)
                            ? string.Empty
                            : BCrypt.Net.BCrypt.HashPassword(Employee.PasswordHash);

                        string insertUserQuery = @"
                            INSERT INTO public.""Users""(
                                ""UserId"", ""EmployeeId"", ""UserName"", ""PasswordHash"",
                                ""Role"", ""CreatedAt"", ""TenantId"", ""CompanyId"", ""Email"", ""EmpRoleId""
                            )
                            VALUES (
                                @UserId, @EmployeeId, @UserName, @PasswordHash,
                                'Employee', @CreatedAt, @TenantId, @CompanyId, @Email, @EmpRoleId
                            )";

                        using var userCmd = new NpgsqlCommand(insertUserQuery, con, transaction);
                        userCmd.Parameters.AddWithValue("@UserId", Guid.NewGuid());
                        userCmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                        userCmd.Parameters.AddWithValue("@UserName", (object?)Employee.UserName ?? DBNull.Value);
                        userCmd.Parameters.AddWithValue("@PasswordHash", hashedPassword);
                        userCmd.Parameters.AddWithValue("@CreatedAt", DateTime.Now);
                        userCmd.Parameters.AddWithValue("@TenantId", Employee.TenantId);
                        userCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        userCmd.Parameters.AddWithValue("@Email", (object?)Employee.Email ?? DBNull.Value);
                        userCmd.Parameters.AddWithValue("@EmpRoleId", SelectedRoleId > 0 ? (object)SelectedRoleId : DBNull.Value);

                        userCmd.ExecuteNonQuery();
                    }
                    else
                    {
                        // UPDATE
                        employeeId = Employee.EmployeeId;

                        string updateQuery = @"
                            UPDATE tblemployee
                            SET
                                ""EmployeeCode"" = @EmployeeCode,
                                ""EmployeeName"" = @EmployeeName,
                                ""MobileNo"" = @MobileNo,
                                ""Email"" = @Email,
                                ""Designation"" = @Designation,
                                ""Department"" = @Department,
                                ""WorkAddress"" = @WorkAddress,
                                ""WorkPhone"" = @WorkPhone,
                                ""WorkMobile"" = @WorkMobile,
                                ""WorkEmail"" = @WorkEmail,
                                ""Unit"" = @Unit,
                                ""JobPosition"" = @JobPosition,
                                ""EmploymentType"" = @EmploymentType,
                                ""CompanyLocation"" = @CompanyLocation,
                                ""DateOfJoining"" = @DateOfJoining,
                                ""IsActive"" = @IsActive,
                                ""UpdatedAt"" = @UpdatedAt,
                                ""TenantId"" = @TenantId
                            WHERE ""EmployeeId"" = @EmployeeId";

                        using var cmd = new NpgsqlCommand(updateQuery, con, transaction);
                        cmd.Parameters.AddWithValue("@EmployeeCode", (object?)Employee.EmployeeCode ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@EmployeeName", (object?)Employee.EmployeeName ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@MobileNo", (object?)Employee.WorkMobile ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Email", (object?)Employee.Email ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Designation", (object?)Employee.Designation ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Department", (object?)Employee.Department ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@WorkAddress", (object?)Employee.WorkAddress ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@WorkPhone", (object?)Employee.WorkPhone ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@WorkMobile", (object?)Employee.WorkMobile ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@WorkEmail", (object?)Employee.WorkEmail ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Unit", (object?)Employee.Unit ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@JobPosition", (object?)Employee.JobPosition ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@EmploymentType", (object?)Employee.EmploymentType ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@CompanyLocation", (object?)Employee.CompanyLocation ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@DateOfJoining", (object?)Employee.DateOfJoining ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@IsActive", true);
                        cmd.Parameters.AddWithValue("@UpdatedAt", DateTime.Now);
                        cmd.Parameters.AddWithValue("@TenantId", Employee.TenantId);
                        cmd.Parameters.AddWithValue("@EmployeeId", employeeId);

                        cmd.ExecuteNonQuery();

                        // Update EmpRoleId in Users table
                        string updateUserQuery = @"
                            UPDATE public.""Users""
                            SET ""EmpRoleId"" = @EmpRoleId,
                                ""TenantId"" = @TenantId
                            WHERE ""EmployeeId"" = @EmployeeId";

                        using var userCmd = new NpgsqlCommand(updateUserQuery, con, transaction);
                        userCmd.Parameters.AddWithValue("@EmpRoleId", SelectedRoleId > 0 ? (object)SelectedRoleId : DBNull.Value);
                        userCmd.Parameters.AddWithValue("@TenantId", Employee.TenantId);
                        userCmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                        
                        userCmd.ExecuteNonQuery();
                    }

                    transaction.Commit();
                    TempData["SuccessMessage"] = "Employee saved successfully!";
                    _logger.LogInformation("Employee saved via direct SQL successfully.");
                }
                catch (Exception)
                {
                    transaction.Rollback();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving employee via direct SQL.");
                TempData["ErrorMessage"] = "Error saving employee!";
            }

            return RedirectToPage("/Employee_Master");
        }

        public async Task<IActionResult> OnPostDeleteAsync(Guid id)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/Employee_Master"))
            {
                TempData["ErrorMessage"] = "Permission denied.";
                return RedirectToPage("/Employee_Master");
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                using var transaction = await con.BeginTransactionAsync();

                try
                {
                    // 1. Delete associated user
                    const string deleteUserSql = @"DELETE FROM public.""Users"" WHERE ""EmployeeId"" = @EmployeeId;";
                    using (var cmd = new NpgsqlCommand(deleteUserSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@EmployeeId", id);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // 2. Delete employee
                    const string deleteEmpSql = @"DELETE FROM public.tblemployee WHERE ""EmployeeId"" = @EmployeeId AND ""CompanyId"" = @CompanyId;";
                    using (var cmd = new NpgsqlCommand(deleteEmpSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@EmployeeId", id);
                        cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
                        await cmd.ExecuteNonQueryAsync();
                    }

                    await transaction.CommitAsync();
                    TempData["SuccessMessage"] = "Employee deleted successfully!";
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Error executing employee delete transaction.");
                    TempData["ErrorMessage"] = "Failed to delete employee. It may be referenced by other records.";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting employee.");
                TempData["ErrorMessage"] = "Failed to delete employee.";
            }

            return RedirectToPage("/Employee_Master");
        }
    }
}
