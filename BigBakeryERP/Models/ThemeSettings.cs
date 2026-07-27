using System;

namespace BigBakeryERP.Models
{
    public class ThemeSettings
    {
        public Guid ThemeId { get; set; }
        public Guid CompanyId { get; set; }
        public string SidebarBgColor { get; set; } = "#364150"; // Default Metronic Dark
        public string SidebarTextColor { get; set; } = "#b4bcc8";
        public string SidebarHoverColor { get; set; } = "#2c3542";
        public string SidebarActiveColor { get; set; } = "#364150";
        public bool IsActive { get; set; } = true;
    }
}
