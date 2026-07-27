using System;
using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Models
    {
        public class RackFormModel
        {
            public int RackId { get; set; }

            [Required(ErrorMessage = "Rack Name is required")]
            public string RackName { get; set; }

            [Required(ErrorMessage = "Select a Floor")]
            public int FloorId { get; set; }

            public Guid CompanyId { get; set; }
        }
    }

