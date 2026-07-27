using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace
using System.Threading.Tasks; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DepartmentMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public DepartmentMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<ModelDepartment> DepartmentList { get; set; } = new List<ModelDepartment>();

        [BindProperty]
        public ModelDepartment Department { get; set; }

        // ? Get current companyId from user claims or route
        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out Guid companyid))
                return companyid;
            return Guid.Empty;
        }

        // ? Load all departments
        // ? Load all departments
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Department_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            DepartmentList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_get_departments(@p_companyid)", con);
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                DepartmentList.Add(new ModelDepartment
                {
                    DepartmentId = Convert.ToInt32(reader["DepartmentId"]),
                    DepartmentName = reader["DepartmentName"].ToString(),
                    IsActive = Convert.ToBoolean(reader["IsActive"]),
                    CompanyId = Guid.Parse(reader["CompanyId"].ToString())
                });
            }
            return Page();
        }

        // ? Get department by ID
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Department_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_get_department_by_id(@p_departmentid, @p_companyid)", con);
            cmd.Parameters.AddWithValue("@p_departmentid", id);
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                Department = new ModelDepartment
                {
                    DepartmentId = Convert.ToInt32(reader["DepartmentId"]),
                    DepartmentName = reader["DepartmentName"].ToString(),
                    IsActive = Convert.ToBoolean(reader["IsActive"]),
                    CompanyId = Guid.Parse(reader["CompanyId"].ToString())
                };
            }

            await OnGetAsync(); // reload list
            return Page();
        }

        // ? Save (Insert/Update)
        public async Task<IActionResult> OnPostSaveAsync()
        {
            // Check Permissions
            if (Department.DepartmentId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Department_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit departments.";
                    return RedirectToPage("/Department_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Department_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add departments.";
                    return RedirectToPage("/Department_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("CALL sp_save_department(@p_departmentid, @p_departmentname, @p_companyid, @p_isactive)", con);
            cmd.Parameters.AddWithValue("@p_departmentid", Department.DepartmentId);
            cmd.Parameters.AddWithValue("@p_departmentname", Department.DepartmentName ?? string.Empty);
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());
            cmd.Parameters.AddWithValue("@p_isactive", Department.IsActive);

            cmd.ExecuteNonQuery();

            return RedirectToPage("/Department_Master");
        }

        // ? Delete
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Department_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete departments.";
                return RedirectToPage("/Department_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("CALL sp_delete_department(@p_departmentid, @p_companyid)", con);
            cmd.Parameters.AddWithValue("@p_departmentid", id);
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());

            cmd.ExecuteNonQuery();

            return RedirectToPage("/Department_Master");
        }
    }
}
