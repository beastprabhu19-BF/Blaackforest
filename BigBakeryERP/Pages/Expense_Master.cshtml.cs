using BigBakeryERP.Models;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages
{
    [Authorize] // Ensure user is logged in
    public class ExpenseMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public ExpenseMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<ExpenseMaster> Expenses { get; set; } = new List<ExpenseMaster>();

        [BindProperty]
        public ExpenseMaster Form { get; set; } = new ExpenseMaster();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Expense_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Check if user is tenant (User role) and deny access to master pages
            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }
            
            LoadExpenses();
            return Page();
        }

        private void LoadExpenses()
        {
            Expenses.Clear();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                using var cmd = new NpgsqlCommand("SELECT eid, expense FROM tblexpensemaster WHERE \"CompanyId\" = @CompanyId ORDER BY expense", con);
                cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    Expenses.Add(new ExpenseMaster
                    {
                        eid = reader.GetInt32(0),
                        expense = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ExpenseMaster] Load Error: {ex.Message}");
            }
        }

        public async Task<IActionResult> OnPostAsync(string command, int? id)
        {
            Console.WriteLine($"[ExpenseMaster] OnPost called. Command: {command}, ID: {id}");

            if (command == "Delete" && id.HasValue)
            {
                // Check Delete Permission
                if (!await _permissionService.CanDeleteAsync(User, "/Expense_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to delete expenses.";
                    return RedirectToPage("/Expense_Master");
                }

                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    con.Open();
                    using var cmd = new NpgsqlCommand("DELETE FROM tblexpensemaster WHERE eid = @eid AND \"CompanyId\" = @CompanyId", con);
                    cmd.Parameters.Add(new NpgsqlParameter("eid", NpgsqlDbType.Integer) { Value = id });
                    cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                    cmd.ExecuteNonQuery();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ExpenseMaster] Delete Error: {ex.Message}");
                }
                return RedirectToPage();
            }
            else if (command == "Edit" && id.HasValue)
            {
                // Check Edit Permission
                if (!await _permissionService.CanEditAsync(User, "/Expense_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit expenses.";
                    return RedirectToPage("/Expense_Master");
                }

                LoadExpenses();
                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    con.Open();
                    using var cmd = new NpgsqlCommand("SELECT eid, expense FROM tblexpensemaster WHERE eid = @eid AND \"CompanyId\" = @CompanyId", con);
                    cmd.Parameters.Add(new NpgsqlParameter("eid", NpgsqlDbType.Integer) { Value = id });
                    cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

                    using var reader = cmd.ExecuteReader();
                    if (reader.Read())
                    {
                        Form = new ExpenseMaster
                        {
                            eid = reader.GetInt32(0),
                            expense = reader.GetString(1)
                        };
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ExpenseMaster] Edit Error: {ex.Message}");
                }
                return Page();
            }
            else // Save
            {
                if (!ModelState.IsValid)
                {
                    LoadExpenses();
                    return Page();
                }

                // Check Permissions
                if (Form.eid > 0)
                {
                    if (!await _permissionService.CanEditAsync(User, "/Expense_Master"))
                    {
                        TempData["ErrorMessage"] = "You do not have permission to edit expenses.";
                        return RedirectToPage("/Expense_Master");
                    }
                }
                else
                {
                    if (!await _permissionService.CanAddAsync(User, "/Expense_Master"))
                    {
                        TempData["ErrorMessage"] = "You do not have permission to add expenses.";
                        return RedirectToPage("/Expense_Master");
                    }
                }

                try
                {
                    using var con = new NpgsqlConnection(_conn);
                    con.Open();

                    if (Form.eid > 0)
                    {
                        using var cmd = new NpgsqlCommand("UPDATE tblexpensemaster SET expense = @expense WHERE eid = @eid AND \"CompanyId\" = @CompanyId", con);
                        cmd.Parameters.Add(new NpgsqlParameter("expense", NpgsqlDbType.Text) { Value = Form.expense });
                        cmd.Parameters.Add(new NpgsqlParameter("eid", NpgsqlDbType.Integer) { Value = Form.eid });
                        cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                        cmd.ExecuteNonQuery();
                    }
                    else
                    {
                        using var cmd = new NpgsqlCommand("INSERT INTO tblexpensemaster (expense, \"CompanyId\") VALUES (@expense, @CompanyId)", con);
                        cmd.Parameters.Add(new NpgsqlParameter("expense", NpgsqlDbType.Text) { Value = Form.expense });
                        cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                        cmd.ExecuteNonQuery();
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ExpenseMaster] Save Error: {ex.Message}");
                    ModelState.AddModelError("", "Error saving expense.");
                    LoadExpenses();
                    return Page();
                }
                return RedirectToPage();
            }
        }
    }
}
