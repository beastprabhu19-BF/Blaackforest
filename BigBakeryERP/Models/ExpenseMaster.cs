using System;

namespace BigBakeryERP.Models
{
    public class ExpenseMaster
    {
        public int eid { get; set; }
        public string expense { get; set; }
        public Guid CompanyId { get; set; }
    }
}
