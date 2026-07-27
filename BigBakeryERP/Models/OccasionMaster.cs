using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tbloccasion")] // Table name
    public class OccasionMaster
    {
        public int OccasionId { get; set; }
        public string OccasionName { get; set; }
        public bool IsActive { get; set; }
        public Guid CompanyId { get; set; }
    }
}

