using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    [Authorize] // Ensure user is logged in
    public class DesignationMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;

        public DesignationMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        [BindProperty]
        public DesignationMaster Form { get; set; } = new DesignationMaster();

        public List<DesignationMaster> DesignationList { get; set; } = new List<DesignationMaster>();

        // DepartmentList is removed

        // ? Load all records
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Designation_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            // LoadDepartments() call removed
            LoadDesignations();
            return Page();
        }

        // LoadDepartments() method is removed

        private void LoadDesignations()
        {
            DesignationList.Clear();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            // Modified query: Removed join or reference to Department
            string query = @"SELECT ""DesignationId"", ""Designation"", ""IsActive"", ""CompanyId"" FROM tbldesignation WHERE ""CompanyId"" = @p_companyid";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                DesignationList.Add(new DesignationMaster
                {
                    DesignationId = Convert.ToInt32(rdr["DesignationId"]),
                    Designation = rdr["Designation"].ToString(),
                    // DepartmentId mapping is removed
                    IsActive = rdr["IsActive"].ToString(),
                    CompanyId = Guid.Parse(rdr["CompanyId"].ToString())
                });
            }
        }

        // ? Insert / Update
        public async Task<IActionResult> OnPostAsync()
        {
            // Note: Validation for DepartmentId is no longer needed but assumed removed from the Model class

            if (!ModelState.IsValid)
            {
                // LoadDepartments() call removed
                LoadDesignations();
                return Page();
            }

            // Check Permissions (same logic as before)
            if (Form.DesignationId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Designation_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit designations.";
                    return RedirectToPage("/Designation_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Designation_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add designations.";
                    return RedirectToPage("/Designation_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query;
            if (Form.DesignationId > 0)
            {
                // Modified query: Removed ""DepartmentId"" update
                query = @"UPDATE tbldesignation SET 
                             ""Designation"" = @p_designation, 
                             ""IsActive"" = @p_isactive 
                          WHERE ""DesignationId"" = @p_designationid AND ""CompanyId"" = @p_companyid";
            }
            else
            {
                // Modified query: Removed ""DepartmentId"" column from INSERT
                query = @"INSERT INTO tbldesignation (""Designation"", ""IsActive"", ""CompanyId"") 
                             VALUES (@p_designation, @p_isactive, @p_companyid)";
            }

            using var cmd = new NpgsqlCommand(query, con);
            if (Form.DesignationId > 0)
            {
                cmd.Parameters.AddWithValue("@p_designationid", Form.DesignationId);
            }
            cmd.Parameters.AddWithValue("@p_designation", Form.Designation ?? (object)DBNull.Value);
            // Removed cmd.Parameters.AddWithValue("@p_departmentid", Form.DepartmentId);
            cmd.Parameters.AddWithValue("@p_isactive", Form.IsActive ?? (object)"Yes");
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());

            cmd.ExecuteNonQuery();

            return RedirectToPage("/Designation_Master");
        }




        // ? Edit mode
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Designation_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to edit designations.";
                return RedirectToPage("/Designation_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            // Modified query: Removed DepartmentId selection
            string query = @"SELECT ""DesignationId"", ""Designation"", ""IsActive"", ""CompanyId"" FROM tbldesignation WHERE ""DesignationId"" = @p_designationid AND ""CompanyId"" = @p_companyid";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@p_designationid", id);
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            if (rdr.Read())
            {
                Form = new DesignationMaster
                {
                    DesignationId = Convert.ToInt32(rdr["DesignationId"]),
                    Designation = rdr["Designation"].ToString(),
                    // DepartmentId mapping is removed
                    DepartmentId = 0, // Set to default or remove entirely if Model is updated
                    IsActive = rdr["IsActive"].ToString(),
                    CompanyId = Guid.Parse(rdr["CompanyId"].ToString())
                };
            }

            // LoadDepartments() call removed
            LoadDesignations();
            return Page();
        }

        // ? Delete
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission (same logic as before)
            if (!await _permissionService.CanDeleteAsync(User, "/Designation_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete designations.";
                return RedirectToPage("/Designation_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"DELETE FROM tbldesignation WHERE ""DesignationId"" = @p_designationid AND ""CompanyId"" = @p_companyid";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@p_designationid", id);
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());

            cmd.ExecuteNonQuery();

            return RedirectToPage("/Designation_Master");
        }

        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out Guid companyid))
                return companyid;
            return Guid.Empty;
        }
    }
}