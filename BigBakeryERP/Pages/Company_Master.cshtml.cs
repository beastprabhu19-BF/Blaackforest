using BigBakeryERP.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using BCrypt.Net;
using System;
using System.IO;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [AllowAnonymous]
    public class SubcompanymasterModel : PageModel
    {
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<SubcompanymasterModel> _logger;
        private readonly string _conn;

        [BindProperty(SupportsGet = true)]
        public int? RegId { get; set; }

        // ✅ Single constructor
        public SubcompanymasterModel(IConfiguration configuration, IWebHostEnvironment environment, ILogger<SubcompanymasterModel> logger)
        {
            _configuration = configuration;
            _environment = environment;
            _logger = logger;

            _conn = _configuration.GetConnectionString("MainDb"); // Use MainDb here
            if (string.IsNullOrEmpty(_conn))
                throw new Exception("Connection string 'MainDb' is null or empty. Check appsettings.json!");
        }

        [BindProperty]
        public SubCompany Form { get; set; } = new SubCompany();

        [BindProperty]
        public IFormFile LogoFile { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }

            return Guid.Empty;
        }

        public List<SubCompany> CompanyList { get; set; } = new List<SubCompany>();

        public async Task<IActionResult> OnGetAsync(int? regId, string expiryDate)
        {
            var isSuperAdminStr = User.FindFirst("IsSuperAdmin")?.Value;
            bool isSuperAdmin = string.Equals(isSuperAdminStr, "true", StringComparison.OrdinalIgnoreCase);

            // Allow access if regId is provided (public registration link)
            // Otherwise, require SuperAdmin
            if (!regId.HasValue && !isSuperAdmin)
            {
                if (User.Identity?.IsAuthenticated == true)
                {
                    if (User.IsInRole("User")) return RedirectToPage("/Billing_Sales");
                    return RedirectToPage("/Dashboard");
                }
                return RedirectToPage("/CompanyLogin");
            }

            if (regId.HasValue)
            {
                // Public Registration Flow via regId
                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    await con.OpenAsync();

                    string query = "SELECT company_name, email, mobile_no, city, plan, subscription_period FROM tblregistration WHERE id = @id";
                    using var cmd = new NpgsqlCommand(query, con);
                    cmd.Parameters.AddWithValue("id", regId.Value);

                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Form = new SubCompany
                        {
                            CompanyName = reader.IsDBNull(0) ? "" : reader.GetString(0),
                            Email = reader.IsDBNull(1) ? "" : reader.GetString(1),
                            MobileNo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                            City = reader.IsDBNull(3) ? "" : reader.GetString(3),
                            Plan = reader.IsDBNull(4) ? "" : reader.GetString(4)
                        };

                        // Calculate ExpiryDate based on stored period
                        string period = reader.IsDBNull(5) ? "Monthly" : reader.GetString(5);
                        DateTime expDate = DateTime.Now;
                        if (period.ToLower() == "yearly")
                            expDate = expDate.AddYears(1);
                        else
                            expDate = expDate.AddMonths(1);

                        Form.ExpiryDate = expDate;
                        Form.IsActive = false;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error fetching registration details for regId {RegId}", regId);
                }
            }

            if (isSuperAdmin)
            {
                LoadCompanyList();
            }

            return Page();
        }

        private void LoadCompanyList()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                string query = @"SELECT c.""CompanyId"", c.""CompanyName"", c.""MobileNo"", c.""City"", c.""Email"", c.""Address"",
                                 c.""CustomerCareNo"", c.""GstinNo"", c.""Website"", c.""SocialMedia"", c.""Area"", c.""Pincode"", c.""AboutUs"", c.""LogoPath"",
                                 c.""IsTrial"", c.""TrialEndDate"", c.""IsSuperAdmin"", c.""IsActive"", c.""Plan"", c.""ExpiryDate"", u.""UserName""
                                 FROM tblsubcompany c
                                 LEFT JOIN (
                                    SELECT DISTINCT ON (""CompanyId"") ""CompanyId"", ""UserName""
                                    FROM ""Users""
                                    WHERE ""Role"" = 'Admin'
                                    ORDER BY ""CompanyId"", ""CreatedAt""
                                 ) u ON c.""CompanyId"" = u.""CompanyId""
                                 ORDER BY c.""CompanyName"" ASC";

                using var cmd = new NpgsqlCommand(query, con);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    DateTime? expiryDate = reader["ExpiryDate"] != DBNull.Value ? (DateTime)reader["ExpiryDate"] : (DateTime?)null;
                    bool isActive = reader["IsActive"] != DBNull.Value && (bool)reader["IsActive"];

                    // Auto-sync: If license expired, treat as inactive
                    if (isActive && expiryDate.HasValue && DateTime.Now.Date > expiryDate.Value.Date)
                    {
                        isActive = false;
                        // Optional: Update DB to reflect this change permanently
                        TryDeactivateExpiredCompany((Guid)reader["CompanyId"]);
                    }

                    CompanyList.Add(new SubCompany
                    {
                        TenantId = reader["CompanyId"] != DBNull.Value ? (Guid)reader["CompanyId"] : Guid.Empty,
                        CompanyName = reader["CompanyName"].ToString(),
                        MobileNo = reader["MobileNo"].ToString(),
                        City = reader["City"].ToString(),
                        Email = reader["Email"].ToString(),
                        Address = reader["Address"].ToString(),
                        
                        CustomerCareNo = reader["CustomerCareNo"] != DBNull.Value ? reader["CustomerCareNo"].ToString() : null,
                        GstinNo = reader["GstinNo"] != DBNull.Value ? reader["GstinNo"].ToString() : null,
                        Website = reader["Website"] != DBNull.Value ? reader["Website"].ToString() : null,
                        SocialMedia = reader["SocialMedia"] != DBNull.Value ? reader["SocialMedia"].ToString() : null,
                        Area = reader["Area"] != DBNull.Value ? reader["Area"].ToString() : null,
                        Pincode = reader["Pincode"] != DBNull.Value ? reader["Pincode"].ToString() : null,
                        AboutUs = reader["AboutUs"] != DBNull.Value ? reader["AboutUs"].ToString() : null,
                        LogoPath = reader["LogoPath"] != DBNull.Value ? reader["LogoPath"].ToString() : null,

                        IsTrial = reader["IsTrial"] != DBNull.Value && (bool)reader["IsTrial"],
                        TrialEndDate = reader["TrialEndDate"] != DBNull.Value ? (DateTime)reader["TrialEndDate"] : (DateTime?)null,
                        IsSuperAdmin = reader["IsSuperAdmin"] != DBNull.Value && (bool)reader["IsSuperAdmin"],
                        IsActive = isActive,
                        Plan = reader["Plan"] != DBNull.Value ? reader["Plan"].ToString() : "",
                        ExpiryDate = expiryDate,
                        UserName = reader["UserName"] != DBNull.Value ? reader["UserName"].ToString() : ""
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading company list");
            }
        }

        private void TryDeactivateExpiredCompany(Guid companyId)
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                string sql = "UPDATE tblsubcompany SET \"IsActive\" = false WHERE \"CompanyId\" = @CompanyId";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("CompanyId", companyId);
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to auto-deactivate expired company {CompanyId}", companyId);
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var isSuperAdminStr = User.FindFirst("IsSuperAdmin")?.Value;
            bool isSuperAdmin = string.Equals(isSuperAdminStr, "true", StringComparison.OrdinalIgnoreCase);

            // Allow OnPost if RegId is present (public registration)
            // Otherwise, require SuperAdmin
            if (!RegId.HasValue && !isSuperAdmin)
            {
                return RedirectToPage("/CompanyLogin");
            }

            // Validation: Password required for new, optional for edit but must match confirm
            if (Form.TenantId == Guid.Empty)
            {
                if (string.IsNullOrEmpty(Form.Password) || Form.Password != Form.ConfirmPassword)
                {
                    TempData["Error"] = "Passwords do not match or are required for new companies.";
                    LoadCompanyList();
                    return Page();
                }
            }
            else if (!string.IsNullOrEmpty(Form.Password) && Form.Password != Form.ConfirmPassword)
            {
                TempData["Error"] = "Passwords do not match.";
                LoadCompanyList();
                return Page();
            }

            try
            {
                // --- Handle file upload ---
                if (LogoFile != null)
                {
                    var uploadsFolder = Path.Combine(_environment.WebRootPath, "uploads");
                    Directory.CreateDirectory(uploadsFolder);

                    var uniqueFileName = Guid.NewGuid() + Path.GetExtension(LogoFile.FileName);
                    var filePath = Path.Combine(uploadsFolder, uniqueFileName);

                    await using var fileStream = new FileStream(filePath, FileMode.Create);
                    await LogoFile.CopyToAsync(fileStream);

                    Form.LogoPath = "/uploads/" + uniqueFileName;
                }

                // --- Calculate Trial Date for New Records or if explicitly set ---
                if (Form.IsTrial && Form.TrialEndDate == null)
                {
                    Form.TrialEndDate = DateTime.Now.AddDays(7); // 7 Day Trial
                }

                // --- Direct SQL Transaction (No Procedure) ---
                await using var con = new NpgsqlConnection(_configuration.GetConnectionString("MainDb"));
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                    if (Form.TenantId == Guid.Empty) // INSERT MODE
                    {
                        // 1. Insert into tblsubcompany
                        var newCompanyId = Guid.NewGuid(); // Generate ID in code
                        var subCompanySql = @"
                            INSERT INTO public.tblsubcompany (
                                ""CompanyId"", ""CompanyName"", ""Email"", ""MobileNo"", ""GstinNo"", ""Address"", ""City"", ""Pincode"", ""Website"", ""SocialMedia"", ""Area"", ""AboutUs"", ""IsTrial"", ""TrialEndDate"", ""LogoPath"", ""IsSuperAdmin"", ""IsActive"", ""Plan"", ""ExpiryDate""
                            ) VALUES (
                                @CompanyId, @CompanyName, @Email, @MobileNo, @GstinNo, @Address, @City, @Pincode, @Website, @SocialMedia, @Area, @AboutUs, @IsTrial, @TrialEndDate, @LogoPath, @IsSuperAdmin, @IsActive, @Plan, @ExpiryDate
                            )";

                        await using (var cmd = new NpgsqlCommand(subCompanySql, con, transaction))
                        {
                            cmd.Parameters.AddWithValue("CompanyId", newCompanyId);
                            cmd.Parameters.AddWithValue("CompanyName", Form.CompanyName ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Email", Form.Email ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("MobileNo", Form.MobileNo ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("GstinNo", Form.GstinNo ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Address", Form.Address ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("City", Form.City ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Pincode", Form.Pincode ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Website", Form.Website ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("SocialMedia", Form.SocialMedia ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Area", Form.Area ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("AboutUs", Form.AboutUs ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("IsTrial", Form.IsTrial);
                            cmd.Parameters.AddWithValue("LogoPath", Form.LogoPath ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("TrialEndDate", Form.TrialEndDate ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("IsSuperAdmin", Form.IsSuperAdmin);
                            cmd.Parameters.AddWithValue("IsActive", Form.IsActive);
                            cmd.Parameters.AddWithValue("Plan", Form.Plan ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("ExpiryDate", Form.ExpiryDate ?? (object)DBNull.Value);

                            await cmd.ExecuteNonQueryAsync();
                        }

                        // 2. Insert into Users
                        var newUserId = Guid.NewGuid();
                        var userSql = @"
                            INSERT INTO public.""Users"" (
                                ""UserId"", ""UserName"", ""Email"", ""PasswordHash"", ""Role"", ""CompanyId"", ""CreatedAt""
                            ) VALUES (
                                @UserId, @UserName, @Email, @PasswordHash, 'Admin', @CompanyId, @CreatedAt
                            )";

                        await using (var cmdUser = new NpgsqlCommand(userSql, con, transaction))
                        {
                            cmdUser.Parameters.AddWithValue("UserId", newUserId);
                            cmdUser.Parameters.AddWithValue("UserName", Form.UserName ?? (object)DBNull.Value);
                            cmdUser.Parameters.AddWithValue("Email", Form.Email ?? (object)DBNull.Value);
                            
                            string hashedPassword = BCrypt.Net.BCrypt.HashPassword(Form.Password ?? string.Empty);
                            cmdUser.Parameters.AddWithValue("PasswordHash", hashedPassword);
                            
                            cmdUser.Parameters.AddWithValue("CompanyId", newCompanyId); // Link to new company
                            cmdUser.Parameters.AddWithValue("CreatedAt", DateTime.UtcNow);

                            await cmdUser.ExecuteNonQueryAsync();
                        }
                        
                        TempData["Message"] = "Company registered successfully!";
                    }
                    else // UPDATE MODE
                    {
                        var updateSql = @"
                            UPDATE public.tblsubcompany SET
                                ""CompanyName"" = @CompanyName,
                                ""Email"" = @Email,
                                ""MobileNo"" = @MobileNo,
                                ""GstinNo"" = @GstinNo,
                                ""Address"" = @Address,
                                ""City"" = @City,
                                ""Pincode"" = @Pincode,
                                ""Website"" = @Website,
                                ""SocialMedia"" = @SocialMedia,
                                ""Area"" = @Area,
                                ""AboutUs"" = @AboutUs,
                                ""IsActive"" = @IsActive,
                                ""Plan"" = @Plan,
                                ""ExpiryDate"" = @ExpiryDate,
                                ""LogoPath"" = COALESCE(@LogoPath, ""LogoPath"")
                            WHERE ""CompanyId"" = @CompanyId";
                            
                         await using (var cmd = new NpgsqlCommand(updateSql, con, transaction))
                        {
                            cmd.Parameters.AddWithValue("CompanyId", Form.TenantId);
                            cmd.Parameters.AddWithValue("CompanyName", Form.CompanyName ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Email", Form.Email ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("MobileNo", Form.MobileNo ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("GstinNo", Form.GstinNo ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Address", Form.Address ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("City", Form.City ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Pincode", Form.Pincode ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Website", Form.Website ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("SocialMedia", Form.SocialMedia ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("Area", Form.Area ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("AboutUs", Form.AboutUs ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("IsActive", Form.IsActive);
                            cmd.Parameters.AddWithValue("Plan", Form.Plan ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("ExpiryDate", Form.ExpiryDate ?? (object)DBNull.Value);
                            cmd.Parameters.AddWithValue("LogoPath", Form.LogoPath ?? (object)DBNull.Value);

                            await cmd.ExecuteNonQueryAsync();
                        }

                        // 2. Update Admin user details in Users table
                        var userUpdateSql = @"
                            UPDATE public.""Users"" SET
                                ""UserName"" = @UserName,
                                ""Email"" = @Email
                                " + (!string.IsNullOrEmpty(Form.Password) ? ", \"PasswordHash\" = @PasswordHash" : "") + @"
                            WHERE ""CompanyId"" = @CompanyId AND ""Role"" = 'Admin'";

                        await using (var cmdUser = new NpgsqlCommand(userUpdateSql, con, transaction))
                        {
                            cmdUser.Parameters.AddWithValue("CompanyId", Form.TenantId);
                            cmdUser.Parameters.AddWithValue("UserName", Form.UserName ?? (object)DBNull.Value);
                            cmdUser.Parameters.AddWithValue("Email", Form.Email ?? (object)DBNull.Value);

                            if (!string.IsNullOrEmpty(Form.Password))
                            {
                                string hashedPassword = BCrypt.Net.BCrypt.HashPassword(Form.Password);
                                cmdUser.Parameters.AddWithValue("PasswordHash", hashedPassword);
                            }

                            await cmdUser.ExecuteNonQueryAsync();
                        }
                        
                        TempData["Message"] = "Company and Admin account updated successfully!";
                    }

                    await transaction.CommitAsync();
                    return RedirectToPage();
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw; // Re-throw to catch block below
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving company");
                TempData["Error"] = "Error: " + ex.Message;
                return Page();
            }
        }

        public async Task<IActionResult> OnPostApproveAsync(Guid companyId)
        {
            var isSuperAdminStr = User.FindFirst("IsSuperAdmin")?.Value;
            if (!string.Equals(isSuperAdminStr, "true", StringComparison.OrdinalIgnoreCase))
            {
                return RedirectToPage("/Dashboard");
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                var sql = "UPDATE tblsubcompany SET \"IsActive\" = true WHERE \"CompanyId\" = @CompanyId";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("CompanyId", companyId);
                await cmd.ExecuteNonQueryAsync();

                TempData["Message"] = "Company approved and activated successfully!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error approving company");
                TempData["Error"] = "Error approving company: " + ex.Message;
            }

            return RedirectToPage();
        }

    }
}
