namespace BigBakeryERP.Models
{
    public class ModelScreen
    {
        public int ScreenId { get; set; }
        public string ScreenName { get; set; } = string.Empty;
        public string ScreenCode { get; set; } = string.Empty;
        public string UrlPath { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
        public DateTime CreatedDate { get; set; }
    }
}
