using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;

namespace BigBakeryERP.Pages
{
    public class ExpenseFormModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        public ExpenseFormModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<ExpenseEntry> Expenses { get; set; } = new List<ExpenseEntry>();
        public List<SelectListItem> ExpenseList { get; set; } = new List<SelectListItem>();

        [BindProperty]
        public ExpenseEntry Form { get; set; } = new ExpenseEntry();

        [BindProperty(SupportsGet = true)]
        public DateTime? FromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime? ToDate { get; set; }

        public decimal TotalAmount { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        private Guid GetTenantId()
        {
            var tenantIdClaim = User.FindFirst("TenantId");
            if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out Guid tenantId))
                return tenantId;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGet()
        {
            if (!await _permissionService.CanViewAsync(User, "/ExpenseForm_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/ExpenseForm_Sales");

            if (!FromDate.HasValue) FromDate = DateTime.Today;
            if (!ToDate.HasValue) ToDate = DateTime.Today;

            LoadExpenseDropdown();
            LoadExpenses();
            return Page();
        }

        public async Task<IActionResult> OnPost(string action)
        {
            LoadExpenseDropdown();

            if (action == "search")
            {
                LoadExpenses();
                return Page();
            }

            if (!await _permissionService.CanAddAsync(User, "/ExpenseForm_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Remove expense from validation as it is populated server-side
            ModelState.Remove("Form.expense");

            if (!ModelState.IsValid)
            {
                Console.WriteLine("[ExpenseForm] ModelState is invalid.");
                foreach (var state in ModelState)
                {
                    foreach (var error in state.Value.Errors)
                    {
                        Console.WriteLine($"[ExpenseForm] Error in {state.Key}: {error.ErrorMessage}");
                    }
                }
                LoadExpenses();
                return Page();
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();

                // Fetch Expense Name based on selected eid from tblexpensemaster
                string expenseName = "";
                using (var cmdFetch = new NpgsqlCommand("SELECT expense FROM tblexpensemaster WHERE eid = @eid AND \"CompanyId\" = @CompanyId", con))
                {
                    cmdFetch.Parameters.Add(new NpgsqlParameter("eid", NpgsqlDbType.Integer) { Value = Form.eid });
                    cmdFetch.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                    var result = cmdFetch.ExecuteScalar();
                    if (result != null) expenseName = result.ToString();
                }

                if (string.IsNullOrEmpty(expenseName))
                {
                    ModelState.AddModelError("", "Invalid Expense Selected.");
                    LoadExpenses();
                    return Page();
                }

                // Insert into tblexpenses
                using var cmd = new NpgsqlCommand("INSERT INTO tblexpenses (date, eid, expense, amount, description, \"TenantId\", \"CompanyId\") VALUES (@date, @eid, @expense, @amount, @description, @TenantId, @CompanyId)", con);
                cmd.Parameters.Add(new NpgsqlParameter("date", NpgsqlDbType.Date) { Value = Form.date });
                cmd.Parameters.Add(new NpgsqlParameter("eid", NpgsqlDbType.Integer) { Value = Form.eid });
                cmd.Parameters.Add(new NpgsqlParameter("expense", NpgsqlDbType.Text) { Value = expenseName });
                cmd.Parameters.Add(new NpgsqlParameter("amount", NpgsqlDbType.Numeric) { Value = Form.amount });
                cmd.Parameters.Add(new NpgsqlParameter("description", NpgsqlDbType.Text) { Value = (object)Form.description ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("TenantId", NpgsqlDbType.Uuid) { Value = GetTenantId() });
                cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

                cmd.ExecuteNonQuery();

                // Reset form
                ModelState.Clear();
                Form = new ExpenseEntry();
                Form.date = DateTime.Today;

                return RedirectToPage();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ExpenseForm] Save Error: {ex.Message}");
                ModelState.AddModelError("", $"Error saving expense: {ex.Message}");
            }

            LoadExpenses();
            return Page();
        }

        private void LoadExpenseDropdown()
        {
            ExpenseList.Clear();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                using var cmd = new NpgsqlCommand("SELECT eid, expense FROM tblexpensemaster WHERE \"CompanyId\" = @CompanyId ORDER BY expense", con);
                cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    int id = reader.GetInt32(0);
                    string name = reader.GetString(1);
                    ExpenseList.Add(new SelectListItem(name, id.ToString()));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ExpenseForm] Dropdown Load Error: {ex.Message}");
            }
        }

        private void LoadExpenses()
        {
            Expenses.Clear();
            TotalAmount = 0;

            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();

                string query = "SELECT id, date, eid, expense, amount, description FROM tblexpenses WHERE \"CompanyId\" = @CompanyId AND \"TenantId\" = @TenantId";

                if (FromDate.HasValue)
                {
                    query += " AND date >= @FromDate";
                }
                if (ToDate.HasValue)
                {
                    query += " AND date <= @ToDate";
                }

                query += " ORDER BY date DESC";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.Parameters.Add(new NpgsqlParameter("TenantId", NpgsqlDbType.Uuid) { Value = GetTenantId() });

                if (FromDate.HasValue)
                    cmd.Parameters.Add(new NpgsqlParameter("FromDate", NpgsqlDbType.Date) { Value = FromDate.Value });

                if (ToDate.HasValue)
                    cmd.Parameters.Add(new NpgsqlParameter("ToDate", NpgsqlDbType.Date) { Value = ToDate.Value });

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var entry = new ExpenseEntry
                    {
                        id = reader.GetInt32(0),
                        date = reader.GetDateTime(1),
                        eid = reader.GetInt32(2),
                        expense = reader.GetString(3),
                        amount = reader.GetDecimal(4),
                        description = reader.IsDBNull(5) ? "" : reader.GetString(5)
                    };
                    Expenses.Add(entry);
                    TotalAmount += entry.amount;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ExpenseForm] Load Expenses Error: {ex.Message}");
            }
        }
    }
}
