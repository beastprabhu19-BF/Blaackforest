
using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Models
{
    public class ModelCake
    {
        [Key]
        public int ModelId { get; set; }

        [Display(Name = "Model Code")]
        public string? ModelCode { get; set; }

        [Display(Name = "Model Name")]
        public string? ModelName { get; set; }

        [Display(Name = "Model Image Path")]
        public string? ModelImagePath { get; set; }

        [Display(Name = "Company Id")]
        public Guid? CompanyId { get; set; }


        [Display(Name = "Active Status")]
        public bool IsActive { get; set; } = true;

        // For file upload (not mapped to DB)
        [Display(Name = "Upload Image")]
        public IFormFile? ModelImage { get; set; }
    }
}
