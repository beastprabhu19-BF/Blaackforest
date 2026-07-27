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
    public class FlavourMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public FlavourMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<FlavourMaster> FlavourList { get; set; } = new();

        [BindProperty]
        public FlavourMaster Form { get; set; } = new();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        // ? Load all Flavours
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Flavour_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            await LoadFlavoursAsync();
            return Page();
        }

        private async Task LoadFlavoursAsync()
        {
            FlavourList.Clear();

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var cmd = new NpgsqlCommand(
       "SELECT o_flavourid, o_flavourname, o_isactive " +
       "FROM sp_manage_flavourmaster(@p_mode, @p_flavourid, @p_flavourname, @p_isactive, @p_companyid)", con);

            cmd.Parameters.Add(new NpgsqlParameter("p_mode", NpgsqlDbType.Text) { Value = "SELECT_ALL" });
            cmd.Parameters.Add(new NpgsqlParameter("p_flavourid", NpgsqlDbType.Integer) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_flavourname", NpgsqlDbType.Text) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_isactive", NpgsqlDbType.Boolean) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });


            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                FlavourList.Add(new FlavourMaster
                {
                    flavourid = reader.GetInt32(0),
                    flavourname = reader.GetString(1),
                    isactive = reader.GetBoolean(2)
                });
            }
        }

        // ? Insert / Update
        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.flavourid > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Flavour_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit flavours.";
                    return RedirectToPage("/Flavour_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Flavour_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add flavours.";
                    return RedirectToPage("/Flavour_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string mode = Form.flavourid > 0 ? "UPDATE" : "INSERT";

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_flavourmaster(@p_mode, @p_flavourid, @p_flavourname, @p_isactive, @p_companyid)", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_mode", NpgsqlDbType.Text) { Value = mode });
            cmd.Parameters.Add(new NpgsqlParameter("p_flavourid", NpgsqlDbType.Integer) { Value = Form.flavourid > 0 ? Form.flavourid : (object)DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_flavourname", NpgsqlDbType.Text) { Value = Form.flavourname ?? string.Empty });
            cmd.Parameters.Add(new NpgsqlParameter("p_isactive", NpgsqlDbType.Boolean) { Value = Form.isactive });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            await cmd.ExecuteReaderAsync();

            return RedirectToPage();
        }

        // ? Delete
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Flavour_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete flavours.";
                return RedirectToPage("/Flavour_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_flavourmaster(p_mode := 'DELETE', p_flavourid := @p_flavourid, p_companyid := @p_companyid)", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_flavourid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            await cmd.ExecuteReaderAsync();

            return RedirectToPage();
        }

        // ? Edit
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Flavour_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadFlavoursAsync(); // reload list for table display

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var cmd = new NpgsqlCommand("SELECT o_flavourid, o_flavourname, o_isactive FROM sp_manage_flavourmaster(p_mode := 'SELECT_BY_ID', p_flavourid := @p_flavourid, p_companyid := @p_companyid)", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_flavourid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                Form = new FlavourMaster
                {
                    flavourid = reader.GetInt32(0),
                    flavourname = reader.GetString(1),
                    isactive = reader.GetBoolean(2)
                };
            }

            return Page();
        }
    }
}
