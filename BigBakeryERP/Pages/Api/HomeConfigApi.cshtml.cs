using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace BigBakeryERP.Pages.Api
{
    // Usage: /Api/HomeConfigApi
    [IgnoreAntiforgeryToken]
    public class HomeConfigApiModel : PageModel
    {
        private readonly IWebHostEnvironment _environment;

        public HomeConfigApiModel(IWebHostEnvironment environment)
        {
            _environment = environment;
        }

        public IActionResult OnGet()
        {
            var path = Path.Combine(_environment.WebRootPath, "data", "home_config.json");
            if (System.IO.File.Exists(path))
            {
                var json = System.IO.File.ReadAllText(path);
                // Return as JSON content directly or deserialize-serialize to ensure safe content-type
                return Content(json, "application/json"); 
            }
            return new JsonResult(new { success = false, message = "Config not found" });
        }
    }
}
