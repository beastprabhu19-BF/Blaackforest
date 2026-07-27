using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using BigBakeryERP.Models;

namespace BigBakeryERP.Api.Models
{
    public class User
    {
        [Key]
        public Guid UserId { get; set; } = Guid.NewGuid();

        [Required]
        public string UserName { get; set; }

        [Required]
        public string Email { get; set; }

        [Required]
        public string PasswordHash { get; set; }

        public string? Role { get; set; } = "User";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Link to company
        [ForeignKey("Company")]
        public Guid CompanyId { get; set; }

        public CompanyMaster Company { get; set; }

        [ForeignKey("BranchMaster")]
        public Guid? TenantId { get; set; }

        public BranchMaster? Tenant { get; set; }

        public string? EmpRoleId { get; set; }
    }
}
