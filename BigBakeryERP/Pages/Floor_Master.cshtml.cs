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
    public class FloorMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public FloorMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<FloorModel> FloorList { get; set; } = new();

        [BindProperty]
        public FloorFormModel Form { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Floor_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadFloors();
            return Page();
        }

        private void LoadFloors()
        {
            FloorList.Clear();

            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();
                string query = @"SELECT ""FloorId"", ""FloorName"", ""CompanyId""
                                 FROM tblfloor
                                 ORDER BY ""FloorId"" DESC";

                using (var cmd = new NpgsqlCommand(query, con))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        FloorList.Add(new FloorModel
                        {
                            FloorId = reader.GetInt32(0),
                            FloorName = reader.GetString(1),
                            CompanyId = reader.GetGuid(2)
                        });
                    }
                }
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.FloorId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Floor_Master"))
                {
                    TempData["Error"] = "You do not have permission to edit floors.";
                    return RedirectToPage("/Floor_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Floor_Master"))
                {
                    TempData["Error"] = "You do not have permission to add floors.";
                    return RedirectToPage("/Floor_Master");
                }
            }

            if (!ModelState.IsValid)
            {
                LoadFloors();
                return Page();
            }

            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();

                string mode = Form.FloorId > 0 ? "UPDATE" : "INSERT";

                using (var cmd = new NpgsqlCommand("SELECT sp_manage_floor(@mode, @floorid, @floorname, @companyid)", con))
                {
                    cmd.Parameters.AddWithValue("@mode", mode);
                    cmd.Parameters.AddWithValue("@floorid", Form.FloorId > 0 ? Form.FloorId : (object)DBNull.Value);
                    cmd.Parameters.AddWithValue("@floorname", Form.FloorName);
                    cmd.Parameters.AddWithValue("@companyid", GetCompanyId() == Guid.Empty ? Guid.NewGuid() : GetCompanyId());

                    cmd.ExecuteNonQuery();
                }
            }

            return RedirectToPage("Floor_Master");
        }

        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Floor_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();
                string query = @"SELECT ""FloorId"", ""FloorName"", ""CompanyId"" 
                                 FROM tblfloor 
                                 WHERE ""FloorId"" = @floorid";

                using (var cmd = new NpgsqlCommand(query, con))
                {
                    cmd.Parameters.AddWithValue("@floorid", id);

                    using (var reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            Form = new FloorFormModel
                            {
                                FloorId = reader.GetInt32(0),
                                FloorName = reader.GetString(1),
                                CompanyId = reader.GetGuid(2)
                            };
                        }
                    }
                }
            }

            LoadFloors();
            return Page();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Floor_Master"))
            {
                TempData["Error"] = "You do not have permission to delete floors.";
                return RedirectToPage("/Floor_Master");
            }

            using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();

                using (var cmd = new NpgsqlCommand("SELECT sp_manage_floor(@mode, @floorid)", con))
                {
                    cmd.Parameters.AddWithValue("@mode", "DELETE");
                    cmd.Parameters.AddWithValue("@floorid", id);
                    cmd.ExecuteNonQuery();
                }
            }

            return RedirectToPage("Floor_Master");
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
