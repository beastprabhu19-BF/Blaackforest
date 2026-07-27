using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System;
using System.Collections.Generic;
using BigBakeryERP.Models;
using System.Security.Claims;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace
using System.Threading.Tasks; // Added namespace
using System.Linq; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class RackMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public RackMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<RackFormModel> RackList { get; set; } = new();
        public List<FloorModel> FloorList { get; set; } = new();

        [BindProperty]
        public RackFormModel Form { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Rack_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadFloors();
            LoadRacks();
            return Page();
        }

        private void LoadFloors()
        {
            FloorList.Clear();
            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();
                string query = @"SELECT ""FloorId"", ""FloorName"" FROM tblfloor WHERE ""IsActive""='true' ORDER BY ""FloorName"" ASC";

                using (var cmd = new NpgsqlCommand(query, con))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        FloorList.Add(new FloorModel
                        {
                            FloorId = reader.GetInt32(0),
                            FloorName = reader.GetString(1)
                        });
                    }
                }
            }
        }

        private void LoadRacks()
        {
            RackList.Clear();
            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();
                string query = @"SELECT r.""RackId"", r.""RackName"", f.""FloorName"", r.""FloorId"", r.""CompanyId""
                                 FROM tblrack r
                                 LEFT JOIN tblfloor f ON r.""FloorId"" = f.""FloorId""
                                 ORDER BY r.""RackId"" DESC";

                using (var cmd = new NpgsqlCommand(query, con))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        RackList.Add(new RackFormModel
                        {
                            RackId = reader.GetInt32(0),
                            RackName = reader.GetString(1),
                            FloorId = reader.GetInt32(3),
                            CompanyId = reader.GetGuid(4)
                        });
                    }
                }
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.RackId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Rack_Master"))
                {
                    TempData["Error"] = "You do not have permission to edit racks.";
                    return RedirectToPage("/Rack_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Rack_Master"))
                {
                    TempData["Error"] = "You do not have permission to add racks.";
                    return RedirectToPage("/Rack_Master");
                }
            }

            if (!ModelState.IsValid)
            {
                LoadFloors();
                LoadRacks();
                return Page();
            }

            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();

                string mode = Form.RackId > 0 ? "UPDATE" : "INSERT";
                using (var cmd = new NpgsqlCommand("SELECT sp_manage_rack(@mode, @rackid, @rackname, @floorid, @companyid)", con))
                {
                    cmd.Parameters.AddWithValue("@mode", mode);
                    cmd.Parameters.AddWithValue("@rackid", Form.RackId > 0 ? Form.RackId : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@rackname", Form.RackName);
                    cmd.Parameters.AddWithValue("@floorid", Form.FloorId);
                    cmd.Parameters.AddWithValue("@companyid", GetCompanyId() == Guid.Empty ? Guid.NewGuid() : GetCompanyId());

                    cmd.ExecuteNonQuery();
                }
            }

            return RedirectToPage("Rack_Master");
        }

        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Rack_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();
                string query = @"SELECT ""RackId"", ""RackName"", ""FloorId"", ""CompanyId"" 
                                 FROM tblrack 
                                 WHERE ""RackId"" = @rackid";

                using (var cmd = new NpgsqlCommand(query, con))
                {
                    cmd.Parameters.AddWithValue("@rackid", id);

                    using (var reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            Form = new RackFormModel
                            {
                                RackId = reader.GetInt32(0),
                                RackName = reader.GetString(1),
                                FloorId = reader.GetInt32(2),
                                CompanyId = reader.GetGuid(3)
                            };
                        }
                    }
                }
            }

            LoadFloors();
            LoadRacks();
            return Page();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Rack_Master"))
            {
                TempData["Error"] = "You do not have permission to delete racks.";
                return RedirectToPage("/Rack_Master");
            }

            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();

                using (var cmd = new NpgsqlCommand("SELECT sp_manage_rack(@mode, @rackid)", con))
                {
                    cmd.Parameters.AddWithValue("@mode", "DELETE");
                    cmd.Parameters.AddWithValue("@rackid", id);
                    cmd.ExecuteNonQuery();
                }
            }

            return RedirectToPage("Rack_Master");
        }
        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;

            return Guid.Empty;
        }
    }
}
