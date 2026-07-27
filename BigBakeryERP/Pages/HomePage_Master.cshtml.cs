using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting; // For IWebHostEnvironment
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class HomePage_MasterModel : PageModel
    {
        private readonly IWebHostEnvironment _environment;
        private readonly IConfiguration _configuration;

        public HomePage_MasterModel(IWebHostEnvironment environment, IConfiguration configuration)
        {
            _environment = environment;
            _configuration = configuration;
        }

        [BindProperty]
        public HomeConfig Config { get; set; }
        
        public List<Categorymaster> AllCategories { get; set; } = new();

        private string ConfigPath => Path.Combine(_environment.WebRootPath, "data", "home_config.json");

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        private void LoadCategories()
        {
            AllCategories = new List<Categorymaster>();
            try
            {
                var connectionString = _configuration.GetConnectionString("MainDb");
                using var con = new Npgsql.NpgsqlConnection(connectionString);
                con.Open();

                // Select only needed fields. Assuming table is 'tblcategory' as per DbContext
                // And column for name is 'Category' as per Model property
                using var cmd = new Npgsql.NpgsqlCommand("SELECT \"categoryid\", \"category\" FROM tblcategory WHERE \"CompanyId\" = @cmpId", con);
                cmd.Parameters.AddWithValue("@cmpId", GetCompanyId());

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    AllCategories.Add(new Categorymaster
                    {
                        Categoryid = reader.GetInt32(0),
                        Category = reader.IsDBNull(1) ? "" : reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                // Log or swallow safe for now
                Console.WriteLine($"Error loading categories: {ex.Message}");
            }
        }

        public void OnGet()
        {
            LoadCategories();
            LoadConfig();
        }

        public IActionResult OnPostSave()
        {
            // Clean up: Banners with empty ImageUrl usually mean accidental adds if not filled, but we'll save properly
            SaveConfig();
            
            // Reload to ensure View reflects saved state
            LoadCategories();
            LoadConfig(); 
            
            ViewData["Message"] = "Configuration saved successfully!";
            return Page();
        }

        public IActionResult OnPostAddBanner()
        {
            // Binding happens before handler execution, so Config has posted values.
            Config.Banners.Add(new BannerConfig { IsActive = true, SortOrder = Config.Banners.Count + 1 });
            
            ModelState.Clear(); 
            LoadCategories();
            return Page();
        }

        public IActionResult OnPostRemoveBanner(int index)
        {
            if (index >= 0 && index < Config.Banners.Count)
            {
                Config.Banners.RemoveAt(index);
            }
            ModelState.Clear();
            LoadCategories();
            return Page();
        }

        private void LoadConfig()
        {
            if (System.IO.File.Exists(ConfigPath))
            {
                var json = System.IO.File.ReadAllText(ConfigPath);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    Config = JsonSerializer.Deserialize<HomeConfig>(json);
                }
            }

            // Ensure Init
            if (Config == null) Config = new HomeConfig();
        }

        private void SaveConfig()
        {
            Config.Sections.Sort((x, y) => x.SortOrder.CompareTo(y.SortOrder));
            Config.Banners.Sort((x, y) => x.SortOrder.CompareTo(y.SortOrder));

            var json = JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true });
            
            var dir = Path.GetDirectoryName(ConfigPath);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            System.IO.File.WriteAllText(ConfigPath, json);
        }
    }
}
