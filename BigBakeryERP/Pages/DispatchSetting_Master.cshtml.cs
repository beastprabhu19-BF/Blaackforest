using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using BigBakeryERP.Services;
using Microsoft.Extensions.Configuration;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DispatchSettingMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService;

        public DispatchSettingMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")!;
            _permissionService = permissionService;
        }

        [BindProperty]
        public List<DispatchSetting> Settings { get; set; } = new List<DispatchSetting>();

        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            return claim != null && Guid.TryParse(claim.Value, out Guid id) ? id : Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/DispatchSetting_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadSettingsAsync();
            return Page();
        }

        private async Task LoadSettingsAsync()
        {
            var companyId = GetCompanyId();
            Settings = new List<DispatchSetting>();

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // First, ensure all default transfer pages exist for this company
            await EnsureDefaultSettingsAsync(con, companyId);

            string query = @"SELECT * FROM tbldispatchsetting WHERE ""CompanyId"" = @CompanyId AND ""IsActive"" = TRUE ORDER BY ""PageName""";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Settings.Add(new DispatchSetting
                {
                    SettingId = reader.GetGuid(reader.GetOrdinal("SettingId")),
                    CompanyId = reader.GetGuid(reader.GetOrdinal("CompanyId")),
                    PageName = reader.GetString(reader.GetOrdinal("PageName")),
                    UrlPath = reader.GetString(reader.GetOrdinal("UrlPath")),
                    IsDispatchEnabled = reader.GetBoolean(reader.GetOrdinal("IsDispatchEnabled")),
                    IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
                });
            }
        }

        private async Task EnsureDefaultSettingsAsync(NpgsqlConnection con, Guid companyId)
        {
            // Delete obsolete settings if they exist
            string deleteSql = @"DELETE FROM tbldispatchsetting WHERE ""UrlPath"" IN ('/IcingToProductionRequest_Icing', '/StockRequestToStore_Icing') AND ""CompanyId"" = @CompanyId";
            using (var deleteCmd = new NpgsqlCommand(deleteSql, con))
            {
                deleteCmd.Parameters.AddWithValue("@CompanyId", companyId);
                await deleteCmd.ExecuteNonQueryAsync();
            }

            var defaults = new List<(string Name, string Path)>
            {
                ("Stock Request From Branches (Sales)", "/StockRequestFromBranches_Sales"),
                ("Branch Goods Transfer (Sales)", "/BranchGoodsTransfer_Sales"),
                ("Stock Request From Branches (Production)", "/StockRequestFromBranches_Production"),
                ("Stock Request From Icing (Production)", "/StockRequestFromIcing_Production"),
                ("Production Goods Transfer", "/ProductionGoodsTransfer_Production"),
                ("Production To Icing Transfer", "/ProductionToIcingTransfer_Production"),
                ("Stock Request From Branches (Icing)", "/StockRequestFromBranches_Icing"),
                ("Store To Production Transfer", "/StoreProductionGoodsTransfer_Store"),
                ("Store Request From Branches", "/StoreStockRequestFromBranches_Store"),
                ("Store Request From Production", "/StoreStockRequestFromProduction_Store"),
                ("Store Request From Icing", "/StockRequestFromIcing_Store"),
                ("Store Goods Transfer", "/StoreGoodsTransfer_Store")
            };

            foreach (var def in defaults)
            {
                string checkSql = @"SELECT 1 FROM tbldispatchsetting WHERE ""CompanyId"" = @CompanyId AND ""UrlPath"" = @UrlPath";
                using var checkCmd = new NpgsqlCommand(checkSql, con);
                checkCmd.Parameters.AddWithValue("@CompanyId", companyId);
                checkCmd.Parameters.AddWithValue("@UrlPath", def.Path);

                var exists = await checkCmd.ExecuteScalarAsync();
                if (exists == null)
                {
                    string insertSql = @"INSERT INTO tbldispatchsetting (""SettingId"", ""CompanyId"", ""PageName"", ""UrlPath"", ""IsDispatchEnabled"") 
                                       VALUES (@SettingId, @CompanyId, @PageName, @UrlPath, @IsDispatchEnabled)";
                    using var insertCmd = new NpgsqlCommand(insertSql, con);
                    insertCmd.Parameters.AddWithValue("@SettingId", Guid.NewGuid());
                    insertCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    insertCmd.Parameters.AddWithValue("@PageName", def.Name);
                    insertCmd.Parameters.AddWithValue("@UrlPath", def.Path);
                    insertCmd.Parameters.AddWithValue("@IsDispatchEnabled", false);
                    await insertCmd.ExecuteNonQueryAsync();
                }
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanEditAsync(User, "/DispatchSetting_Master"))
            {
                TempData["DispatchError"] = "Permission denied.";
                return RedirectToPage();
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var transaction = con.BeginTransaction();
            try
            {
                foreach (var item in Settings)
                {
                    string updateSql = @"UPDATE tbldispatchsetting SET ""IsDispatchEnabled"" = @IsDispatchEnabled WHERE ""SettingId"" = @SettingId";
                    using var updateCmd = new NpgsqlCommand(updateSql, con, transaction);
                    updateCmd.Parameters.AddWithValue("@IsDispatchEnabled", item.IsDispatchEnabled);
                    updateCmd.Parameters.AddWithValue("@SettingId", item.SettingId);
                    await updateCmd.ExecuteNonQueryAsync();
                }
                transaction.Commit();
                TempData["DispatchSuccess"] = "Settings updated successfully!";
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                TempData["DispatchError"] = "Error saving settings: " + ex.Message;
            }

            return RedirectToPage();
        }
    }
}
