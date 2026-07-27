using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;

namespace BigBakeryERP.Pages.Api
{
    [IgnoreAntiforgeryToken]
    public class VendorAuthModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorAuthModel> _logger;

        public VendorAuthModel(
            IConfiguration configuration,
            ILogger<VendorAuthModel> logger)
        {
            _conn = configuration.GetConnectionString("MainDb")
                ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
        }

        /// <summary>
        /// POST: Vendor login
        /// </summary>
        public async Task<IActionResult> OnPostLoginAsync([FromBody] LoginRequest request)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
                {
                    return new JsonResult(new LoginResponse
                    {
                        Success = false,
                        Message = "Username and password are required"
                    });
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Query vendor from tblcontactmaster
                // Vendors have contacttypeid = 3
                const string sql = @"
                    SELECT 
                        contactid,
                        companyname,
                        customername,
                        mobileno,
                        email,
                        ""CompanyId"",
                        password,
                        username
                    FROM tblcontactmaster
                    WHERE contacttypeid = 3
                      AND isactive = 'Y'
                      AND (LOWER(mobileno) = LOWER(@Username) 
                           OR LOWER(email) = LOWER(@Username)
                           OR LOWER(username) = LOWER(@Username))";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Username", request.Username.Trim());

                await using var reader = await cmd.ExecuteReaderAsync();
                
                if (await reader.ReadAsync())
                {
                    var storedPassword = reader.IsDBNull(reader.GetOrdinal("password")) 
                        ? null 
                        : reader.GetString(reader.GetOrdinal("password"));

                    // Verify password
                    // For now, using simple comparison. In production, use hashed passwords
                    if (storedPassword == request.Password || string.IsNullOrEmpty(storedPassword))
                    {
                        var vendorId = reader.GetInt32(reader.GetOrdinal("contactid"));
                        var companyName = reader.IsDBNull(reader.GetOrdinal("companyname")) 
                            ? "" 
                            : reader.GetString(reader.GetOrdinal("companyname"));
                        var customerName = reader.IsDBNull(reader.GetOrdinal("customername")) 
                            ? "" 
                            : reader.GetString(reader.GetOrdinal("customername"));
                        var mobile = reader.IsDBNull(reader.GetOrdinal("mobileno")) 
                            ? "" 
                            : reader.GetString(reader.GetOrdinal("mobileno"));
                        var email = reader.IsDBNull(reader.GetOrdinal("email")) 
                            ? "" 
                            : reader.GetString(reader.GetOrdinal("email"));
                        var companyId = reader.GetGuid(reader.GetOrdinal("CompanyId"));

                        var vendorName = !string.IsNullOrEmpty(companyName) ? companyName : customerName;

                        return new JsonResult(new LoginResponse
                        {
                            Success = true,
                            Message = "Login successful",
                            VendorId = vendorId,
                            VendorName = vendorName,
                            Mobile = mobile,
                            Email = email,
                            CompanyId = companyId
                        });
                    }
                    else
                    {
                        return new JsonResult(new LoginResponse
                        {
                            Success = false,
                            Message = "Invalid password"
                        });
                    }
                }
                else
                {
                    return new JsonResult(new LoginResponse
                    {
                        Success = false,
                        Message = "Vendor not found"
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during vendor login");
                return new JsonResult(new LoginResponse
                {
                    Success = false,
                    Message = $"Login failed: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// POST: Register new vendor (optional)
        /// </summary>
        public async Task<IActionResult> OnPostRegisterAsync([FromBody] RegisterRequest request)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.CompanyName) || 
                    string.IsNullOrWhiteSpace(request.Mobile) ||
                    string.IsNullOrWhiteSpace(request.Password))
                {
                    return new JsonResult(new { success = false, message = "Company name, mobile, and password are required" });
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Check if vendor already exists
                const string checkSql = @"
                    SELECT COUNT(*) 
                    FROM tblcontactmaster 
                    WHERE mobileno = @Mobile AND contacttypeid = 3";

                await using (var checkCmd = new NpgsqlCommand(checkSql, con))
                {
                    checkCmd.Parameters.AddWithValue("@Mobile", request.Mobile);
                    var count = Convert.ToInt32(await checkCmd.ExecuteScalarAsync());
                    
                    if (count > 0)
                    {
                        return new JsonResult(new { success = false, message = "Mobile number already registered" });
                    }
                }

                // Insert new vendor
                const string insertSql = @"
                    INSERT INTO tblcontactmaster (
                        companyname, customername, mobileno, email, address,
                        contacttypeid, isactive, password, ""CompanyId""
                    )
                    VALUES (
                        @CompanyName, @CustomerName, @Mobile, @Email, @Address,
                        3, 'Y', @Password, @CompanyId
                    )
                    RETURNING contactid";

                await using var insertCmd = new NpgsqlCommand(insertSql, con);
                insertCmd.Parameters.AddWithValue("@CompanyName", request.CompanyName);
                insertCmd.Parameters.AddWithValue("@CustomerName", request.CustomerName ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("@Mobile", request.Mobile);
                insertCmd.Parameters.AddWithValue("@Email", request.Email ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("@Address", request.Address ?? (object)DBNull.Value);
                insertCmd.Parameters.AddWithValue("@Password", request.Password); // In production, hash this!
                insertCmd.Parameters.AddWithValue("@CompanyId", request.CompanyId);

                var vendorId = Convert.ToInt32(await insertCmd.ExecuteScalarAsync());

                return new JsonResult(new { 
                    success = true, 
                    message = "Registration successful",
                    vendorId = vendorId
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during vendor registration");
                return new JsonResult(new { success = false, message = $"Registration failed: {ex.Message}" });
            }
        }

        // DTOs
        public class LoginRequest
        {
            public string Username { get; set; } = string.Empty; // Mobile or Email
            public string Password { get; set; } = string.Empty;
        }

        public class LoginResponse
        {
            public bool Success { get; set; }
            public string Message { get; set; } = string.Empty;
            public int VendorId { get; set; }
            public string VendorName { get; set; } = string.Empty;
            public string Mobile { get; set; } = string.Empty;
            public string Email { get; set; } = string.Empty;
            public Guid CompanyId { get; set; }
        }

        public class RegisterRequest
        {
            public string CompanyName { get; set; } = string.Empty;
            public string? CustomerName { get; set; }
            public string Mobile { get; set; } = string.Empty;
            public string? Email { get; set; }
            public string? Address { get; set; }
            public string Password { get; set; } = string.Empty;
            public Guid CompanyId { get; set; }
        }
    }
}
