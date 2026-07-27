using System;

namespace BigBakeryERP.Models
{
    public class ExpenseEntry
    {
        public int id { get; set; } // New Primary Key
        public int eid { get; set; } // Foreign Key to ExpenseMaster
        public DateTime date { get; set; }
        public string? expense { get; set; }
        public decimal amount { get; set; }
        public string? description { get; set; }
        public Guid TenantId { get; set; }
        public Guid CompanyId { get; set; }
    }
}
