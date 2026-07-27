using System;
using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Models
{
    public class BranchMaster
    {
        public Guid TenantId { get; set; }          // UUID for the branch
        public Guid CompanyId { get; set; }         // UUID of the company
        public string BranchType { get; set; }      // Own Branch / Franchise / Partner
        public string BranchName { get; set; }
        public string BranchCode { get; set; }
        public string SubDomain { get; set; }
        public string Country { get; set; }
        public string State { get; set; }
        public string City { get; set; }
        public string Address { get; set; }
        public string Email { get; set; }
        public Guid? StoreId { get; set; }           // optional - link to store
        public string? StoreName { get; set; }       // optional
        public Guid? ProductionId { get; set; }      // optional - link to production
        public string? ProductionName { get; set; }  // optional - for display
        public Guid? ProductionId2 { get; set; }     // optional - link to production 2
        public string? ProductionName2 { get; set; } // optional - for display
        public Guid? ProductionId3 { get; set; }     // optional - link to production 3
        public string? ProductionName3 { get; set; } // optional - for display
        public Guid? IcingId { get; set; }           // optional - link to icing
        public string? IcingName { get; set; }       // optional - for display
        public Guid? IcingId2 { get; set; }          // optional - link to icing 2
        public string? IcingName2 { get; set; }      // optional - for display
        public Guid? IcingId3 { get; set; }          // optional - link to icing 3
        public string? IcingName3 { get; set; }      // optional - for display
        public string? FranchiseName { get; set; }   // optional
        public string Pincode { get; set; }
        public string ProductionType { get; set; }  // All / Manufacturing / Service
        public string? BranchArea { get; set; }      // optional
        public string ContactName { get; set; }
        public string MobileNo { get; set; }
        public string? LandLineNo { get; set; }      // optional
        public string? GSTIN { get; set; }           // optional
        public string Currency { get; set; }        // Yes / No
        public string? FSSAINo { get; set; }         // optional
        public string OrderFormOnlineSync { get; set; }   // Yes / No
        public string PrintAutoClose { get; set; }        // Yes / No
        public bool IsCreditLimit { get; set; }
        public string? CreditLimitType { get; set; }      // Days / Amount
        public decimal? CreditLimitValue { get; set; }    // The limit value
        public string DispatchGoodsDirectly { get; set; } // Yes / No
        public string OnlineBillFromPos { get; set; }     // Yes / No

        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public string? UserName { get; set; } // Added for display/edit purposes
    }
}
