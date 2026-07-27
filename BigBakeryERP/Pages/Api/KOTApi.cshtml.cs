using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using BigBakeryERP.Services;
using System.Text.Json;

namespace BigBakeryERP.Pages.Api
{
    [IgnoreAntiforgeryToken]
    public class KOTApiModel : PageModel
    {
        private readonly RedisCacheService _cache;
        private readonly ILogger<KOTApiModel> _logger;

        public KOTApiModel(RedisCacheService cache, ILogger<KOTApiModel> logger)
        {
            _cache = cache;
            _logger = logger;
        }

        // Save KOT items to Redis
        public async Task<IActionResult> OnPostSaveKOTAsync([FromBody] SaveKOTRequest request)
        {
            _logger.LogInformation("=== SaveKOT API Called ===");
            
            try
            {
                _logger.LogInformation($"Request received - IsNull: {request == null}");
                
                if (request == null)
                {
                    _logger.LogWarning("Request is null");
                    return new JsonResult(new { success = false, message = "Request is null" });
                }
                
                _logger.LogInformation($"TableId: '{request.TableId}', Items count: {request.Items?.Count ?? 0}");
                
                if (string.IsNullOrEmpty(request.TableId))
                {
                    _logger.LogWarning("TableId is empty");
                    return new JsonResult(new { success = false, message = "Invalid request - TableId is empty" });
                }

                string redisKey = $"kot:table:{request.TableId}";
                _logger.LogInformation($"Redis key: {redisKey}");
                
                // REPLACE entire list (not append) to avoid duplicates
                var itemsToSave = request.Items ?? new List<KOTItem>();
                _logger.LogInformation($"Replacing Redis data with {itemsToSave.Count} items");
                
                // Save to Redis with 24-hour expiration
                await _cache.SetAsync(redisKey, itemsToSave, 
                    sliding: TimeSpan.FromHours(24));

                _logger.LogInformation($"Successfully saved {itemsToSave.Count} KOT items for table {request.TableId}");

                return new JsonResult(new { success = true, itemCount = itemsToSave.Count });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error saving KOT items: {ex.Message}");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // Load KOT items from Redis
        public async Task<IActionResult> OnGetLoadKOTAsync(string tableId)
        {
            try
            {
                if (string.IsNullOrEmpty(tableId))
                {
                    return new JsonResult(new { success = false, message = "Table ID required" });
                }

                string redisKey = $"kot:table:{tableId}";
                var items = await _cache.GetAsync<List<KOTItem>>(redisKey) ?? new List<KOTItem>();

                return new JsonResult(new { success = true, items = items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading KOT items");
                return new JsonResult(new { success = false, message = ex.Message, items = new List<KOTItem>() });
            }
        }

        // Clear KOT items from Redis (after settlement)
        public async Task<IActionResult> OnPostClearKOTAsync([FromBody] ClearKOTRequest request)
        {
            try
            {
                if (request == null || string.IsNullOrEmpty(request.TableId))
                {
                    return new JsonResult(new { success = false, message = "Invalid request" });
                }

                string redisKey = $"kot:table:{request.TableId}";
                await _cache.RemoveAsync(redisKey);

                _logger.LogInformation($"Cleared KOT items for table {request.TableId}");

                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error clearing KOT items");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // Get all table statuses (which tables have active KOT items)
        public async Task<IActionResult> OnGetAllTableStatusesAsync([FromQuery] string tableIds)
        {
            try
            {
                if (string.IsNullOrEmpty(tableIds))
                {
                    return new JsonResult(new { success = false, message = "Table IDs required" });
                }

                // Parse comma-separated table IDs
                var tableIdList = tableIds.Split(',').Select(id => id.Trim()).Where(id => !string.IsNullOrEmpty(id)).ToList();
                var statuses = new Dictionary<string, bool>();

                foreach (var tableId in tableIdList)
                {
                    string redisKey = $"kot:table:{tableId}";
                    var items = await _cache.GetAsync<List<KOTItem>>(redisKey);
                    statuses[tableId] = items != null && items.Any();
                }

                return new JsonResult(new { success = true, statuses = statuses });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting table statuses");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
        // Clear multiple KOT items from Redis
        public async Task<IActionResult> OnPostClearMultipleKOTAsync([FromBody] ClearMultipleKOTRequest request)
        {
            try
            {
                if (request == null || request.TableIds == null || !request.TableIds.Any())
                {
                    return new JsonResult(new { success = false, message = "Invalid request: No Table IDs provided" });
                }

                foreach (var tableId in request.TableIds)
                {
                     if(string.IsNullOrEmpty(tableId)) continue;
                     string redisKey = $"kot:table:{tableId}";
                     await _cache.RemoveAsync(redisKey);
                     _logger.LogInformation($"Cleared KOT items for table {tableId}");
                }

                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error clearing multiple KOT items");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
    }

    // Request/Response Models
    public class SaveKOTRequest
    {
        [System.Text.Json.Serialization.JsonPropertyName("tableId")]
        public string TableId { get; set; } = string.Empty;
        
        [System.Text.Json.Serialization.JsonPropertyName("items")]
        public List<KOTItem>? Items { get; set; }
    }

    public class ClearKOTRequest
    {
        [System.Text.Json.Serialization.JsonPropertyName("tableId")]
        public string TableId { get; set; } = string.Empty;
    }

    public class ClearMultipleKOTRequest
    {
        [System.Text.Json.Serialization.JsonPropertyName("tableIds")]
        public List<string> TableIds { get; set; } = new List<string>();
    }

    public class KOTItem
    {
        public int ItemId { get; set; }
        public string ItemName { get; set; } = string.Empty;
        public decimal Qty { get; set; }
        public decimal Price { get; set; }
        public decimal Amount { get; set; }
        public int? KotNo { get; set; }
        public int? CategoryId { get; set; }
        public string? CookingInstruction { get; set; }
        public bool IsCancelled { get; set; }
        public string? CancelledAt { get; set; }
    }
}
