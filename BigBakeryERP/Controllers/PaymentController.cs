using Microsoft.AspNetCore.Mvc;
using BigBakeryERP.Services;

namespace BigBakeryERP.Controllers
{
    public class PaymentController : Controller
    {
        private readonly IEmailService _emailService;
        private readonly IConfiguration _configuration;

        public PaymentController(IEmailService emailService, IConfiguration configuration)
        {
            _emailService = emailService;
            _configuration = configuration;
        }

        public async Task<IActionResult> Index(int regId, decimal amount, string period)
        {
            string connectionString = _configuration.GetConnectionString("MainDb");
            using var con = new Npgsql.NpgsqlConnection(connectionString);
            await con.OpenAsync();

            string sql = "SELECT company_name, email, mobile_no, plan FROM tblregistration WHERE id = @id";
            using var cmd = new Npgsql.NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("id", regId);
            using var reader = await cmd.ExecuteReaderAsync();

            if (await reader.ReadAsync())
            {
                ViewBag.CompanyName = reader.GetString(0);
                ViewBag.Email = reader.GetString(1);
                ViewBag.Mobile = reader.GetString(2);
                ViewBag.PlanName = reader.GetString(3);
                ViewBag.RegId = regId;
            }

            ViewBag.Amount = amount;
            ViewBag.Period = period;

            return View();
        }

        public async Task<IActionResult> ConfirmPayment(int regId, string period)
        {
            string connectionString = _configuration.GetConnectionString("MainDb");
            using var con = new Npgsql.NpgsqlConnection(connectionString);
            await con.OpenAsync();

            string sql = "SELECT company_name, email, mobile_no, plan FROM tblregistration WHERE id = @id";
            using var cmd = new Npgsql.NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("id", regId);
            string companyName, email, mobile, plan;

            using (var reader = await cmd.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync())
                {
                    return Redirect("/index.html");
                }

                companyName = reader.GetString(0);
                email = reader.GetString(1);
                mobile = reader.GetString(2);
                plan = reader.GetString(3);
            }

            // Update subscription period in tblregistration
            string updateSql = "UPDATE tblregistration SET subscription_period = @period WHERE id = @id";
            using (var cmdUpdate = new Npgsql.NpgsqlCommand(updateSql, con))
            {
                cmdUpdate.Parameters.AddWithValue("period", period ?? "Monthly");
                cmdUpdate.Parameters.AddWithValue("id", regId);
                await cmdUpdate.ExecuteNonQueryAsync();
            }

            // Calculate Expiry Date for email display only
            DateTime expiryDate = DateTime.Now;
            if (period?.ToLower() == "yearly")
                expiryDate = expiryDate.AddYears(1);
            else
                expiryDate = expiryDate.AddMonths(1);

            string mainDomain = _configuration["DomainSettings:MainDomain"] ?? "192.168.0.13:5059";
            
            // Construct the registration link using only the regId (removed expiryDate)
            string registrationLink = $"http://{mainDomain}/Company_Master?regId={regId}";

            var subject = "Welcome to BigBakeryERP - Payment Confirmed!";
            var body = $@"
                <div style='font-family: Arial, sans-serif; max-width: 600px; margin: auto; border: 1px solid #eee; padding: 20px; border-radius: 10px;'>
                    <h2 style='color: #4320df; text-align: center;'>Payment Successful!</h2>
                    <p>Hello <strong>{companyName}</strong>,</p>
                    <p>Thank you for choosing the <strong>{plan} Plan</strong> ({period} subscription). We have received your payment confirmation.</p>
                    <p>Your subscription is valid until: <strong>{expiryDate:dd MMM yyyy}</strong></p>
                    <hr style='border: 0; border-top: 1px solid #eee; margin: 20px 0;' />
                    <p>To complete your organization setup and gain access to your dashboard, please click the button below to register your company details:</p>
                    <div style='text-align: center; margin: 30px 0;'>
                        <a href='{registrationLink}' style='background: #4320df; color: white; padding: 15px 25px; text-decoration: none; border-radius: 8px; font-weight: bold; display: inline-block;'>Complete Your Registration</a>
                    </div>
                    <p style='font-size: 12px; color: #666;'>If the button above doesn't work, copy and paste this link into your browser:<br/>
                    <a href='{registrationLink}'>{registrationLink}</a></p>
                    <br/>
                    <p>Best Regards,<br/><strong>BigBakeryERP Support Team</strong></p>
                </div>";

            try
            {
                await _emailService.SendEmailAsync(email, subject, body);
            }
            catch (Exception)
            {
                // Log error but proceed
            }

            return Redirect("/index.html"); // Redirect to Home
        }
    }
}
