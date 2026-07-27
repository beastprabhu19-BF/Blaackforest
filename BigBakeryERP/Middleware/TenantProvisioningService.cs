using BigBakeryERP.Api.Data;
using BigBakeryERP.Api.Models;
using BigBakeryERP.Models;
using Microsoft.EntityFrameworkCore;

namespace BigBakeryERP.Api.Services
{
    public class TenantProvisioningService
    {
        private readonly MainDbContext _db;
        public TenantProvisioningService(MainDbContext db) { _db = db; }

        public async Task<BranchMaster> ProvisionAsync(string companyName, string subdomain, string adminEmail, string password)
        {
            if (await _db.BranchMasters.AnyAsync(b => b.SubDomain == subdomain)) throw new Exception("Subdomain exists");

            var branchMaster = new BranchMaster
            {
                BranchName = companyName,
                SubDomain = subdomain,
                TenantId = Guid.NewGuid(),
                CompanyId = Guid.NewGuid(), // Assuming a new CompanyId for a new branch
                BranchType = "Own Branch", // Default value
                BranchCode = "", // Default value
                Country = "", // Default value
                State = "", // Default value
                City = "", // Default value
                Address = "", // Default value
                Email = adminEmail, // Using admin email as default branch email
                Pincode = "", // Default value
                ProductionType = "All", // Default value
                ContactName = "", // Default value
                MobileNo = "", // Default value
                Currency = "INR", // Default value
                OrderFormOnlineSync = "Yes", // Default value
                PrintAutoClose = "Yes", // Default value
                IsCreditLimit = false, // Default value
                DispatchGoodsDirectly = "Yes", // Default value
                OnlineBillFromPos = "Yes", // Default value
                CreatedAt = DateTime.UtcNow // Default value
            };
            _db.BranchMasters.Add(branchMaster);
            await _db.SaveChangesAsync();

            // create admin user
            var user = new User { Email = adminEmail, PasswordHash = BCrypt.Net.BCrypt.HashPassword(password), Role = "Admin", TenantId = branchMaster.TenantId };
            _db.Users.Add(user);
            await _db.SaveChangesAsync();

            return branchMaster;
        }
    }
}
