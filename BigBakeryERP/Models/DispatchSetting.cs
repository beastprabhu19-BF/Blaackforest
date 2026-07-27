using System;

namespace BigBakeryERP.Models
{
    public class DispatchSetting
    {
        public Guid SettingId { get; set; }
        public Guid CompanyId { get; set; }
        public string PageName { get; set; }
        public string UrlPath { get; set; }
        public bool IsDispatchEnabled { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
