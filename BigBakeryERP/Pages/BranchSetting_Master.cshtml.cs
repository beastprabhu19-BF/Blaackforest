using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class BranchSettingMasterModel : PageModel
    {
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;
        private readonly IPermissionService _permissionService;

        public BranchSettingMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        [BindProperty(SupportsGet = true)]
        public Guid? SelectedTenantId { get; set; }

        public List<SelectListItem> BranchList { get; set; } = new List<SelectListItem>();

        [BindProperty]
        public string RateTypeSetting { get; set; }

        [BindProperty]
        public string QtyTypeSetting { get; set; }

        [BindProperty]
        public string PosAttenderCheck { get; set; }

        [BindProperty]
        public string MobileNoMandatory { get; set; }

        [BindProperty]
        public string CurrencyType { get; set; }

        [BindProperty]
        public decimal DiscountPercentage { get; set; }

        [BindProperty]
        public decimal PettyCashAmount { get; set; }

        [BindProperty]
        public string DayCloseTimeSetting { get; set; }

        [BindProperty]
        public int MrpOption { get; set; } = 1;

        [BindProperty]
        public string DiscountCode { get; set; }

        [BindProperty]
        public decimal DiscountLimit { get; set; } = 100;

        [BindProperty]
        public string CancelCode { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private async Task EnsureDatabaseSchemaAsync()
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();
                const string sql = @"
                    ALTER TABLE public.tblbranchsetting ADD COLUMN IF NOT EXISTS margin_percentage NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tblbranchsetting ADD COLUMN IF NOT EXISTS pettycash_amount NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tblbranchsetting ADD COLUMN IF NOT EXISTS mrp_option INTEGER DEFAULT 1;
                    ALTER TABLE public.tblbranchsetting ADD COLUMN IF NOT EXISTS discountcode VARCHAR(255) DEFAULT '';
                    ALTER TABLE public.tblbranchsetting ADD COLUMN IF NOT EXISTS discount_limit NUMERIC(18,2) DEFAULT 100;
                    ALTER TABLE public.tblbranchsetting ADD COLUMN IF NOT EXISTS cancelcode VARCHAR(255) DEFAULT '';
                ";
                await using var cmd = new NpgsqlCommand(sql, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                // Fail-safe
            }
        }

        public async Task<IActionResult> OnGetAsync()
        {
            await EnsureDatabaseSchemaAsync();

            if (!await _permissionService.CanViewAsync(User, "/BranchSetting_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return RedirectToPage("/CompanyLogin");

            await LoadBranches(companyId);

            if (SelectedTenantId == null && BranchList.Count > 0)
            {
                if (Guid.TryParse(BranchList[0].Value, out Guid firstBranchId))
                {
                    SelectedTenantId = firstBranchId;
                }
            }

            if (SelectedTenantId.HasValue)
            {
                await LoadSettings(SelectedTenantId.Value);
            }

            return Page();
        }

        private async Task LoadBranches(Guid companyId)
        {
            BranchList = new List<SelectListItem>();
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            var sql = "SELECT \"TenantId\", \"BranchName\" FROM tblbranchmaster WHERE \"CompanyId\" = @CompanyId";
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("CompanyId", companyId);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                BranchList.Add(new SelectListItem
                {
                    Value = reader.GetGuid(0).ToString(),
                    Text = reader.GetString(1)
                });
            }
        }

        private async Task LoadSettings(Guid tenantId)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            var sql = "SELECT * FROM tblbranchsetting WHERE tenantid = @TenantId";
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("TenantId", tenantId);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                RateTypeSetting = reader["ratetypesetting"] as string;
                QtyTypeSetting = reader["qtytypesetting"] as string;
                PosAttenderCheck = reader["posattendercheck"] as string;
                MobileNoMandatory = reader["mobilenomandatory"] as string;
                CurrencyType = reader["currencytype"] as string;
                DayCloseTimeSetting = reader["dayclosetimesetting"] as string;
                if (reader["discount_percentage"] != DBNull.Value)
                {
                    DiscountPercentage = Convert.ToDecimal(reader["discount_percentage"]);
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "pettycash_amount") && reader["pettycash_amount"] != DBNull.Value)
                {
                    PettyCashAmount = Convert.ToDecimal(reader["pettycash_amount"]);
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "mrp_option") && reader["mrp_option"] != DBNull.Value)
                {
                    MrpOption = Convert.ToInt32(reader["mrp_option"]);
                }
                else
                {
                    MrpOption = 1;
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "discountcode") && reader["discountcode"] != DBNull.Value)
                {
                    DiscountCode = reader["discountcode"] as string;
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "discount_limit") && reader["discount_limit"] != DBNull.Value)
                {
                    DiscountLimit = Convert.ToDecimal(reader["discount_limit"]);
                }
                else
                {
                    DiscountLimit = 100;
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "cancelcode") && reader["cancelcode"] != DBNull.Value)
                {
                    CancelCode = reader["cancelcode"] as string;
                }
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            await EnsureDatabaseSchemaAsync();

            if (!await _permissionService.CanViewAsync(User, "/BranchSetting_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || !SelectedTenantId.HasValue)
            {
                 // Handle error or reload
                 if(companyId != Guid.Empty) await LoadBranches(companyId);
                 return Page();
             }

            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            // Check if exists
            var checkSql = "SELECT COUNT(1) FROM tblbranchsetting WHERE tenantid = @TenantId";
            await using var checkCmd = new NpgsqlCommand(checkSql, conn);
            checkCmd.Parameters.AddWithValue("TenantId", SelectedTenantId.Value);
            var exists = (long)await checkCmd.ExecuteScalarAsync() > 0;

            string sql;
            if (exists)
            {
                sql = @"UPDATE tblbranchsetting SET
                        ratetypesetting=@ratetypesetting, qtytypesetting=@qtytypesetting, 
                        posattendercheck=@posattendercheck, mobilenomandatory=@mobilenomandatory, 
                        currencytype=@currencytype, discount_percentage=@discount_percentage,
                        dayclosetimesetting=@dayclosetimesetting, pettycash_amount=@pettycash_amount,
                        mrp_option=@mrp_option, discountcode=@discountcode, discount_limit=@discount_limit,
                        cancelcode=@cancelcode
                        WHERE tenantid=@TenantId";
            }
            else
            {
                sql = @"INSERT INTO tblbranchsetting (
                        tenantid, companyid, ratetypesetting, qtytypesetting, 
                        posattendercheck, mobilenomandatory, currencytype, discount_percentage,
                        dayclosetimesetting, pettycash_amount, mrp_option, discountcode, discount_limit, cancelcode)
                        VALUES (
                        @TenantId, @CompanyId, @ratetypesetting, @qtytypesetting, 
                        @posattendercheck, @mobilenomandatory, @currencytype, @discount_percentage,
                        @dayclosetimesetting, @pettycash_amount, @mrp_option, @discountcode, @discount_limit, @cancelcode)";
            }

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("TenantId", SelectedTenantId.Value);
            if (!exists) cmd.Parameters.AddWithValue("CompanyId", companyId);

            cmd.Parameters.AddWithValue("ratetypesetting", RateTypeSetting ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("qtytypesetting", QtyTypeSetting ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("posattendercheck", PosAttenderCheck ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("mobilenomandatory", MobileNoMandatory ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("currencytype", CurrencyType ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("discount_percentage", DiscountPercentage);
            cmd.Parameters.AddWithValue("pettycash_amount", PettyCashAmount);
            cmd.Parameters.AddWithValue("dayclosetimesetting", DayCloseTimeSetting ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("mrp_option", MrpOption);
            cmd.Parameters.AddWithValue("discountcode", DiscountCode ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("discount_limit", DiscountLimit);
            cmd.Parameters.AddWithValue("cancelcode", CancelCode ?? (object)DBNull.Value);

            await cmd.ExecuteNonQueryAsync();

            TempData["Message"] = "Branch settings saved successfully!";
            
            // Reload branches to keep the state
            await LoadBranches(companyId);

            return Page();
        }
    }
}
