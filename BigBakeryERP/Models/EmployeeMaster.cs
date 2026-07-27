using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    public class EmployeeMaster
    {
        [Key]
        public Guid EmployeeId { get; set; }

        [Required]
        [StringLength(50)]
        public string? EmployeeCode { get; set; }

        [Required]
        [StringLength(100)]
        public string? EmployeeName { get; set; }

        [StringLength(20)]
        public string? MobileNo { get; set; }

        [StringLength(100)]
        public string? Email { get; set; }

        [StringLength(100)]
        public string? Designation { get; set; }

        [StringLength(100)]
        public string? Department { get; set; }

        [StringLength(255)]
        public string? WorkAddress { get; set; }

        [StringLength(20)]
        public string? WorkPhone { get; set; }

        [StringLength(20)]
        public string? WorkMobile { get; set; }

        [StringLength(100)]
        public string? WorkEmail { get; set; }

        [StringLength(100)]
        public string? UserName { get; set; }

        [StringLength(100)]
        public string? Unit { get; set; }

        [StringLength(100)]
        public string? JobPosition { get; set; }

        [StringLength(100)]
        public string? EmploymentType { get; set; }

        [StringLength(100)]
        public string? CompanyLocation { get; set; }

        public Guid CompanyId { get; set; }
        public Guid BranchId { get; set; }
        public Guid TenantId { get; set; }

        [NotMapped]
        public string? RoleName { get; set; }

        [StringLength(255)]
        public string? PasswordHash { get; set; }

        public DateTime? DateOfJoining { get; set; }

        public bool IsActive { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }

        [ForeignKey("CompanyId")]
        public CompanyMaster? Company { get; set; }

        [ForeignKey("BranchId")]
        public BranchMaster? Branch { get; set; }

        [ForeignKey("TenantId")]
        public BranchMaster? Tenant { get; set; }
    }
}
