using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using BigBakeryERP.Services; // Added namespace
using BigBakeryERP.Api.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace
using System.Threading.Tasks; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize] // Ensure user is logged in
    public class VendorMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public VendorMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<Supplier> SupplierList { get; set; } = new();
        public List<ContactType> ContactTypeList { get; set; } = new();

        [BindProperty]
        public Supplier Form { get; set; } = new();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            return companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid id) ? id : Guid.Empty;
        }

        // ?? Page Load
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Vendor_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadSuppliers();
            LoadContactTypes();
            
            if (ContactTypeList.Any())
            {
                Form.ContactTypeId = 3;
            }

            return Page();
        }

        private void LoadContactTypes()
        {
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT contacttypeid, contacttype
                             FROM tblcontacttype
                             WHERE ""CompanyId"" = @CompanyId
                             AND contacttypeid = 3
                             ORDER BY contacttype;";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                ContactTypeList.Add(new ContactType
                {
                    ContactTypeId = rdr.GetInt32(0),
                    ContactTypeName = rdr.GetString(1)
                });
            }
        }

        // ?? Load Vendors (SELECT Mode)
        private void LoadSuppliers()
        {
            SupplierList.Clear();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand(@"
                SELECT * FROM sp_manage_supplier(
                    @p_mode::text,
                    @p_contactid::int,
                    @p_customername::text,
                    @p_companyname::text,
                    @p_mobileno::text,
                    @p_email::text,
                    @p_city::text,
                    @p_address::text,
                    @p_area::text,
                    @p_pincode::text,
                    @p_gstno::text,
                    @p_alternativeno::text,
                    @p_seccontactname::text,
                    @p_secmobileno::text,
                    @p_bankname::text,
                    @p_branchname::text,
                    @p_ifsccode::text,
                    @p_accountno::text,
                    @p_paymentdays::int,
                    @p_province::text,
                    @p_designation::text,
                    @p_isactive::text,
                    @p_contacttypeid::int,
                    @p_companyid::uuid
                )", con);

            cmd.Parameters.AddWithValue("@p_mode", "SELECT");
            cmd.Parameters.AddWithValue("@p_contactid", NpgsqlDbType.Integer, 0);
            cmd.Parameters.AddWithValue("@p_customername", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_companyname", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_mobileno", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_email", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_city", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_address", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_area", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_pincode", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_gstno", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_alternativeno", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_seccontactname", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_secmobileno", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_bankname", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_branchname", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_ifsccode", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_accountno", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_paymentdays", NpgsqlDbType.Integer, 0);
            cmd.Parameters.AddWithValue("@p_province", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_designation", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_isactive", DBNull.Value);
            cmd.Parameters.AddWithValue("@p_contacttypeid", NpgsqlDbType.Integer, 3); // Hardcoded Vendor ID
            cmd.Parameters.AddWithValue("@p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                int contactTypeId = reader.IsDBNull(reader.GetOrdinal("contacttypeid")) ? 0 : reader.GetInt32(reader.GetOrdinal("contacttypeid"));

                if (contactTypeId != 3) // Filter for Vendor only
                {
                    continue;
                }

                SupplierList.Add(new Supplier
                {
                    ContactId = reader.GetInt32(reader.GetOrdinal("contactid")),
                    CustomerName = reader["customername"]?.ToString(),
                    CompanyName = reader["companyname"]?.ToString(),
                    PrimaryMobile = reader["mobileno"]?.ToString(),
                    Email = reader["email"]?.ToString(),
                    City = reader["city"]?.ToString(),
                    GstNo = reader["gstno"]?.ToString(),
                    SecondaryContactName = reader["seccontactname"]?.ToString(),
                    PaymentDays = reader.IsDBNull(reader.GetOrdinal("paymentdays")) ? 0 : reader.GetInt32(reader.GetOrdinal("paymentdays")),
                    ContactTypeId = contactTypeId,
                    IsActive = reader["isactive"]?.ToString()
                });
            }
        }

        // ?? Insert or Update Vendor
        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.ContactId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Vendor_Master"))
                {
                    TempData["Success"] = "You do not have permission to edit vendors."; // Using Success key for error message as per existing code style or should I use Error? Let's use Success for now to be visible, or maybe change to Error if supported.
                    return RedirectToPage();
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Vendor_Master"))
                {
                    TempData["Success"] = "You do not have permission to add vendors.";
                    return RedirectToPage();
                }
            }

            // Force ContactTypeId to 3 (Vendor)
            Form.ContactTypeId = 3;

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string mode = Form.ContactId > 0 ? "UPDATE" : "INSERT";

            using var cmd = new NpgsqlCommand(@"
                SELECT sp_manage_supplier(
                    @p_mode::text,
                    @p_contactid::int,
                    @p_customername::text,
                    @p_companyname::text,
                    @p_mobileno::text,
                    @p_email::text,
                    @p_city::text,
                    @p_address::text,
                    @p_area::text,
                    @p_pincode::text,
                    @p_gstno::text,
                    @p_alternativeno::text,
                    @p_seccontactname::text,
                    @p_secmobileno::text,
                    @p_bankname::text,
                    @p_branchname::text,
                    @p_ifsccode::text,
                    @p_accountno::text,
                    @p_paymentdays::int,
                    @p_province::text,
                    @p_designation::text,
                    @p_isactive::text,
                    @p_contacttypeid::int,
                    @p_companyid::uuid
                )", con);

            // same AddWithValue list as LoadSuppliers but filled from Form
            cmd.Parameters.AddWithValue("@p_mode", mode);
            cmd.Parameters.AddWithValue("@p_contactid", NpgsqlDbType.Integer, Form.ContactId);
            cmd.Parameters.AddWithValue("@p_customername", (object?)Form.CustomerName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_companyname", (object?)Form.CompanyName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_mobileno", (object?)Form.PrimaryMobile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_email", (object?)Form.Email ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_city", (object?)Form.City ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_address", (object?)Form.Address ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_area", (object?)Form.Area ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_pincode", (object?)Form.Pincode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_gstno", (object?)Form.GstNo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_alternativeno", (object?)Form.AlternativeNo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_seccontactname", (object?)Form.SecondaryContactName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_secmobileno", (object?)Form.SecondaryMobile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_bankname", (object?)Form.BankName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_branchname", (object?)Form.BranchName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_ifsccode", (object?)Form.IfscCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_accountno", (object?)Form.AccountNo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_paymentdays", NpgsqlDbType.Integer, Form.PaymentDays);
            cmd.Parameters.AddWithValue("@p_province", (object?)Form.Province ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_designation", (object?)Form.Designation ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_isactive", (object?)Form.IsActive ?? "Y");
            cmd.Parameters.AddWithValue("@p_contacttypeid", NpgsqlDbType.Integer, Form.ContactTypeId);
            cmd.Parameters.AddWithValue("@p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            cmd.ExecuteNonQuery();

            return RedirectToPage();
        }

        // ?? Delete Vendor
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Vendor_Master"))
            {
                TempData["Success"] = "You do not have permission to delete vendors.";
                return RedirectToPage();
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand(@"
                SELECT sp_manage_supplier(
                    @p_mode::text,
                    @p_contactid::int,
                    NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
                    NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
                    NULL, NULL, NULL, NULL,
                    NULL::int,
                    @p_companyid::uuid
                )", con);

            cmd.Parameters.AddWithValue("@p_mode", "DELETE");
            cmd.Parameters.AddWithValue("@p_contactid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("@p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            cmd.ExecuteNonQuery();
            return RedirectToPage();
        }

        // ?? Edit Vendor
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Vendor_Master"))
            {
                TempData["Success"] = "You do not have permission to edit vendors.";
                return RedirectToPage("/Vendor_Master");
            }

            LoadContactTypes();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand(@"
                SELECT * FROM tblcontactmaster
                WHERE contactid = @contactid AND ""CompanyId"" = @CompanyId;", con);

            cmd.Parameters.AddWithValue("@contactid", id);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                Form = new Supplier
                {
                    ContactId = reader.GetInt32(reader.GetOrdinal("contactid")),
                    CustomerName = reader["customername"].ToString(),
                    CompanyName = reader["companyname"].ToString(),
                    PrimaryMobile = reader["mobileno"].ToString(),
                    Email = reader["email"].ToString(),
                    City = reader["city"].ToString(),
                    Address = reader["address"].ToString(),
                    Area = reader["area"].ToString(),
                    Pincode = reader["pincode"].ToString(),
                    GstNo = reader["gstno"].ToString(),
                    AlternativeNo = reader["alternativeno"].ToString(),
                    SecondaryContactName = reader["seccontactname"].ToString(),
                    SecondaryMobile = reader["secmobileno"].ToString(),
                    BankName = reader["bankname"].ToString(),
                    BranchName = reader["branchname"].ToString(),
                    IfscCode = reader["ifsccode"].ToString(),
                    AccountNo = reader["accountno"].ToString(),
                    Province = reader["province"].ToString(),
                    PaymentDays = reader.IsDBNull(reader.GetOrdinal("paymentdays")) ? 0 : reader.GetInt32(reader.GetOrdinal("paymentdays")),
                    ContactTypeId = reader.IsDBNull(reader.GetOrdinal("contacttypeid")) ? 0 : reader.GetInt32(reader.GetOrdinal("contacttypeid")),
                    Designation = reader["designation"].ToString(),
                    IsActive = reader["isactive"].ToString(),
                    Username = reader["username"]?.ToString(),
                    Password = reader["password"]?.ToString()
                };
            }

            LoadSuppliers();
            return Page();
        }
    }
}
