using Microsoft.AspNetCore.Mvc;

namespace BigBakeryERP.Controllers
{
    public class PricingPlansController : Controller
    {
        private readonly ILogger<PricingPlansController> _logger;

        public PricingPlansController(ILogger<PricingPlansController> logger)
        {
            _logger = logger;
        }

        // GET: /PricingPlans/Index
        public IActionResult Index()
        {
            ViewData["Title"] = "Pricing Plans - BigBakery ERP";
            return View();
        }

        // GET: /PricingPlans/Modules
        public IActionResult Modules()
        {
            ViewData["Title"] = "Modules & Features - BigBakery ERP";
            return View();
        }

        // GET: /PricingPlans/Features
        public IActionResult Features()
        {
            ViewData["Title"] = "Feature Comparison - BigBakery ERP";
            return View();
        }
    }
}
