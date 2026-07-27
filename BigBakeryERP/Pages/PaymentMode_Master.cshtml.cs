using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class PaymentModeMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;

        public PaymentModeMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<PaymentMode> PaymentModeList { get; set; } = new List<PaymentMode>();

        [BindProperty]
        public PaymentMode PaymentMode { get; set; } = new PaymentMode();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;

            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/PaymentMode_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            LoadPaymentModes();
            return Page();
        }

        private void LoadPaymentModes()
        {
            PaymentModeList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("SELECT paymentid, paymentmode, \"CompanyId\" FROM tblpaymentmode WHERE \"CompanyId\" = @p_companyid ORDER BY paymentmode", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                PaymentModeList.Add(new PaymentMode
                {
                    PaymentId = Convert.ToInt32(reader["paymentid"]),
                    PaymentModeName = reader["paymentmode"].ToString(),
                    CompanyId = Guid.Parse(reader["CompanyId"].ToString())
                });
            }
        }

        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            if (!await _permissionService.CanEditAsync(User, "/PaymentMode_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            LoadPaymentModes();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("SELECT paymentid, paymentmode, \"CompanyId\" FROM tblpaymentmode WHERE paymentid = @p_paymentid AND \"CompanyId\" = @p_companyid", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_paymentid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                PaymentMode = new PaymentMode
                {
                    PaymentId = Convert.ToInt32(reader["paymentid"]),
                    PaymentModeName = reader["paymentmode"].ToString(),
                    CompanyId = Guid.Parse(reader["CompanyId"].ToString())
                };
            }
            return Page();
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            if (PaymentMode.PaymentId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/PaymentMode_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit payment modes.";
                    return RedirectToPage("/PaymentMode_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/PaymentMode_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add payment modes.";
                    return RedirectToPage("/PaymentMode_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            if (PaymentMode.PaymentId > 0)
            {
                using var cmd = new NpgsqlCommand("UPDATE tblpaymentmode SET paymentmode = @p_paymentmode WHERE paymentid = @p_paymentid AND \"CompanyId\" = @p_companyid", con);
                cmd.Parameters.Add(new NpgsqlParameter("p_paymentid", NpgsqlDbType.Integer) { Value = PaymentMode.PaymentId });
                cmd.Parameters.Add(new NpgsqlParameter("p_paymentmode", NpgsqlDbType.Varchar) { Value = PaymentMode.PaymentModeName ?? string.Empty });
                cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.ExecuteNonQuery();
            }
            else
            {
                using var cmd = new NpgsqlCommand("INSERT INTO tblpaymentmode (paymentmode, \"CompanyId\") VALUES (@p_paymentmode, @p_companyid)", con);
                cmd.Parameters.Add(new NpgsqlParameter("p_paymentmode", NpgsqlDbType.Varchar) { Value = PaymentMode.PaymentModeName ?? string.Empty });
                cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.ExecuteNonQuery();
            }

            LoadPaymentModes();
            PaymentMode = new PaymentMode();
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/PaymentMode_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete payment modes.";
                return RedirectToPage("/PaymentMode_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("DELETE FROM tblpaymentmode WHERE paymentid = @p_paymentid AND \"CompanyId\" = @p_companyid", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_paymentid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            cmd.ExecuteNonQuery();

            LoadPaymentModes();
            return RedirectToPage();
        }
    }
}
