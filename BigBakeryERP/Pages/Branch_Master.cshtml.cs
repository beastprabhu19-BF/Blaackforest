using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BCrypt.Net;
using System;
using System.Collections.Generic;
using NpgsqlTypes; // Added for NpgsqlDbType
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace
using System.Threading.Tasks; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class BranchMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BranchMasterModel> _logger;
        private readonly IPermissionService _permissionService; // Injected service

        public BranchMasterModel(IConfiguration configuration, ILogger<BranchMasterModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
        }

        [BindProperty]
        public BranchMaster Branch { get; set; }

        [BindProperty]
        public string UserName { get; set; } = string.Empty;

        [BindProperty]
        public string PasswordHash { get; set; } = string.Empty;

        public List<BranchMaster> BranchList { get; set; }

        public List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> ProductionList { get; set; } = new List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem>();
        public List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> IcingList { get; set; } = new List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem>();

        private async Task EnsureDatabaseSchema()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                string sql = @"
                    ALTER TABLE tblbranchmaster ADD COLUMN IF NOT EXISTS ""CreditLimitType"" VARCHAR(50);
                    ALTER TABLE tblbranchmaster ADD COLUMN IF NOT EXISTS ""CreditLimitValue"" NUMERIC(18,2) DEFAULT 0;
                ";
                using var cmd = new NpgsqlCommand(sql, con);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking/creating CreditLimit columns in tblbranchmaster");
            }
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Branch_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Check if user is tenant (User role) and deny access to master pages
            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            await EnsureDatabaseSchema();
            
            _logger.LogInformation("Branch master page loaded via GET.");
            LoadProductions();
            LoadIcings();
            LoadBranches();
            return Page();
        }

        private Guid GetCompanyId() { var companyIdClaim = User.FindFirst("CompanyId"); if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId)) return companyId; return Guid.Empty; }

        private void LoadBranches()
        {
            BranchList = new List<BranchMaster>();
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                _logger.LogInformation("Database connection opened for loading branches.");

                string query = @"SELECT b.""TenantId"", b.""CompanyId"", b.""BranchType"", b.""BranchName"", b.""BranchCode"", b.""SubDomain"",
                                b.""City"", b.""State"", b.""Country"", b.""MobileNo"", b.""Email"",
                                b.""Address"", b.""StoreName"", b.productionid, b.productionid2, b.productionid3, b.icingid, b.icingid2, b.icingid3, b.""FranchiseName"", b.""Pincode"",
                                b.""ProductionType"", b.""BranchArea"", b.""ContactName"", b.""LandLineNo"",
                                b.""GSTIN"", b.""Currency"", b.""FSSAINo"", b.""OrderFormOnlineSync"", b.""PrintAutoClose"",
                                b.""IsCreditLimit"", b.""CreditLimitType"", b.""CreditLimitValue"", b.""DispatchGoodsDirectly"", b.""OnlineBillFromPos"",
                                b.""CreatedAt"", b.""UpdatedAt"", u.""UserName"",
                                p.productionname as ProductionName, p2.productionname as ProductionName2, p3.productionname as ProductionName3,
                                i.icingname as IcingName, i2.icingname as IcingName2, i3.icingname as IcingName3
                                FROM tblbranchmaster b
                                LEFT JOIN tblproduction p ON b.productionid = p.productionid
                                LEFT JOIN tblproduction p2 ON b.productionid2 = p2.productionid
                                LEFT JOIN tblproduction p3 ON b.productionid3 = p3.productionid
                                LEFT JOIN tblicing i ON b.icingid = i.icingid
                                LEFT JOIN tblicing i2 ON b.icingid2 = i2.icingid
                                LEFT JOIN tblicing i3 ON b.icingid3 = i3.icingid
                                LEFT JOIN (
                                    SELECT DISTINCT ON (""TenantId"") ""TenantId"", ""UserName""
                                    FROM ""Users""
                                    WHERE ""EmployeeId"" IS NULL
                                    ORDER BY ""TenantId"", ""CreatedAt""
                                ) u ON b.""TenantId"" = u.""TenantId""
                                 WHERE b.""CompanyId"" = @CompanyId
                                 ORDER BY b.""CreatedAt"" DESC";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
                using var reader = cmd.ExecuteReader();
                _logger.LogInformation("Executed query to fetch branch list.");

                while (reader.Read())
                {
                    BranchList.Add(new BranchMaster
                    {
                        TenantId = reader["TenantId"] != DBNull.Value ? (Guid)reader["TenantId"] : Guid.Empty,
                        CompanyId = reader["CompanyId"] != DBNull.Value ? (Guid)reader["CompanyId"] : Guid.Empty,

                        BranchType = reader["BranchType"].ToString(),
                        BranchName = reader["BranchName"].ToString(),
                        BranchCode = reader["BranchCode"].ToString(),
                        SubDomain = reader["SubDomain"] != DBNull.Value ? reader["SubDomain"].ToString() : null,
                        City = reader["City"].ToString(),
                        State = reader["State"].ToString(),
                        Country = reader["Country"].ToString(),
                        MobileNo = reader["MobileNo"].ToString(),
                        Email = reader["Email"].ToString(),
                        
                        Address = reader["Address"].ToString(),
                        StoreName = reader["StoreName"].ToString(),
                        ProductionId = reader["productionid"] != DBNull.Value ? (Guid)reader["productionid"] : (Guid?)null,
                        ProductionId2 = reader["productionid2"] != DBNull.Value ? (Guid)reader["productionid2"] : (Guid?)null,
                        ProductionId3 = reader["productionid3"] != DBNull.Value ? (Guid)reader["productionid3"] : (Guid?)null,
                        IcingId = reader["icingid"] != DBNull.Value ? (Guid)reader["icingid"] : (Guid?)null,
                        IcingId2 = reader["icingid2"] != DBNull.Value ? (Guid)reader["icingid2"] : (Guid?)null,
                        IcingId3 = reader["icingid3"] != DBNull.Value ? (Guid)reader["icingid3"] : (Guid?)null,
                        FranchiseName = reader["FranchiseName"].ToString(),
                        Pincode = reader["Pincode"].ToString(),
                        ProductionType = reader["ProductionType"].ToString(),
                        BranchArea = reader["BranchArea"].ToString(),
                        ContactName = reader["ContactName"].ToString(),
                        LandLineNo = reader["LandLineNo"].ToString(),
                        GSTIN = reader["GSTIN"].ToString(),
                        Currency = reader["Currency"].ToString(),
                        FSSAINo = reader["FSSAINo"].ToString(),
                        OrderFormOnlineSync = reader["OrderFormOnlineSync"] != DBNull.Value ? (reader["OrderFormOnlineSync"] is bool b1 ? (b1 ? "Yes" : "No") : (reader["OrderFormOnlineSync"].ToString() == "True" || reader["OrderFormOnlineSync"].ToString() == "Yes" ? "Yes" : "No")) : "No",
                        PrintAutoClose = reader["PrintAutoClose"] != DBNull.Value ? (reader["PrintAutoClose"] is bool b2 ? (b2 ? "Yes" : "No") : (reader["PrintAutoClose"].ToString() == "True" || reader["PrintAutoClose"].ToString() == "Yes" ? "Yes" : "No")) : "No",
                        IsCreditLimit = reader["IsCreditLimit"] != DBNull.Value ? (reader["IsCreditLimit"] is bool b3 ? b3 : (reader["IsCreditLimit"].ToString() == "True" || reader["IsCreditLimit"].ToString() == "Yes")) : false,
                        CreditLimitType = reader["CreditLimitType"] != DBNull.Value ? reader["CreditLimitType"].ToString() : null,
                        CreditLimitValue = reader["CreditLimitValue"] != DBNull.Value ? Convert.ToDecimal(reader["CreditLimitValue"]) : (decimal?)null,
                        DispatchGoodsDirectly = reader["DispatchGoodsDirectly"] != DBNull.Value ? (reader["DispatchGoodsDirectly"] is bool b4 ? (b4 ? "Yes" : "No") : (reader["DispatchGoodsDirectly"].ToString() == "True" || reader["DispatchGoodsDirectly"].ToString() == "Yes" ? "Yes" : "No")) : "No",
                        OnlineBillFromPos = reader["OnlineBillFromPos"] != DBNull.Value ? (reader["OnlineBillFromPos"] is bool b5 ? (b5 ? "Yes" : "No") : (reader["OnlineBillFromPos"].ToString() == "True" || reader["OnlineBillFromPos"].ToString() == "Yes" ? "Yes" : "No")) : "No",

                        CreatedAt = Convert.ToDateTime(reader["CreatedAt"]),
                        UpdatedAt = reader["UpdatedAt"] != DBNull.Value ? Convert.ToDateTime(reader["UpdatedAt"]) : (DateTime?)null,
                        UserName = reader["UserName"] != DBNull.Value ? reader["UserName"].ToString() : "",
                        ProductionName = reader.IsDBNull(reader.GetOrdinal("ProductionName")) ? "" : reader.GetString(reader.GetOrdinal("ProductionName")),
                        ProductionName2 = reader.IsDBNull(reader.GetOrdinal("ProductionName2")) ? "" : reader.GetString(reader.GetOrdinal("ProductionName2")),
                        ProductionName3 = reader.IsDBNull(reader.GetOrdinal("ProductionName3")) ? "" : reader.GetString(reader.GetOrdinal("ProductionName3")),
                        IcingName = reader.IsDBNull(reader.GetOrdinal("IcingName")) ? "" : reader.GetString(reader.GetOrdinal("IcingName")),
                        IcingName2 = reader.IsDBNull(reader.GetOrdinal("IcingName2")) ? "" : reader.GetString(reader.GetOrdinal("IcingName2")),
                        IcingName3 = reader.IsDBNull(reader.GetOrdinal("IcingName3")) ? "" : reader.GetString(reader.GetOrdinal("IcingName3"))
                    });
                }

                _logger.LogInformation($"Loaded {BranchList.Count} branches from database.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches.");
            }
        }

        private void LoadProductions()
        {
            ProductionList = new List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem>();
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                con.Open();

                string query = @"SELECT productionid, productionname 
                                FROM tblproduction 
                                WHERE companyid = @CompanyId 
                                ORDER BY productionname";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    ProductionList.Add(new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }

                _logger.LogInformation($"Loaded {ProductionList.Count} productions for dropdown.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading productions.");
            }
        }

        private void LoadIcings()
        {
            IcingList = new List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem>();
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                con.Open();

                string query = @"SELECT icingid, icingname 
                                FROM tblicing 
                                WHERE companyid = @CompanyId 
                                ORDER BY icingname";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    IcingList.Add(new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }

                _logger.LogInformation($"Loaded {IcingList.Count} icings for dropdown.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading icings.");
            }
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            // Check Permissions
            if (Branch.TenantId != Guid.Empty)
            {
                if (!await _permissionService.CanEditAsync(User, "/Branch_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit branches.";
                    return RedirectToPage("/Branch_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Branch_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add branches.";
                    return RedirectToPage("/Branch_Master");
                }
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                _logger.LogInformation("Database connection opened for saving branch.");

                var companyId = GetCompanyId();
                _logger.LogInformation($"CompanyId used: {companyId}");

                if (Branch.ProductionId.HasValue)
                {
                    // Fetch StoreId from ProductionId
                    string fetchStoreIdQuery = "SELECT storeid FROM tblproduction WHERE productionid = @ProductionId";
                    using var cmdStore = new NpgsqlCommand(fetchStoreIdQuery, con);
                    cmdStore.Parameters.AddWithValue("@ProductionId", Branch.ProductionId.Value);
                    var storeIdResult = await cmdStore.ExecuteScalarAsync();
                    if (storeIdResult != null && storeIdResult != DBNull.Value)
                    {
                        Branch.StoreId = (Guid)storeIdResult;
                    }
                }
                
                if (Branch.TenantId == Guid.Empty)
                {
                    // INSERT MODE
                    var tenantId = Guid.NewGuid();
                    var userId = Guid.NewGuid();

                    // Insert branch
                    string insertBranchQuery = @"
                        INSERT INTO tblbranchmaster (
                            ""TenantId"", ""CompanyId"", ""BranchType"", ""BranchName"", ""BranchCode"", ""SubDomain"",
                            ""Country"", ""State"", ""City"", ""Address"", ""Email"", ""StoreName"", ""FranchiseName"", ""Pincode"",
                            ""ProductionType"", ""BranchArea"", ""ContactName"", ""MobileNo"", ""LandLineNo"",
                            ""GSTIN"", ""Currency"", ""FSSAINo"", ""OrderFormOnlineSync"", ""PrintAutoClose"",
                            ""IsCreditLimit"", ""CreditLimitType"", ""CreditLimitValue"", ""DispatchGoodsDirectly"", ""OnlineBillFromPos"", productionid, productionid2, productionid3, icingid, icingid2, icingid3, storeid, ""CreatedAt""
                        )
                        VALUES (
                            @TenantId, @CompanyId, @BranchType, @BranchName, @BranchCode, @SubDomain,
                            @Country, @State, @City, @Address, @Email, @StoreName, @FranchiseName, @Pincode,
                            @ProductionType, @BranchArea, @ContactName, @MobileNo, @LandLineNo,
                            @GSTIN, @Currency, @FSSAINo, @OrderFormOnlineSync, @PrintAutoClose,
                            @IsCreditLimit, @CreditLimitType, @CreditLimitValue, @DispatchGoodsDirectly, @OnlineBillFromPos, @ProductionId, @ProductionId2, @ProductionId3, @IcingId, @IcingId2, @IcingId3, @StoreId, @CreatedAt
                        )";

                    using var cmdBranch = new NpgsqlCommand(insertBranchQuery, con);
                    cmdBranch.Parameters.AddWithValue("@TenantId", tenantId);
                    cmdBranch.Parameters.AddWithValue("@CompanyId", companyId);
                    cmdBranch.Parameters.AddWithValue("@BranchType", (object?)Branch.BranchType ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@BranchName", (object?)Branch.BranchName ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@BranchCode", (object?)Branch.BranchCode ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@SubDomain", (object?)Branch.SubDomain ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Country", (object?)Branch.Country ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@State", (object?)Branch.State ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@City", (object?)Branch.City ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Address", (object?)Branch.Address ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Email", (object?)Branch.Email ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@StoreName", (object?)Branch.StoreName ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@FranchiseName", (object?)Branch.FranchiseName ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Pincode", (object?)Branch.Pincode ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@ProductionType", (object?)Branch.ProductionType ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@BranchArea", (object?)Branch.BranchArea ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@ContactName", (object?)Branch.ContactName ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@MobileNo", (object?)Branch.MobileNo ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@LandLineNo", (object?)Branch.LandLineNo ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@GSTIN", (object?)Branch.GSTIN ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Currency", (object?)Branch.Currency ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@FSSAINo", (object?)Branch.FSSAINo ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@OrderFormOnlineSync", Branch.OrderFormOnlineSync == "Yes");
                    cmdBranch.Parameters.AddWithValue("@PrintAutoClose", Branch.PrintAutoClose == "Yes");
                    cmdBranch.Parameters.AddWithValue("@IsCreditLimit", Branch.IsCreditLimit);
                    cmdBranch.Parameters.AddWithValue("@CreditLimitType", (object?)Branch.CreditLimitType ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@CreditLimitValue", (object?)Branch.CreditLimitValue ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@DispatchGoodsDirectly", Branch.DispatchGoodsDirectly == "Yes");
                    cmdBranch.Parameters.AddWithValue("@OnlineBillFromPos", Branch.OnlineBillFromPos == "Yes");
                    cmdBranch.Parameters.AddWithValue("@ProductionId", Branch.ProductionId.HasValue ? (object)Branch.ProductionId.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@ProductionId2", Branch.ProductionId2.HasValue ? (object)Branch.ProductionId2.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@ProductionId3", Branch.ProductionId3.HasValue ? (object)Branch.ProductionId3.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@IcingId", Branch.IcingId.HasValue ? (object)Branch.IcingId.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@IcingId2", Branch.IcingId2.HasValue ? (object)Branch.IcingId2.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@IcingId3", Branch.IcingId3.HasValue ? (object)Branch.IcingId3.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@StoreId", Branch.StoreId.HasValue ? (object)Branch.StoreId.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@CreatedAt", DateTime.UtcNow);

                    await cmdBranch.ExecuteNonQueryAsync();

                    // Insert user with role 'User'
                    string insertUserQuery = @"
                        INSERT INTO ""Users"" (
                            ""UserId"", ""UserName"", ""Email"", ""PasswordHash"", ""Role"", ""CreatedAt"",
                            ""TenantId"", ""CompanyId"", ""EmployeeId""
                        )
                        VALUES (
                            @UserId, @UserName, @Email, @PasswordHash, 'User', @CreatedAt,
                            @TenantId, @CompanyId, NULL
                        )";

                    using var cmdUser = new NpgsqlCommand(insertUserQuery, con);
                    cmdUser.Parameters.AddWithValue("@UserId", userId);
                    cmdUser.Parameters.AddWithValue("@UserName", (object?)UserName ?? DBNull.Value);
                    cmdUser.Parameters.AddWithValue("@Email", (object?)Branch.Email ?? DBNull.Value);
                    cmdUser.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(string.IsNullOrEmpty(PasswordHash) ? "" : PasswordHash));
                    cmdUser.Parameters.AddWithValue("@CreatedAt", DateTime.UtcNow);
                    cmdUser.Parameters.AddWithValue("@TenantId", tenantId);
                    cmdUser.Parameters.AddWithValue("@CompanyId", companyId);

                    await cmdUser.ExecuteNonQueryAsync();

                    _logger.LogInformation($"Branch added successfully with TenantId: {tenantId}");
                    TempData["SuccessMessage"] = "Branch created successfully!";
                }
                else
                {
                    // UPDATE MODE
                    string updateBranchQuery = @"
                        UPDATE tblbranchmaster SET
                            ""CompanyId"" = @CompanyId,
                            ""BranchType"" = @BranchType,
                            ""BranchName"" = @BranchName,
                            ""BranchCode"" = @BranchCode,
                            ""SubDomain"" = @SubDomain,
                            ""Country"" = @Country,
                            ""State"" = @State,
                            ""City"" = @City,
                            ""Address"" = @Address,
                            ""Email"" = @Email,
                            ""StoreName"" = @StoreName,
                            ""FranchiseName"" = @FranchiseName,
                            ""Pincode"" = @Pincode,
                            ""ProductionType"" = @ProductionType,
                            ""BranchArea"" = @BranchArea,
                            ""ContactName"" = @ContactName,
                            ""MobileNo"" = @MobileNo,
                            ""LandLineNo"" = @LandLineNo,
                            ""GSTIN"" = @GSTIN,
                            ""Currency"" = @Currency,
                            ""FSSAINo"" = @FSSAINo,
                            ""OrderFormOnlineSync"" = @OrderFormOnlineSync,
                            ""PrintAutoClose"" = @PrintAutoClose,
                            ""IsCreditLimit"" = @IsCreditLimit,
                            ""CreditLimitType"" = @CreditLimitType,
                            ""CreditLimitValue"" = @CreditLimitValue,
                            ""DispatchGoodsDirectly"" = @DispatchGoodsDirectly,
                            ""OnlineBillFromPos"" = @OnlineBillFromPos,
                            productionid = @ProductionId,
                            productionid2 = @ProductionId2,
                            productionid3 = @ProductionId3,
                            icingid = @IcingId,
                            icingid2 = @IcingId2,
                            icingid3 = @IcingId3,
                            storeid = @StoreId,
                            ""UpdatedAt"" = @UpdatedAt
                        WHERE ""TenantId"" = @TenantId";

                    using var cmdBranch = new NpgsqlCommand(updateBranchQuery, con);
                    cmdBranch.Parameters.AddWithValue("@TenantId", Branch.TenantId);
                    cmdBranch.Parameters.AddWithValue("@CompanyId", companyId);
                    cmdBranch.Parameters.AddWithValue("@BranchType", (object?)Branch.BranchType ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@BranchName", (object?)Branch.BranchName ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@BranchCode", (object?)Branch.BranchCode ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@SubDomain", (object?)Branch.SubDomain ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Country", (object?)Branch.Country ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@State", (object?)Branch.State ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@City", (object?)Branch.City ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Address", (object?)Branch.Address ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Email", (object?)Branch.Email ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@StoreName", (object?)Branch.StoreName ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@FranchiseName", (object?)Branch.FranchiseName ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Pincode", (object?)Branch.Pincode ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@ProductionType", (object?)Branch.ProductionType ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@BranchArea", (object?)Branch.BranchArea ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@ContactName", (object?)Branch.ContactName ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@MobileNo", (object?)Branch.MobileNo ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@LandLineNo", (object?)Branch.LandLineNo ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@GSTIN", (object?)Branch.GSTIN ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@Currency", (object?)Branch.Currency ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@FSSAINo", (object?)Branch.FSSAINo ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@OrderFormOnlineSync", Branch.OrderFormOnlineSync == "Yes");
                    cmdBranch.Parameters.AddWithValue("@PrintAutoClose", Branch.PrintAutoClose == "Yes");
                    cmdBranch.Parameters.AddWithValue("@IsCreditLimit", Branch.IsCreditLimit);
                    cmdBranch.Parameters.AddWithValue("@CreditLimitType", (object?)Branch.CreditLimitType ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@CreditLimitValue", (object?)Branch.CreditLimitValue ?? DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@DispatchGoodsDirectly", Branch.DispatchGoodsDirectly == "Yes");
                    cmdBranch.Parameters.AddWithValue("@OnlineBillFromPos", Branch.OnlineBillFromPos == "Yes");
                    cmdBranch.Parameters.AddWithValue("@ProductionId", Branch.ProductionId.HasValue ? (object)Branch.ProductionId.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@ProductionId2", Branch.ProductionId2.HasValue ? (object)Branch.ProductionId2.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@ProductionId3", Branch.ProductionId3.HasValue ? (object)Branch.ProductionId3.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@IcingId", Branch.IcingId.HasValue ? (object)Branch.IcingId.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@IcingId2", Branch.IcingId2.HasValue ? (object)Branch.IcingId2.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@IcingId3", Branch.IcingId3.HasValue ? (object)Branch.IcingId3.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@StoreId", Branch.StoreId.HasValue ? (object)Branch.StoreId.Value : DBNull.Value);
                    cmdBranch.Parameters.AddWithValue("@UpdatedAt", DateTime.UtcNow);

                    await cmdBranch.ExecuteNonQueryAsync();

                    // Update user if username or password provided
                    if (!string.IsNullOrEmpty(UserName) || !string.IsNullOrEmpty(PasswordHash))
                    {
                        string updateUserQuery = @"
                            UPDATE ""Users"" SET
                                ""UserName"" = COALESCE(@UserName, ""UserName""),
                                ""Email"" = COALESCE(@Email, ""Email""),
                                ""PasswordHash"" = COALESCE(@PasswordHash, ""PasswordHash"")
                            WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";

                        using var cmdUser = new NpgsqlCommand(updateUserQuery, con);
                        cmdUser.Parameters.AddWithValue("@UserName", !string.IsNullOrEmpty(UserName) ? (object)UserName : DBNull.Value);
                        cmdUser.Parameters.AddWithValue("@Email", (object?)Branch.Email ?? DBNull.Value);
                        cmdUser.Parameters.AddWithValue("@PasswordHash", !string.IsNullOrEmpty(PasswordHash) ? (object)BCrypt.Net.BCrypt.HashPassword(PasswordHash) : DBNull.Value);
                        cmdUser.Parameters.AddWithValue("@TenantId", Branch.TenantId);
                        cmdUser.Parameters.AddWithValue("@CompanyId", companyId);

                        await cmdUser.ExecuteNonQueryAsync();
                    }

                    _logger.LogInformation($"Branch updated successfully with TenantId: {Branch.TenantId}");
                    TempData["SuccessMessage"] = "Branch updated successfully!";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving branch.");
                TempData["ErrorMessage"] = "Error saving branch!";
            }

            return RedirectToPage("/Branch_Master");
        }



        public async Task<IActionResult> OnPostDeleteAsync(string tenantId)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Branch_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete branches.";
                return RedirectToPage("/Branch_Master");
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                _logger.LogInformation("Database connection opened for deleting branch.");

                var companyId = GetCompanyId();
                var tenantGuid = Guid.Parse(tenantId);
                _logger.LogInformation($"Deleting branch with TenantId: {tenantId}, CompanyId: {companyId}");

                // Delete user first (foreign key constraint)
                string deleteUserQuery = @"DELETE FROM ""Users"" WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                using var cmdUser = new NpgsqlCommand(deleteUserQuery, con);
                cmdUser.Parameters.AddWithValue("@TenantId", tenantGuid);
                cmdUser.Parameters.AddWithValue("@CompanyId", companyId);
                await cmdUser.ExecuteNonQueryAsync();

                // Delete branch
                string deleteBranchQuery = @"DELETE FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                using var cmdBranch = new NpgsqlCommand(deleteBranchQuery, con);
                cmdBranch.Parameters.AddWithValue("@TenantId", tenantGuid);
                await cmdBranch.ExecuteNonQueryAsync();

                _logger.LogInformation("Branch deleted successfully.");
                TempData["SuccessMessage"] = "Branch deleted successfully!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting branch.");
                TempData["ErrorMessage"] = "Error deleting branch!";
            }

            return RedirectToPage("/Branch_Master");
        }


    }
}