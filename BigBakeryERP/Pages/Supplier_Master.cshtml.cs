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
using Microsoft.AspNetCore.Http;
using System.IO;
using ClosedXML.Excel;
using System.Linq;

namespace BigBakeryERP.Pages
{
    [Authorize] // Ensure user is logged in
    public class SupplierMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public SupplierMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<Supplier> SupplierList { get; set; } = new();
        public List<ContactType> ContactTypeList { get; set; } = new();

        [BindProperty]
        public Supplier Form { get; set; } = new();

        [BindProperty]
        public IFormFile? ExcelUploadFile { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            return companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid id) ? id : Guid.Empty;
        }

        // ?? Page Load
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Supplier_Master"))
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
                Form.ContactTypeId = 2;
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
                             AND contacttypeid = 2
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

        // ?? Load Suppliers (SELECT Mode)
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
            cmd.Parameters.AddWithValue("@p_contacttypeid", NpgsqlDbType.Integer, 2); // Hardcoded Supplier ID
            cmd.Parameters.AddWithValue("@p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                int contactTypeId = reader.IsDBNull(reader.GetOrdinal("contacttypeid")) ? 0 : reader.GetInt32(reader.GetOrdinal("contacttypeid"));

                if (contactTypeId != 2) // Filter for Supplier only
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

        // ?? Insert or Update Supplier
        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.ContactId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Supplier_Master"))
                {
                    TempData["Success"] = "You do not have permission to edit suppliers."; // Using Success key for error message as per existing code style or should I use Error? Let's use Success for now to be visible, or maybe change to Error if supported.
                    return RedirectToPage();
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Supplier_Master"))
                {
                    TempData["Success"] = "You do not have permission to add suppliers.";
                    return RedirectToPage();
                }
            }

            // Force ContactTypeId to 2 (Supplier)
            Form.ContactTypeId = 2;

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

        // ?? Delete Supplier
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Supplier_Master"))
            {
                TempData["Success"] = "You do not have permission to delete suppliers.";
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

        // ?? Edit Supplier
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Supplier_Master"))
            {
                TempData["Success"] = "You do not have permission to edit suppliers.";
                return RedirectToPage("/Supplier_Master");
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
                    IsActive = reader["isactive"].ToString()
                };
            }

            LoadSuppliers();
            return Page();
        }

        public async Task<IActionResult> OnGetDownloadTemplateAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/Supplier_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            try
            {
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("Suppliers");

                // Headers
                worksheet.Cell(1, 1).Value = "Company Name";
                worksheet.Cell(1, 2).Value = "SecondaryContactName";
                worksheet.Cell(1, 3).Value = "Primary Mobile";
                worksheet.Cell(1, 4).Value = "Secondary Mobile";
                worksheet.Cell(1, 5).Value = "Email";
                worksheet.Cell(1, 6).Value = "Address";
                worksheet.Cell(1, 7).Value = "Area";
                worksheet.Cell(1, 8).Value = "City";
                worksheet.Cell(1, 9).Value = "Pincode";
                worksheet.Cell(1, 10).Value = "GST No";
                worksheet.Cell(1, 11).Value = "Payment Days";
                worksheet.Cell(1, 12).Value = "Province";
                worksheet.Cell(1, 13).Value = "Bank Name";
                worksheet.Cell(1, 14).Value = "Branch Name";
                worksheet.Cell(1, 15).Value = "IFSC Code";
                worksheet.Cell(1, 16).Value = "Account No";

                // Styling
                var headerRange = worksheet.Range("A1:P1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;

                // Add a sample row
                worksheet.Cell(2, 1).Value = "Abc Corporation";
                worksheet.Cell(2, 2).Value = "John Doe";
                worksheet.Cell(2, 3).Value = "9876543210";
                worksheet.Cell(2, 4).Value = "9876543211";
                worksheet.Cell(2, 5).Value = "info@abccorp.com";
                worksheet.Cell(2, 6).Value = "123 Main Street";
                worksheet.Cell(2, 7).Value = "Industrial Area";
                worksheet.Cell(2, 8).Value = "Madurai";
                worksheet.Cell(2, 9).Value = "625001";
                worksheet.Cell(2, 10).Value = "33AAAAA1111A1Z1";
                worksheet.Cell(2, 11).Value = 30;
                worksheet.Cell(2, 12).Value = "Intra State(CGST/SGST)";
                worksheet.Cell(2, 13).Value = "State Bank of India";
                worksheet.Cell(2, 14).Value = "Main Branch";
                worksheet.Cell(2, 15).Value = "SBIN0001234";
                worksheet.Cell(2, 16).Value = "123456789012";

                worksheet.Columns().AdjustToContents();

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                var content = stream.ToArray();

                return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "SupplierTemplate.xlsx");
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Error generating template: " + ex.Message;
                return RedirectToPage();
            }
        }

        public async Task<IActionResult> OnPostUploadExcelAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/Supplier_Master"))
            {
                TempData["Error"] = "Access Denied: You do not have permission to add suppliers.";
                return RedirectToPage();
            }

            if (ExcelUploadFile == null || ExcelUploadFile.Length == 0)
            {
                TempData["Error"] = "Please select a valid Excel file to upload.";
                return RedirectToPage();
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                TempData["Error"] = "Could not identify Company ID.";
                return RedirectToPage();
            }

            try
            {
                using var stream = ExcelUploadFile.OpenReadStream();
                using var workbook = new XLWorkbook(stream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    TempData["Error"] = "The uploaded Excel file is empty.";
                    return RedirectToPage();
                }

                // Check header columns
                string[] expectedHeaders = new[]
                {
                    "Company Name", "SecondaryContactName", "Primary Mobile", "Secondary Mobile", "Email",
                    "Address", "Area", "City", "Pincode", "GST No", "Payment Days", "Province",
                    "Bank Name", "Branch Name", "IFSC Code", "Account No"
                };

                for (int col = 1; col <= expectedHeaders.Length; col++)
                {
                    string headerVal = worksheet.Cell(1, col).Value.ToString().Trim();
                    if (!string.Equals(headerVal, expectedHeaders[col - 1], StringComparison.OrdinalIgnoreCase))
                    {
                        TempData["Error"] = $"Invalid template format. Column {col} must be '{expectedHeaders[col - 1]}'. Got '{headerVal}'.";
                        return RedirectToPage();
                    }
                }

                // Load existing supplier names to prevent duplicate database calls
                var existingSuppliers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    using (var cmd = new NpgsqlCommand(@"
                        SELECT companyname 
                        FROM tblcontactmaster 
                        WHERE ""CompanyId"" = @CompanyId 
                          AND contacttypeid = 2 
                          AND companyname IS NOT NULL 
                          AND companyname <> '';", con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                var name = reader.GetString(0).Trim();
                                if (!string.IsNullOrEmpty(name))
                                {
                                    existingSuppliers.Add(name);
                                }
                            }
                        }
                    }
                }

                var sheetSuppliers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                int successCount = 0;
                var errors = new List<string>();
                int lastRow = worksheet.LastRowUsed().RowNumber();

                for (int r = 2; r <= lastRow; r++)
                {
                    var row = worksheet.Row(r);
                    string compName = row.Cell(1).Value.ToString().Trim();
                    string secContact = row.Cell(2).Value.ToString().Trim();
                    string primaryMob = row.Cell(3).Value.ToString().Trim();
                    string secMob = row.Cell(4).Value.ToString().Trim();
                    string email = row.Cell(5).Value.ToString().Trim();
                    string address = row.Cell(6).Value.ToString().Trim();
                    string area = row.Cell(7).Value.ToString().Trim();
                    string city = row.Cell(8).Value.ToString().Trim();
                    string pincode = row.Cell(9).Value.ToString().Trim();
                    string gstNo = row.Cell(10).Value.ToString().Trim();
                    string payDaysStr = row.Cell(11).Value.ToString().Trim();
                    string province = row.Cell(12).Value.ToString().Trim();
                    string bankName = row.Cell(13).Value.ToString().Trim();
                    string branchName = row.Cell(14).Value.ToString().Trim();
                    string ifscCode = row.Cell(15).Value.ToString().Trim();
                    string accountNo = row.Cell(16).Value.ToString().Trim();

                    // If row is entirely blank, skip it
                    if (string.IsNullOrEmpty(compName) && string.IsNullOrEmpty(secContact) && string.IsNullOrEmpty(primaryMob))
                    {
                        continue;
                    }

                    // Validation
                    if (string.IsNullOrEmpty(compName))
                    {
                        errors.Add($"Row {r}: Company Name is required.");
                        continue;
                    }

                    // Duplicate check (Supplier/Company Name)
                    if (existingSuppliers.Contains(compName))
                    {
                        errors.Add($"Row {r}: Supplier Name '{compName}' already exists.");
                        continue;
                    }
                    if (sheetSuppliers.Contains(compName))
                    {
                        errors.Add($"Row {r}: Supplier Name '{compName}' is duplicated in the uploaded sheet.");
                        continue;
                    }
                    sheetSuppliers.Add(compName);

                    int paymentDays = 0;
                    if (!string.IsNullOrEmpty(payDaysStr) && !int.TryParse(payDaysStr, out paymentDays))
                    {
                        errors.Add($"Row {r}: Invalid Payment Days '{payDaysStr}'.");
                        continue;
                    }
                    // Default province if empty/invalid
                    if (string.IsNullOrEmpty(province) || 
                        (!province.StartsWith("Intra", StringComparison.OrdinalIgnoreCase) && 
                         !province.StartsWith("Inter", StringComparison.OrdinalIgnoreCase)))
                    {
                        province = "Intra State(CGST/SGST)";
                    }

                    // Insert using stored procedure
                    try
                    {
                        using var con = new NpgsqlConnection(_conn);
                        await con.OpenAsync();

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

                        cmd.Parameters.AddWithValue("@p_mode", "INSERT");
                        cmd.Parameters.AddWithValue("@p_contactid", 0);
                        cmd.Parameters.AddWithValue("@p_customername", DBNull.Value);
                        cmd.Parameters.AddWithValue("@p_companyname", compName);
                        cmd.Parameters.AddWithValue("@p_mobileno", string.IsNullOrEmpty(primaryMob) ? DBNull.Value : primaryMob);
                        cmd.Parameters.AddWithValue("@p_email", string.IsNullOrEmpty(email) ? DBNull.Value : email);
                        cmd.Parameters.AddWithValue("@p_city", string.IsNullOrEmpty(city) ? DBNull.Value : city);
                        cmd.Parameters.AddWithValue("@p_address", string.IsNullOrEmpty(address) ? DBNull.Value : address);
                        cmd.Parameters.AddWithValue("@p_area", string.IsNullOrEmpty(area) ? DBNull.Value : area);
                        cmd.Parameters.AddWithValue("@p_pincode", string.IsNullOrEmpty(pincode) ? DBNull.Value : pincode);
                        cmd.Parameters.AddWithValue("@p_gstno", string.IsNullOrEmpty(gstNo) ? DBNull.Value : gstNo);
                        cmd.Parameters.AddWithValue("@p_alternativeno", DBNull.Value);
                        cmd.Parameters.AddWithValue("@p_seccontactname", string.IsNullOrEmpty(secContact) ? DBNull.Value : secContact);
                        cmd.Parameters.AddWithValue("@p_secmobileno", string.IsNullOrEmpty(secMob) ? DBNull.Value : secMob);
                        cmd.Parameters.AddWithValue("@p_bankname", string.IsNullOrEmpty(bankName) ? DBNull.Value : bankName);
                        cmd.Parameters.AddWithValue("@p_branchname", string.IsNullOrEmpty(branchName) ? DBNull.Value : branchName);
                        cmd.Parameters.AddWithValue("@p_ifsccode", string.IsNullOrEmpty(ifscCode) ? DBNull.Value : ifscCode);
                        cmd.Parameters.AddWithValue("@p_accountno", string.IsNullOrEmpty(accountNo) ? DBNull.Value : accountNo);
                        cmd.Parameters.AddWithValue("@p_paymentdays", paymentDays);
                        cmd.Parameters.AddWithValue("@p_province", province);
                        cmd.Parameters.AddWithValue("@p_designation", DBNull.Value);
                        cmd.Parameters.AddWithValue("@p_isactive", "Y");
                        cmd.Parameters.AddWithValue("@p_contacttypeid", 2);
                        cmd.Parameters.AddWithValue("@p_companyid", NpgsqlDbType.Uuid, companyId);

                        await cmd.ExecuteNonQueryAsync();
                        successCount++;
                        existingSuppliers.Add(compName);
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"Row {r}: Database error: {ex.Message}");
                    }
                }

                if (errors.Count > 0)
                {
                    TempData["Success"] = $"Successfully uploaded {successCount} suppliers.";
                    var displayErrors = errors.Take(10).ToList();
                    if (errors.Count > 10)
                    {
                        displayErrors.Add($"... and {errors.Count - 10} more errors. Please check the Excel sheet data.");
                    }
                    TempData["Error"] = "Some rows failed to upload:<br/>" + string.Join("<br/>", displayErrors);
                }
                else
                {
                    TempData["Success"] = $"Successfully uploaded all {successCount} suppliers from Excel sheet.";
                }
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Error parsing Excel file: " + ex.Message;
            }

            return RedirectToPage();
        }
    }
}
