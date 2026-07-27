using BigBakeryERP.Api.Models;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BigBakeryERP.Api.Data
{
    public class MainDbContext : DbContext
    {
        private readonly ITenantAccessor _tenantAccessor;

        public MainDbContext(DbContextOptions<MainDbContext> options, ITenantAccessor tenantAccessor)
            : base(options)
        {
            _tenantAccessor = tenantAccessor;
        }

        
        public DbSet<User> Users { get; set; }
        public DbSet<Item> Items { get; set; }
        public DbSet<Categorymaster> Category1s { get; set; }
        public DbSet<Taxmaster> Taxmasters { get; set; }
        public DbSet<SubCompany> SubCompanies { get; set; }
        public DbSet<SubCategory> SubCategoryMasters { get; set; }
        public DbSet<CompanyMaster> CompanyMasters { get; set; }
        public DbSet<BranchMaster> BranchMasters { get; set; } // Added this
        public DbSet<Billing> Billings { get; set; }
     
        public DbSet<TransOrder> TransOrders { get; set; }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder
                .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning));
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // ... existing configurations ...

            modelBuilder.Entity<Categorymaster>(entity =>
            {
                entity.ToTable("tblcategory");
                entity.HasKey(c => c.Categoryid);
                // ... properties
            });

            

            modelBuilder.Entity<Item>().Property(i => i.Rate).HasPrecision(18, 2);

            modelBuilder.Entity<User>()
                .HasIndex(u => new { u.TenantId, u.Email })
                .IsUnique(false);

            modelBuilder.Entity<Taxmaster>(entity =>
            {
                entity.ToTable("tbltax");
                entity.HasKey(t => t.TaxId);
                entity.Property(e => e.TaxId).HasColumnName("taxid");
                entity.Property(e => e.Tax).HasColumnName("tax");
            });

            modelBuilder.Entity<SubCompany>(entity =>
            {
                entity.ToTable("tblcomapny");
                entity.Property(e => e.TenantId).HasColumnName("TenantId");
                entity.HasQueryFilter(sc => _tenantAccessor.Current == null || sc.TenantId == _tenantAccessor.Current.Id);
            });

            modelBuilder.Entity<SubCategory>(entity =>
            {
                entity.ToTable("tblsubcategory");
                entity.HasKey(e => e.SubCategoryId);
                // ... properties
            });

            modelBuilder.Entity<User>().HasQueryFilter(e => _tenantAccessor.Current == null || e.CompanyId == _tenantAccessor.Current.CompanyId);
            modelBuilder.Entity<Item>().HasQueryFilter(e => _tenantAccessor.Current == null || e.CompanyId == _tenantAccessor.Current.CompanyId);
            modelBuilder.Entity<Categorymaster>().HasQueryFilter(e => _tenantAccessor.Current == null || e.CompanyId == _tenantAccessor.Current.CompanyId);
            modelBuilder.Entity<SubCategory>().HasQueryFilter(e => _tenantAccessor.Current == null || e.CompanyId == _tenantAccessor.Current.CompanyId);
            modelBuilder.Entity<BranchMaster>().HasQueryFilter(e => _tenantAccessor.Current == null || e.CompanyId == _tenantAccessor.Current.CompanyId);
            
            modelBuilder.Entity<Billing>().HasQueryFilter(e => _tenantAccessor.Current == null || e.TenantId == _tenantAccessor.Current.Id);

            modelBuilder.Entity<Order>().HasQueryFilter(e => _tenantAccessor.Current == null || e.CompanyId == _tenantAccessor.Current.CompanyId);
            modelBuilder.Entity<TransOrder>().HasQueryFilter(e => _tenantAccessor.Current == null || e.CompanyId == _tenantAccessor.Current.CompanyId);

            // --- Added BranchMaster Configuration ---
            modelBuilder.Entity<BranchMaster>(entity =>
            {
                entity.ToTable("tblbranchmaster");
                entity.HasKey(e => e.TenantId); // Assuming TenantId is the primary key

                entity.Property(e => e.TenantId).HasColumnName("TenantId");
                entity.Property(e => e.CompanyId).HasColumnName("CompanyId");
                entity.Property(e => e.BranchName).HasColumnName("BranchName");
                entity.Property(e => e.SubDomain).HasColumnName("SubDomain"); // Assuming column name
                entity.Property(e => e.ProductionId).HasColumnName("productionid");
                entity.Property(e => e.StoreId).HasColumnName("storeid");
            });
        }
    }
}