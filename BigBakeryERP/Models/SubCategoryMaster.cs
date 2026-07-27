using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    public class SubCategory
    {
        public int SubCategoryId { get; set; }           // Primary Key
        public Guid CompanyId { get; set; }              // Tenant Id
        public int CategoryId { get; set; }             // Foreign Key to Category
        public string SubCategoryName { get; set; } = default!;  // Subcategory name
        public bool IsActive { get; set; } = true;     // Active flag
    }
}
