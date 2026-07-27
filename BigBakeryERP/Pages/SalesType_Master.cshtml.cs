using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks; // Added namespace
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class SalesTypeMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public SalesTypeMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        // ✅ Properties
        public List<ModelSalesType> SalesTypeList { get; set; } = new List<ModelSalesType>();

        [BindProperty]
        public ModelSalesType SalesType { get; set; } = new ModelSalesType();

        // ✅ Get logged-in Company ID
        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;

            return Guid.Empty;
        }

        // ✅ On page load
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/SalesType_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadSalesTypes();
            return Page();
        }

        // ✅ Common method to load all sales types
        private void LoadSalesTypes()
        {
            SalesTypeList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            // Using direct SQL query instead of stored procedure
            // Assuming isactive exists as it is used in the UI, though not explicitly listed in the user's short snippet.
            using var cmd = new NpgsqlCommand("SELECT salestypeid, salestype, \"CompanyId\", isactive FROM tblsalestypemaster WHERE \"CompanyId\" = @p_companyid", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                SalesTypeList.Add(new ModelSalesType
                {
                    SalestypeId = Convert.ToInt32(reader["salestypeid"]),
                    SalestypeName = reader["salestype"].ToString(),
                    CompanyId = Guid.Parse(reader["CompanyId"].ToString()),
                    IsActive = reader["isactive"] != DBNull.Value && Convert.ToBoolean(reader["isactive"])
                });
            }
        }

        // ✅ Edit Record
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/SalesType_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            LoadSalesTypes(); // refresh list background

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("SELECT salestypeid, salestype, \"CompanyId\", isactive FROM tblsalestypemaster WHERE salestypeid = @p_salestypeid AND \"CompanyId\" = @p_companyid", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_salestypeid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                SalesType = new ModelSalesType
                {
                    SalestypeId = Convert.ToInt32(reader["salestypeid"]),
                    SalestypeName = reader["salestype"].ToString(),
                    CompanyId = Guid.Parse(reader["CompanyId"].ToString()),
                    IsActive = reader["isactive"] != DBNull.Value && Convert.ToBoolean(reader["isactive"])
                };
            }
            return Page();
        }

        // ✅ Save / Update Record (no redirect)
        public async Task<IActionResult> OnPostSaveAsync()
        {
            // Check Permissions
            if (SalesType.SalestypeId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/SalesType_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit sales types.";
                    return RedirectToPage("/SalesType_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/SalesType_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add sales types.";
                    return RedirectToPage("/SalesType_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            if (SalesType.SalestypeId > 0)
            {
                // Update
                using var cmd = new NpgsqlCommand("UPDATE tblsalestypemaster SET salestype = @p_salestype, isactive = @p_isactive WHERE salestypeid = @p_salestypeid AND \"CompanyId\" = @p_companyid", con);
                cmd.Parameters.Add(new NpgsqlParameter("p_salestypeid", NpgsqlDbType.Integer) { Value = SalesType.SalestypeId });
                cmd.Parameters.Add(new NpgsqlParameter("p_salestype", NpgsqlDbType.Varchar) { Value = SalesType.SalestypeName ?? string.Empty });
                cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.Parameters.Add(new NpgsqlParameter("p_isactive", NpgsqlDbType.Boolean) { Value = SalesType.IsActive });
                cmd.ExecuteNonQuery();
            }
            else
            {
                // Insert
                using var cmd = new NpgsqlCommand("INSERT INTO tblsalestypemaster (salestype, \"CompanyId\", isactive) VALUES (@p_salestype, @p_companyid, @p_isactive)", con);
                cmd.Parameters.Add(new NpgsqlParameter("p_salestype", NpgsqlDbType.Varchar) { Value = SalesType.SalestypeName ?? string.Empty });
                cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.Parameters.Add(new NpgsqlParameter("p_isactive", NpgsqlDbType.Boolean) { Value = SalesType.IsActive });
                cmd.ExecuteNonQuery();
            }

            // ✅ Refresh list and clear form
            LoadSalesTypes();
            SalesType = new ModelSalesType();
            return RedirectToPage();
        }

        // ✅ Delete Record (no redirect)
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/SalesType_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete sales types.";
                return RedirectToPage("/SalesType_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("DELETE FROM tblsalestypemaster WHERE salestypeid = @p_salestypeid AND \"CompanyId\" = @p_companyid", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_salestypeid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            cmd.ExecuteNonQuery();

            // ✅ Refresh list
            LoadSalesTypes();
            return RedirectToPage();
        }
    }
}
