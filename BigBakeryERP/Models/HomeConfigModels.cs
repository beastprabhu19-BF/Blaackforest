namespace BigBakeryERP.Models
{
    public class HomeConfig
    {
        public List<HomeSection> Sections { get; set; } = new();
        public List<BannerConfig> Banners { get; set; } = new();
    }

    public class HomeSection
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Title { get; set; }
        public bool IsVisible { get; set; }
        public int SortOrder { get; set; }
        public string Type { get; set; } // Carousel, Grid, Scroll, etc.
        public List<int> CategoryIds { get; set; } = new(); // For filtering specific categories
        public string ImageUrl { get; set; } // For Static Image sections
    }

    public class BannerConfig
    {
        public string ImageUrl { get; set; }
        public string LinkUrl { get; set; }
        public bool IsActive { get; set; }
        public int SortOrder { get; set; }
    }
}
