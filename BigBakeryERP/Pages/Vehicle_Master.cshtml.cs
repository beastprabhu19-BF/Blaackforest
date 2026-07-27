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
    public class VehicleMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public VehicleMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<VehicleModel> VehicleList { get; set; } = new();

        [BindProperty]
        public VehicleModel Form { get; set; } = new();

        // ? Get CompanyId from user claims (same as FlavourMaster)
        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        // ? Load all vehicles
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Vehicle_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadVehicles();
            return Page();
        }

        private void LoadVehicles()
        {
            VehicleList.Clear();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand(
                "SELECT VehicleID, VehicleNumber, VehicleType, Notes, IsActive, Status, CompanyId " +
                "FROM sp_manage_vehiclemaster(@p_mode, @p_vehicleid, @p_vehiclenumber, @p_vehicletype, @p_notes, @p_isactive, @p_status, @p_companyid)", con);

            cmd.Parameters.Add(new NpgsqlParameter("p_mode", NpgsqlDbType.Text) { Value = "SELECT" });
            cmd.Parameters.Add(new NpgsqlParameter("p_vehicleid", NpgsqlDbType.Integer) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_vehiclenumber", NpgsqlDbType.Varchar) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_vehicletype", NpgsqlDbType.Varchar) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_notes", NpgsqlDbType.Text) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_isactive", NpgsqlDbType.Varchar) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_status", NpgsqlDbType.Varchar) { Value = DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                VehicleList.Add(new VehicleModel
                {
                    VehicleID = reader.GetInt32(0),
                    VehicleNumber = reader.GetString(1),
                    VehicleType = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    Notes = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    IsActive = reader.IsDBNull(4) ? "No" : reader.GetString(4),
                    Status = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    CompanyId = reader.GetGuid(6)
                });
            }
        }

        // ? Insert / Update
        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.VehicleID > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Vehicle_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit vehicles.";
                    return RedirectToPage("/Vehicle_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Vehicle_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add vehicles.";
                    return RedirectToPage("/Vehicle_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string mode = Form.VehicleID > 0 ? "UPDATE" : "INSERT";

            using var cmd = new NpgsqlCommand(
                "SELECT * FROM sp_manage_vehiclemaster(@p_mode, @p_vehicleid, @p_vehiclenumber, @p_vehicletype, @p_notes, @p_isactive, @p_status, @p_companyid)", con);

            cmd.Parameters.Add(new NpgsqlParameter("p_mode", NpgsqlDbType.Text) { Value = mode });
            cmd.Parameters.Add(new NpgsqlParameter("p_vehicleid", NpgsqlDbType.Integer) { Value = Form.VehicleID > 0 ? Form.VehicleID : (object)DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_vehiclenumber", NpgsqlDbType.Varchar) { Value = Form.VehicleNumber ?? string.Empty });
            cmd.Parameters.Add(new NpgsqlParameter("p_vehicletype", NpgsqlDbType.Varchar) { Value = Form.VehicleType ?? string.Empty });
            cmd.Parameters.Add(new NpgsqlParameter("p_notes", NpgsqlDbType.Text) { Value = Form.Notes ?? string.Empty });
            cmd.Parameters.Add(new NpgsqlParameter("p_isactive", NpgsqlDbType.Varchar) { Value = Form.IsActive ?? "Yes" });
            cmd.Parameters.Add(new NpgsqlParameter("p_status", NpgsqlDbType.Varchar) { Value = Form.Status ?? "Active" });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            cmd.ExecuteReader();
            return RedirectToPage();
        }

        // ? Delete
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Vehicle_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete vehicles.";
                return RedirectToPage("/Vehicle_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand(
                "SELECT * FROM sp_manage_vehiclemaster(p_mode := 'DELETE', p_vehicleid := @p_vehicleid, p_companyid := @p_companyid)", con);

            cmd.Parameters.Add(new NpgsqlParameter("p_vehicleid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            cmd.ExecuteReader();
            return RedirectToPage();
        }

        // ? Edit (Load single record)
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Vehicle_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            LoadVehicles(); // Reload table for view

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand(
                "SELECT VehicleID, VehicleNumber, VehicleType, Notes, IsActive, Status, CompanyId " +
                "FROM sp_manage_vehiclemaster(p_mode := 'SELECT_BY_ID', p_vehicleid := @p_vehicleid, p_companyid := @p_companyid)", con);

            cmd.Parameters.Add(new NpgsqlParameter("p_vehicleid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                Form = new VehicleModel
                {
                    VehicleID = reader.GetInt32(0),
                    VehicleNumber = reader.GetString(1),
                    VehicleType = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    Notes = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    IsActive = reader.IsDBNull(4) ? "No" : reader.GetString(4),
                    Status = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    CompanyId = reader.GetGuid(6)
                };
            }

            return Page();
        }
    }
}
