namespace BigBakeryERP.Pages
{
    using BigBakeryERP.Api.Services;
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
    using System.Threading.Tasks;

    public class Expenses_StoreModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;
        private readonly ITenantAccessor _tenantAccessor;

        public bool CanAdd { get; set; }

        public Expenses_StoreModel(IConfiguration configuration, IPermissionService permissionService, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
            _tenantAccessor = tenantAccessor;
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
            return _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        }

        private Guid GetTenantId()
        {
            return _tenantAccessor.Current?.Id ?? Guid.Empty;
        }

        public async Task<IActionResult> OnGet()
        {
            if (!await _permissionService.CanViewAsync(User, "/Expenses_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/Expenses_Store");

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

            if (!await _permissionService.CanAddAsync(User, "/Expenses_Store"))
            {
                return RedirectToPage("/AccessDenied");
            }

            ModelState.Remove("Form.expense");

            if (!ModelState.IsValid)
            {
                LoadExpenses();
                return Page();
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();

                // Fetch StoreId for this tenant
                Guid? storeId = null;
                const string storeSql = @"SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                using (var sCmd = new NpgsqlCommand(storeSql, con))
                {
                    sCmd.Parameters.AddWithValue("@TenantId", GetTenantId());
                    var sRes = sCmd.ExecuteScalar();
                    if (sRes != null && sRes != DBNull.Value) storeId = (Guid)sRes;
                }

                // Fetch Expense Name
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

                // Insert into tblexpenses with storeid and expense_source
                using var cmd = new NpgsqlCommand(@"
                    INSERT INTO tblexpenses (date, eid, expense, amount, description, ""TenantId"", ""CompanyId"", storeid, expense_source) 
                    VALUES (@date, @eid, @expense, @amount, @description, @TenantId, @CompanyId, @storeid, @expense_source)", con);
                
                cmd.Parameters.Add(new NpgsqlParameter("date", NpgsqlDbType.Date) { Value = Form.date });
                cmd.Parameters.Add(new NpgsqlParameter("eid", NpgsqlDbType.Integer) { Value = Form.eid });
                cmd.Parameters.Add(new NpgsqlParameter("expense", NpgsqlDbType.Text) { Value = expenseName });
                cmd.Parameters.Add(new NpgsqlParameter("amount", NpgsqlDbType.Numeric) { Value = Form.amount });
                cmd.Parameters.Add(new NpgsqlParameter("description", NpgsqlDbType.Text) { Value = (object)Form.description ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("TenantId", NpgsqlDbType.Uuid) { Value = GetTenantId() });
                cmd.Parameters.Add(new NpgsqlParameter("CompanyId", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.Parameters.Add(new NpgsqlParameter("storeid", NpgsqlDbType.Uuid) { Value = (object)storeId ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("expense_source", NpgsqlDbType.Text) { Value = "Store" });

                cmd.ExecuteNonQuery();

                ModelState.Clear();
                Form = new ExpenseEntry();
                Form.date = DateTime.Today;

                return RedirectToPage();
            }
            catch (Exception ex)
            {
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
            catch { }
        }

        private void LoadExpenses()
        {
            Expenses.Clear();
            TotalAmount = 0;

            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();

                // Fetch StoreId for filtering
                Guid? storeId = null;
                const string storeSql = @"SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                using (var sCmd = new NpgsqlCommand(storeSql, con))
                {
                    sCmd.Parameters.AddWithValue("@TenantId", GetTenantId());
                    var sRes = sCmd.ExecuteScalar();
                    if (sRes != null && sRes != DBNull.Value) storeId = (Guid)sRes;
                }

                string query = @"SELECT id, date, eid, expense, amount, description 
                                 FROM tblexpenses 
                                 WHERE ""CompanyId"" = @CompanyId 
                                   AND expense_source = 'Store'
                                   AND (storeid = @storeid OR (@storeid IS NULL AND storeid IS NULL))";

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
                cmd.Parameters.Add(new NpgsqlParameter("storeid", NpgsqlDbType.Uuid) { Value = (object)storeId ?? DBNull.Value });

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
            catch { }
        }
    }
}
