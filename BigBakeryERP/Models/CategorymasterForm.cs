using Microsoft.AspNetCore.Http;

namespace BigBakeryERP.Api.Models
{
    // This class represents the data coming from the form.
    // It is separate from the database model to avoid validation issues.
    public class CategorymasterForm
    {
        public int Categoryid { get; set; }
        public string? CategoryCode { get; set; }
        public string? Category { get; set; }
        public string? PrintCategory { get; set; }
        public string? CatType { get; set; }
        public string? ProductionType { get; set; }
        public int? PrinterId { get; set; }

        // Checkbox properties
        public bool RequestCheck { get; set; }
        public bool PoductionCheck { get; set; }
        public bool ManualGrnCheck { get; set; }
        public bool IsActiveCheck { get; set; } = true;

        // File Upload
        public IFormFile? ImageUpload { get; set; }

        // This property is not on the form, but we need it to show the current image on edit
        public string? ExistingImagePath { get; set; }
    }
}
