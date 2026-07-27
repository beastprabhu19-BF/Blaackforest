using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class RoleMasterModel : PageModel
    {
        private readonly string _conn;

        public RoleMasterModel(IConfiguration configuration)
        {
            _conn = configuration.GetConnectionString("MainDb")!;
        }

        [BindProperty]
        public ModelRole Form { get; set; } = new ModelRole();

        public List<ModelRole> RoleList { get; set; } = new List<ModelRole>();
        public List<ModelDepartment> DepartmentList { get; set; } = new List<ModelDepartment>();
        public List<DesignationMaster> DesignationList { get; set; } = new List<DesignationMaster>();

        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out Guid companyid))
                return companyid;
            return Guid.Empty;
        }

        public IActionResult OnGet()
        {
            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadRoles();
            LoadDepartments();
            LoadDesignations();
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

        private void LoadDepartments()
        {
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
                    DepartmentName = reader["DepartmentName"].ToString()!,
                    IsActive = Convert.ToBoolean(reader["IsActive"]),
                    CompanyId = Guid.Parse(reader["CompanyId"].ToString()!)
                });
            }
        }

        private void LoadDesignations()
        {
            DesignationList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT * FROM sp_manage_designations(
                         @p_mode, 
                         @p_designationid, 
                         @p_designation, 
                         @p_isactive, 
                         @p_companyid)";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@p_mode", "SELECT");
            cmd.Parameters.AddWithValue("@p_designationid", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_designation", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_isactive", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                DesignationList.Add(new DesignationMaster
                {
                    DesignationId = rdr.GetInt32(rdr.GetOrdinal("DesignationId")),
                    Designation = rdr.GetString(rdr.GetOrdinal("Designation")),
                    IsActive = rdr.GetString(rdr.GetOrdinal("IsActive")),
                    CompanyId = rdr.GetGuid(rdr.GetOrdinal("CompanyId"))
                });
            }
        }

        public IActionResult OnPost()
        {
            if (string.IsNullOrWhiteSpace(Form.RoleName) || Form.DeptId == 0 || Form.DesgnId == 0)
            {
                ModelState.AddModelError("", "Please fill all required fields");
                LoadRoles();
                LoadDepartments();
                LoadDesignations();
                return Page();
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query;
            if (Form.RoleId > 0)
            {
                // Update
                query = @"UPDATE tblRole 
                         SET RoleName = @RoleName, DeptId = @DeptId, DesgnId = @DesgnId, IsActive = @IsActive
                         WHERE RoleId = @RoleId AND CompanyId = @CompanyId";
            }
            else
            {
                // Insert
                query = @"INSERT INTO tblRole (RoleName, DeptId, DesgnId, IsActive, CompanyId)
                         VALUES (@RoleName, @DeptId, @DesgnId, @IsActive, @CompanyId)";
            }

            using var cmd = new NpgsqlCommand(query, con);
            if (Form.RoleId > 0)
                cmd.Parameters.AddWithValue("@RoleId", Form.RoleId);
            
            cmd.Parameters.AddWithValue("@RoleName", Form.RoleName);
            cmd.Parameters.AddWithValue("@DeptId", Form.DeptId);
            cmd.Parameters.AddWithValue("@DesgnId", Form.DesgnId);
            cmd.Parameters.AddWithValue("@IsActive", Form.IsActive);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

            cmd.ExecuteNonQuery();

            return RedirectToPage("/RoleMaster");
        }

        public IActionResult OnGetEdit(int id)
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT * FROM tblRole WHERE RoleId = @RoleId AND CompanyId = @CompanyId";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@RoleId", id);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                Form = new ModelRole
                {
                    RoleId = reader.GetInt32(reader.GetOrdinal("RoleId")),
                    RoleName = reader.GetString(reader.GetOrdinal("RoleName")),
                    DeptId = reader.GetInt32(reader.GetOrdinal("DeptId")),
                    DesgnId = reader.GetInt32(reader.GetOrdinal("DesgnId")),
                    IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive")),
                    CompanyId = reader.GetGuid(reader.GetOrdinal("CompanyId"))
                };
            }

            LoadRoles();
            LoadDepartments();
            LoadDesignations();
            return Page();
        }

        public IActionResult OnPostDelete(int id)
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = "DELETE FROM tblRole WHERE RoleId = @RoleId AND CompanyId = @CompanyId";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@RoleId", id);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

            cmd.ExecuteNonQuery();

            return RedirectToPage("/RoleMaster");
        }
      
    }
}
