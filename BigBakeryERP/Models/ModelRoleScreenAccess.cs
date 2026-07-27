namespace BigBakeryERP.Models
{
    public class ModelRoleScreenAccess
    {
        public int RoleId { get; set; }
        public int ScreenId { get; set; }
        public bool CanView { get; set; }
        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }
        public DateTime ModifiedDate { get; set; }
        
        // For display purposes
        public string? ScreenName { get; set; }
        public string? UrlPath { get; set; }
        public string? ScreenCode { get; set; }

        public string? Category { get; set; }
        public string? DisplayName { get; set; }
    }
}
