using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class FranchiseLedgerReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<FranchiseLedgerReportModel> _logger;

        public FranchiseLedgerReportModel(IConfiguration configuration, ITenantAccessor tenantAccessor, ILogger<FranchiseLedgerReportModel> logger)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _tenantAccessor = tenantAccessor;
            _logger = logger;
        }

        public List<BranchDropdownModel> Branches { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        public Guid? BranchTenantId { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime? FromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime? ToDate { get; set; }

        public decimal OpeningBalance { get; set; } = 0;
        public decimal TotalDebit { get; set; } = 0;
        public decimal TotalCredit { get; set; } = 0;
        public decimal ClosingBalance { get; set; } = 0;

        public List<LedgerEntry> LedgerEntries { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            if (!FromDate.HasValue) FromDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            if (!ToDate.HasValue) ToDate = DateTime.Today;

            await LoadBranchesAsync();

            if (BranchTenantId.HasValue && BranchTenantId != Guid.Empty)
            {
                await LoadLedgerAsync();
            }

            return Page();
        }

        private async Task LoadBranchesAsync()
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql = @"
                    SELECT ""TenantId"", ""BranchName"" 
                    FROM public.tblbranchmaster 
                    WHERE ""CompanyId"" = @cid 
                    ORDER BY ""BranchName""";

                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@cid", companyId);

                using var rdr = await cmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    Branches.Add(new BranchDropdownModel
                    {
                        TenantId = rdr.GetGuid(0),
                        BranchName = rdr.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches");
            }
        }

        private async Task LoadLedgerAsync()
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Calculate Opening Balance
                string opSql = @"
                    SELECT 
                        COALESCE((SELECT SUM(amount) FROM public.tblfranchisebill WHERE branch_tenant_id = @bid AND company_id = @cid AND bill_date < @from AND status = 'Active'), 0) AS OpDebit,
                        COALESCE((SELECT SUM(paid_amount + close_discount) FROM public.tblfranchise_receipt WHERE branch_tenant_id = @bid AND ""CompanyId"" = @cid AND receipt_date < @from), 0) AS OpCredit
                ";
                using (var cmdOp = new NpgsqlCommand(opSql, con))
                {
                    cmdOp.Parameters.AddWithValue("@bid", BranchTenantId.Value);
                    cmdOp.Parameters.AddWithValue("@cid", companyId);
                    cmdOp.Parameters.AddWithValue("@from", FromDate.Value.Date);

                    using var rdrOp = await cmdOp.ExecuteReaderAsync();
                    if (await rdrOp.ReadAsync())
                    {
                        decimal opDebit = rdrOp.GetDecimal(0);
                        decimal opCredit = rdrOp.GetDecimal(1);
                        OpeningBalance = opDebit - opCredit;
                    }
                }

                // 2. Fetch Transactions
                string transSql = @"
                    SELECT 
                        bill_date AS TransDate,
                        'Bill' AS TransType,
                        bill_no AS DocNo,
                        amount AS Debit,
                        0 AS Credit,
                        '' AS Remarks
                    FROM public.tblfranchisebill
                    WHERE branch_tenant_id = @bid 
                      AND company_id = @cid 
                      AND status = 'Active' 
                      AND bill_date >= @from 
                      AND bill_date <= @to

                    UNION ALL

                    SELECT 
                        receipt_date AS TransDate,
                        'Receipt' AS TransType,
                        receipt_no AS DocNo,
                        0 AS Debit,
                        (paid_amount + close_discount) AS Credit,
                        COALESCE(remarks, '') AS Remarks
                    FROM public.tblfranchise_receipt
                    WHERE branch_tenant_id = @bid 
                      AND ""CompanyId"" = @cid 
                      AND receipt_date >= @from 
                      AND receipt_date <= @to

                    ORDER BY TransDate ASC, TransType ASC, DocNo ASC;
                ";

                using (var cmdTrans = new NpgsqlCommand(transSql, con))
                {
                    cmdTrans.Parameters.AddWithValue("@bid", BranchTenantId.Value);
                    cmdTrans.Parameters.AddWithValue("@cid", companyId);
                    cmdTrans.Parameters.AddWithValue("@from", FromDate.Value.Date);
                    cmdTrans.Parameters.AddWithValue("@to", ToDate.Value.Date);

                    using var rdrTrans = await cmdTrans.ExecuteReaderAsync();
                    
                    decimal runningBalance = OpeningBalance;
                    
                    while (await rdrTrans.ReadAsync())
                    {
                        var entry = new LedgerEntry
                        {
                            TransDate = rdrTrans.GetDateTime(0),
                            TransType = rdrTrans.GetString(1),
                            DocNo = rdrTrans.GetString(2),
                            Debit = rdrTrans.GetDecimal(3),
                            Credit = rdrTrans.GetDecimal(4),
                            Remarks = rdrTrans.GetString(5)
                        };

                        runningBalance += entry.Debit;
                        runningBalance -= entry.Credit;
                        entry.RunningBalance = runningBalance;

                        TotalDebit += entry.Debit;
                        TotalCredit += entry.Credit;

                        LedgerEntries.Add(entry);
                    }

                    ClosingBalance = runningBalance;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading franchise ledger");
            }
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        public class LedgerEntry
        {
            public DateTime TransDate { get; set; }
            public string TransType { get; set; } = "";
            public string DocNo { get; set; } = "";
            public decimal Debit { get; set; }
            public decimal Credit { get; set; }
            public decimal RunningBalance { get; set; }
            public string Remarks { get; set; } = "";
        }
    }
}
