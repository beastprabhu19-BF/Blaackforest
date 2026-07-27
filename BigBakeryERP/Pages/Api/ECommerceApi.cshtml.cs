using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;
using System.Data;

namespace BigBakeryERP.Pages.Api
{
    [IgnoreAntiforgeryToken]
    public class ECommerceApiModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ECommerceApiModel> _logger;

        public ECommerceApiModel(IConfiguration configuration, ILogger<ECommerceApiModel> logger)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
        }

        public void OnGet()
        {
        }

        public async Task<IActionResult> OnGetCategoriesAsync(string? companyId)
        {
            try
            {
                // if (string.IsNullOrEmpty(companyId))
                //    return new JsonResult(new { success = false, message = "CompanyId is required" });

                var categories = new List<object>();

                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    // Removed CompanyId filter
                    string query = @"SELECT ""categoryid"", ""category"", ""ImagePath"" 
                                     FROM public.tblcategory"; 
                                     // WHERE ""CompanyId"" = @CompanyId::uuid"; 
                    
                    using (var cmd = new NpgsqlCommand(query, con))
                    {
                        // cmd.Parameters.AddWithValue("CompanyId", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                categories.Add(new
                                {
                                    Id = reader["categoryid"],
                                    Name = reader["category"].ToString(),
                                    Image = reader["ImagePath"] != DBNull.Value ? reader["ImagePath"].ToString() : null
                                });
                            }
                        }
                    }
                }

                return new JsonResult(new { success = true, data = categories });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching categories");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> OnGetProductsAsync(string? companyId, int? categoryId = null, bool isFeatured = false)
        {
            try
            {
                // if (string.IsNullOrEmpty(companyId))
                //    return new JsonResult(new { success = false, message = "CompanyId is required" });

                var products = new List<object>();

                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    // Removed CompanyId filter
                    string query = @"SELECT ""itemid"", ""itemname"", ""mrpprice"", ""rate"", ""imagepath"", ""description"" , ""productionuom""
                                     FROM public.tblitems"; 
                                     // WHERE ""isdisplayonline"" = true"; 
                                     // AND ""CompanyId"" = @CompanyId::uuid";
                    
                    bool hasWhere = false;

                    if (categoryId.HasValue)
                    {
                        query += @" WHERE ""categoryid"" = @CategoryId";
                        hasWhere = true;
                    }

                    // Simple featured logic (random or specific flag if added later)
                    if (isFeatured)
                    {
                        // query += " AND ..."; 
                    }

                    using (var cmd = new NpgsqlCommand(query, con))
                    {
                        // cmd.Parameters.AddWithValue("CompanyId", companyId);
                        if (categoryId.HasValue)
                            cmd.Parameters.AddWithValue("CategoryId", categoryId.Value);

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                products.Add(new
                                {
                                    Id = reader["itemid"],
                                    Name = reader["itemname"].ToString(),
                                    Price = reader["rate"] != DBNull.Value ? Convert.ToDecimal(reader["rate"]) : 0,
                                    OriginalPrice = reader["mrpprice"] != DBNull.Value ? Convert.ToDecimal(reader["mrpprice"]) : 0,
                                    Image = reader["imagepath"] != DBNull.Value ? reader["imagepath"].ToString() : null,
                                    Description = reader["description"] != DBNull.Value ? reader["description"].ToString() : "",
                                    Weight = reader["productionuom"] != DBNull.Value ? reader["productionuom"].ToString() : ""
                                });
                            }
                        }
                    }
                }

                return new JsonResult(new { success = true, data = products });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching products");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> OnGetProductDetailsAsync(int itemId)
        {
            try
            {
                object product = null;
                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    string query = @"SELECT * FROM public.tblitems WHERE ""itemid"" = @ItemId";

                    using (var cmd = new NpgsqlCommand(query, con))
                    {
                        cmd.Parameters.AddWithValue("ItemId", itemId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            if (await reader.ReadAsync())
                            {
                                product = new
                                {
                                    Id = reader["itemid"],
                                    Name = reader["itemname"].ToString(),
                                    Price = reader["rate"] != DBNull.Value ? Convert.ToDecimal(reader["rate"]) : 0,
                                    OriginalPrice = reader["mrpprice"] != DBNull.Value ? Convert.ToDecimal(reader["mrpprice"]) : 0,
                                    Image = reader["imagepath"] != DBNull.Value ? reader["imagepath"].ToString() : null,
                                    Description = reader["description"] != DBNull.Value ? reader["description"].ToString() : "",
                                    Category = reader["categoryid"],
                                    Unit = reader["uom"],
                                    Rating = 4.5, // Dummy
                                    PreparationTime = "30 mins" // Dummy
                                };
                            }
                        }
                    }
                }

                if(product == null)
                     return new JsonResult(new { success = false, message = "Product not found" });

                return new JsonResult(new { success = true, data = product });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching product details");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

    }
}
