
using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Models
{
    public class SubCompany
    {
        [Key]
        public int SubCompanyId { get; set; }

        [StringLength(100)]
        public string CompanyName { get; set; }

        [StringLength(20)]
        public string MobileNo { get; set; }

        [StringLength(20)]
        public string CustomerCareNo { get; set; }

        [StringLength(20)]
        public string GstinNo { get; set; }

        

        [StringLength(50)]
        public string City { get; set; }

        [StringLength(100)]
        public string Email { get; set; }

        [StringLength(100)]
        public string Website { get; set; }

        [StringLength(100)]
        public string SocialMedia { get; set; }

        [StringLength(100)]
        public string Area { get; set; }

        [StringLength(200)]
        public string Address { get; set; }

        [StringLength(10)]
        public string Pincode { get; set; }

        public string AboutUs { get; set; }

        public string UserName { get; set; }
        public string Password { get; set; }


        public string LogoPath { get; set; }
        public Guid TenantId { get; set; }
        public bool IsTrial { get; set; }
        public DateTime? TrialEndDate { get; set; }
        public bool IsSuperAdmin { get; set; }
        public bool IsActive { get; set; } = false;

        public string Plan { get; set; }
        public DateTime? ExpiryDate { get; set; }
        public string ConfirmPassword { get; set; }
    }
}
