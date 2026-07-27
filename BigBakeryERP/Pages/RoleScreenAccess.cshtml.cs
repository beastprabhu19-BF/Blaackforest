using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class RoleScreenAccessModel : PageModel
    {
        private readonly string _conn;

        public RoleScreenAccessModel(IConfiguration configuration)
        {
            _conn = configuration.GetConnectionString("MainDb")!;
        }

        [BindProperty]
        public int SelectedRoleId { get; set; }

        public List<ModelRole> RoleList { get; set; } = new List<ModelRole>();
        [BindProperty]
        public List<ModelRoleScreenAccess> ScreenPermissions { get; set; } = new List<ModelRoleScreenAccess>();

        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out Guid companyid))
                return companyid;
            return Guid.Empty;
        }

        public void OnGet()
        {
            LoadRoles();
        }

        public IActionResult OnGetLoadPermissions(int roleId)
        {
            LoadRoles();
            SelectedRoleId = roleId;
            LoadScreenPermissions(roleId);
            return Page();
        }

        private void LoadRoles()
        {
            RoleList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"
                SELECT r.RoleId, r.RoleName, r.DeptId, r.DesgnId, r.IsActive, r.CompanyId,
                       d.""DepartmentName"", dg.""Designation"" as DesignationName
                FROM tblRole r
                LEFT JOIN tblDepartment d ON r.DeptId = d.""DepartmentId""
                LEFT JOIN tblDesignation dg ON r.DesgnId = dg.""DesignationId""
                WHERE r.CompanyId = @CompanyId AND r.IsActive = TRUE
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
                    DepartmentName = reader.IsDBNull(reader.GetOrdinal("DepartmentName")) ? "" : reader.GetString(reader.GetOrdinal("DepartmentName")),
                    DesignationName = reader.IsDBNull(reader.GetOrdinal("DesignationName")) ? "" : reader.GetString(reader.GetOrdinal("DesignationName"))
                });
            }
        }

        private void LoadScreenPermissions(int roleId)
        {
            ScreenPermissions.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"
                SELECT 
                    s.ScreenId,
                    s.ScreenName,
                    s.ScreenCode,
                    s.UrlPath,
                    COALESCE(rsa.CanView, FALSE) as CanView,
                    COALESCE(rsa.CanAdd, FALSE) as CanAdd,
                    COALESCE(rsa.CanEdit, FALSE) as CanEdit,
                    COALESCE(rsa.CanDelete, FALSE) as CanDelete
                FROM tblScreen s
                LEFT JOIN tblRoleScreenAccess rsa ON s.ScreenId = rsa.ScreenId AND rsa.RoleId = @RoleId
                WHERE s.IsActive = TRUE
                ORDER BY s.ScreenName";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@RoleId", roleId);

            using var reader = cmd.ExecuteReader();
            var allScreens = new List<ModelRoleScreenAccess>();

            while (reader.Read())
            {
                string screenName = reader.GetString(reader.GetOrdinal("ScreenName"));
                
                // Filter: Only include screens with "_"
                if (!screenName.Contains("_"))
                    continue;

                string[] parts = screenName.Split('_');
                string displayName = parts[0];
                string category = parts.Length > 1 ? parts[parts.Length - 1] : "Other";

                allScreens.Add(new ModelRoleScreenAccess
                {
                    RoleId = roleId,
                    ScreenId = reader.GetInt32(reader.GetOrdinal("ScreenId")),
                    ScreenName = screenName,
                    ScreenCode = reader.GetString(reader.GetOrdinal("ScreenCode")),
                    UrlPath = reader.GetString(reader.GetOrdinal("UrlPath")),
                    CanView = reader.GetBoolean(reader.GetOrdinal("CanView")),
                    CanAdd = reader.GetBoolean(reader.GetOrdinal("CanAdd")),
                    CanEdit = reader.GetBoolean(reader.GetOrdinal("CanEdit")),
                    CanDelete = reader.GetBoolean(reader.GetOrdinal("CanDelete")),
                    Category = category,
                    DisplayName = displayName
                });
            }

            // Sort by Category then DisplayName
            ScreenPermissions = allScreens.OrderBy(s => s.Category).ThenBy(s => s.DisplayName).ToList();
        }

        public IActionResult OnPost()
        {
            if (SelectedRoleId == 0 || ScreenPermissions == null)
            {
                TempData["Error"] = "Invalid data submitted";
                return RedirectToPage("/RoleScreenAccess");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var transaction = con.BeginTransaction();
            try
            {
                // Delete existing permissions for this role
                using (var deleteCmd = new NpgsqlCommand("DELETE FROM tblRoleScreenAccess WHERE RoleId = @RoleId", con, transaction))
                {
                    deleteCmd.Parameters.AddWithValue("@RoleId", SelectedRoleId);
                    deleteCmd.ExecuteNonQuery();
                }

                // Insert new permissions
                foreach (var screen in ScreenPermissions)
                {
                    // Only insert if at least one permission is granted
                    if (screen.CanView || screen.CanAdd || screen.CanEdit || screen.CanDelete)
                    {
                        string insertQuery = @"
                            INSERT INTO tblRoleScreenAccess (RoleId, ScreenId, CanView, CanAdd, CanEdit, CanDelete)
                            VALUES (@RoleId, @ScreenId, @CanView, @CanAdd, @CanEdit, @CanDelete)";

                        using var insertCmd = new NpgsqlCommand(insertQuery, con, transaction);
                        insertCmd.Parameters.AddWithValue("@RoleId", SelectedRoleId);
                        insertCmd.Parameters.AddWithValue("@ScreenId", screen.ScreenId);
                        insertCmd.Parameters.AddWithValue("@CanView", screen.CanView);
                        insertCmd.Parameters.AddWithValue("@CanAdd", screen.CanAdd);
                        insertCmd.Parameters.AddWithValue("@CanEdit", screen.CanEdit);
                        insertCmd.Parameters.AddWithValue("@CanDelete", screen.CanDelete);

                        insertCmd.ExecuteNonQuery();
                    }
                }

                transaction.Commit();
                TempData["Success"] = "Permissions saved successfully!";
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                TempData["Error"] = $"Error saving permissions: {ex.Message}";
            }

            return RedirectToPage("/RoleScreenAccess", new { handler = "LoadPermissions", roleId = SelectedRoleId });
        }
    }
}
