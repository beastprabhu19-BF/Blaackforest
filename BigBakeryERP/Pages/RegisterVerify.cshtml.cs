using BigBakeryERP.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    public class RegisterVerifyModel : PageModel
    {
        private readonly IEmailService _emailService;
        private readonly IConfiguration _configuration;

        public RegisterVerifyModel(IEmailService emailService, IConfiguration configuration)
        {
            _emailService = emailService;
            _configuration = configuration;
        }

        [BindProperty, Required]
        public string CompanyName { get; set; }

        [BindProperty, Required]
        public string MobileNo { get; set; }

        [BindProperty, Required]
        public string Email { get; set; }

        [BindProperty, Required]
        public string City { get; set; }

        [BindProperty, Required]
        public int NoOfBranches { get; set; }

        [BindProperty]
        public string? EnteredOtp { get; set; }

        public string Message { get; set; }
        public string ErrorMessage { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? Plan { get; set; }

        public void OnGet()
        {
            // Clear previous session on new load
            HttpContext.Session.Remove("OTP");
            HttpContext.Session.Remove("OtpEmail");
            HttpContext.Session.Remove("IsVerified");
        }

        public async Task<IActionResult> OnPostSendOtpAsync(string email, string companyName)
        {
            if (string.IsNullOrEmpty(email))
            {
                return new JsonResult(new { success = false, message = "Email is required." });
            }

            // Generate 6-digit OTP
            var otp = new Random().Next(100000, 999999).ToString();
            
            // Store in Session
            HttpContext.Session.SetString("OTP", otp);
            HttpContext.Session.SetString("OtpEmail", email);
            HttpContext.Session.SetString("IsVerified", "false");

            // Send Email
            var subject = "BigBakeryERP - Registration OTP";
            var body = $"<h3>Welcome {companyName}!</h3><p>Your OTP for registration is: <b>{otp}</b></p><p>This OTP is valid for 10 minutes.</p>";

            try
            {
                await _emailService.SendEmailAsync(email, subject, body);
                return new JsonResult(new { success = true, message = "OTP sent successfully to " + email });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = "Failed to send email: " + ex.Message });
            }
        }

        public IActionResult OnPostVerifyOtpAsync(string otp)
        {
            var sessionOtp = HttpContext.Session.GetString("OTP");

            if (sessionOtp == otp)
            {
                HttpContext.Session.SetString("IsVerified", "true");
                return new JsonResult(new { success = true, message = "OTP Verified Successfully!" });
            }
            else
            {
                return new JsonResult(new { success = false, message = "Invalid OTP. Please try again." });
            }
        }

        public async Task<IActionResult> OnPostProceed()
        {
            var isVerified = HttpContext.Session.GetString("IsVerified");
            if (isVerified != "true")
            {
               ErrorMessage = "Please verify OTP before proceeding.";
               return Page();
            }

            // Validate properties
            if (!ModelState.IsValid)
            {
                 var errors = string.Join("; ", ModelState.Values
                                            .SelectMany(v => v.Errors)
                                            .Select(e => e.ErrorMessage));
                 ErrorMessage = "Validation Failed: " + errors;
                 return Page();
            }

            // --- Capture Registration Inquiry ---
            int registrationId = 0;
            try
            {
                string connectionString = _configuration.GetConnectionString("MainDb");
                using var con = new Npgsql.NpgsqlConnection(connectionString);
                await con.OpenAsync();



                // Insert Data
                string insertSql = @"
                    INSERT INTO tblregistration (company_name, mobile_no, email, city, no_of_branches, plan)
                    VALUES (@company, @mobile, @email, @city, @branches, @plan) RETURNING id";
                
                using (var cmdInsert = new Npgsql.NpgsqlCommand(insertSql, con))
                {
                    cmdInsert.Parameters.AddWithValue("company", CompanyName ?? (object)DBNull.Value);
                    cmdInsert.Parameters.AddWithValue("mobile", MobileNo ?? (object)DBNull.Value);
                    cmdInsert.Parameters.AddWithValue("email", Email ?? (object)DBNull.Value);
                    cmdInsert.Parameters.AddWithValue("city", City ?? (object)DBNull.Value);
                    cmdInsert.Parameters.AddWithValue("branches", NoOfBranches);
                    cmdInsert.Parameters.AddWithValue("plan", Plan ?? (object)DBNull.Value);
                    var result = await cmdInsert.ExecuteScalarAsync();
                    if (result != null) registrationId = Convert.ToInt32(result);
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = "Error saving registration details: " + ex.Message;
                return Page();
            }

            // --- TRIAL PLAN LOGIC: Send Common Login Credentials ---
            if (Plan == "trial")
            {
                try 
                {
                    // 3. Send Check-In Email with Common Credentials
                    var subject = "Welcome to BigBakeryERP - Your Trial Account";
                    var body = $@"
                        <h3>Registration Successful!</h3>
                        <p>Welcome, {CompanyName}!</p>
                        <p>Your 7-Day Free Trial has been activated.</p>
                        <hr/>
                        <p><b>Login Details:</b></p>
                        
                        <p><b>Admin Login</b></p>
                        <p>Username: Bigdbiz</p>
                        <p>Password: Bigdbiz</p>
                        
                        <p><b>Shop Login</b></p>
                        <p>Username: BigdbizShop</p>
                        <p>Password: BigdbizShop</p>
                        
                        <p><b>Store Login</b></p>
                        <p>Username: BigdbizStore</p>
                        <p>Password: BigdbizStore</p>
                        
                        <p><b>Production Login</b></p>
                        <p>Username: BigdbizProduction</p>
                        <p>Password: BigdbizProduction</p>
                        
                        <hr/>
                        <p><a href='http://192.168.0.13:5059/CompanyLogin'>Click here to Login</a></p>";

                    await _emailService.SendEmailAsync(Email, subject, body);

                    // Redirect to Login Page with Message
                    TempData["SuccessMessage"] = "Registration Successful! Please check your email for login credentials.";
                    return RedirectToPage("/CompanyLogin");
                }
                catch (Exception ex)
                {
                    ErrorMessage = "Registration Error: " + ex.Message;
                    return Page();
                }
            }

            // --- PAID PLAN LOGIC: Redirect to Payment Gateway ---
            // Determine Amount based on Plan
            decimal amount = 0;
            switch (Plan?.ToLower())
            {
                case "starter": amount = 2999; break;
                case "standard": amount = 5999; break;
                case "professional": amount = 9999; break;
            }

            // Redirect to Payment Controller with ID
            return RedirectToAction("Index", "Payment", new { 
                regId = registrationId,
                amount = amount,
                period = "Monthly" // Defaulting to Monthly
            });
        }


    }
}
