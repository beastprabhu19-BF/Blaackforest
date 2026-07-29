using System;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace BigBakeryERP.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class MessageController : ControllerBase
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<MessageController> _logger;

        public MessageController(IHttpClientFactory httpClientFactory, IConfiguration configuration, ILogger<MessageController> logger)
        {
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _logger = logger;
        }

        public class SendInvoiceRequest
        {
            public string Name { get; set; }
            public string MobNum { get; set; }
            public string OrderId { get; set; }
            public string FileName { get; set; }
            public string TransferedOrderId { get; set; }
            public string PdfUrl { get; set; }
        }

        [HttpPost("PostApiCall")]
        public async Task<IActionResult> PostApiCall([FromBody] object requestData, [FromQuery] string apiVersion = "v19.0")
        {
            var from = _configuration["WhatsApp:From"] ?? Environment.GetEnvironmentVariable("WHATSAPP_FROM") ?? "";
            var token = _configuration["WhatsApp:Token"] ?? Environment.GetEnvironmentVariable("WHATSAPP_TOKEN") ?? "";

            if (string.IsNullOrEmpty(from))
            {
                _logger.LogError("[WhatsApp Config Error] WHATSAPP_FROM (Phone Number ID) is empty or not configured.");
                return StatusCode(500, new { error = "WhatsApp Phone Number ID not configured" });
            }

            if (string.IsNullOrEmpty(token))
            {
                _logger.LogError("[WhatsApp Config Error] WHATSAPP_TOKEN (Access Token) is empty or not configured.");
                return StatusCode(500, new { error = "WhatsApp token not configured" });
            }

            var client = _httpClientFactory.CreateClient();
            var url = $"https://graph.facebook.com/{apiVersion}/{from}/messages";
            var jsonBody = JsonSerializer.Serialize(requestData);

            _logger.LogInformation("[WhatsApp API Request] Calling endpoint {Url} with payload: {Payload}", url, jsonBody);

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url);
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            httpRequest.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

            try
            {
                var response = await client.SendAsync(httpRequest);
                var responseContent = await response.Content.ReadAsStringAsync();
                int statusCode = (int)response.StatusCode;

                object jsonResponse;
                try
                {
                    jsonResponse = JsonSerializer.Deserialize<object>(responseContent);
                }
                catch
                {
                    jsonResponse = responseContent;
                }

                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("[WhatsApp Message SENT Success] HTTP Status: {StatusCode}, Response: {ResponseContent}", statusCode, responseContent);
                }
                else
                {
                    _logger.LogError("[WhatsApp Message FAILED] Meta API returned HTTP {StatusCode}. Error Response: {ResponseContent}", statusCode, responseContent);
                }

                return StatusCode(statusCode, jsonResponse);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[WhatsApp API Exception] Request failed to complete. Exception: {Message}", ex.Message);
                return StatusCode(500, new { error = "An error occurred while sending the message", details = ex.Message });
            }
        }

        [HttpPost("SendInvoiceMessage")]
        public async Task<IActionResult> SendInvoiceMessage([FromBody] SendInvoiceRequest req)
        {
            _logger.LogInformation("[WhatsApp SendInvoice] Initiated for OrderId: {OrderId}, Recipient Mobile: {MobNum}, Customer Name: {Name}", req?.OrderId, req?.MobNum, req?.Name);

            if (req == null || string.IsNullOrEmpty(req.MobNum) || string.IsNullOrEmpty(req.OrderId))
            {
                _logger.LogWarning("[WhatsApp Validation Error] MobNum and OrderId are required parameters. Received MobNum: {MobNum}, OrderId: {OrderId}", req?.MobNum, req?.OrderId);
                return BadRequest(new { error = "MobNum and OrderId are required parameters." });
            }

            // Format customer name to Title Case (e.g. "john doe" -> "John Doe")
            string formattedName = "";
            if (!string.IsNullOrEmpty(req.Name))
            {
                formattedName = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(req.Name.ToLower());
            }

            string dbName = _configuration["ConnectionStrings:MainDb"] ?? "";
            string finalOrderId = !string.IsNullOrEmpty(req.TransferedOrderId) ? req.TransferedOrderId : req.OrderId;
            string pdfLink;

            if (!string.IsNullOrEmpty(req.PdfUrl))
            {
                pdfLink = req.PdfUrl;
            }
            else
            {
                string pdfUrlTemplate = _configuration["WhatsApp:PdfUrlTemplate"] ?? "";
                if (!string.IsNullOrEmpty(pdfUrlTemplate))
                {
                    pdfLink = pdfUrlTemplate.Contains("{0}") 
                        ? string.Format(pdfUrlTemplate, finalOrderId) 
                        : $"{pdfUrlTemplate.TrimEnd('/')}/{finalOrderId}";
                }
                else if (dbName.Contains("dev", StringComparison.OrdinalIgnoreCase))
                {
                    pdfLink = $"https://dev.blaackforestcakes.com/api/generate-pdf-latest/{finalOrderId}";
                }
                else
                {
                    string baseUrl = !string.IsNullOrEmpty(req.TransferedOrderId)
                        ? "https://app.blaackforestcakes.com"
                        : "https://appv2.blaackforestcakes.com";

                    pdfLink = $"{baseUrl}/api/generate-pdf-latest/{finalOrderId}";
                }
            }

            string fileName = !string.IsNullOrEmpty(req.FileName) ? req.FileName : $"Invoice_{req.OrderId}.pdf";

            _logger.LogInformation("[WhatsApp PDF Link Generated] OrderId: {OrderId}, PDF URL: {PdfLink}, FileName: {FileName}", req.OrderId, pdfLink, fileName);

            var requestData = new
            {
                messaging_product = "whatsapp",
                recipient_type = "individual",
                to = req.MobNum,
                type = "template",
                template = new
                {
                    name = "bf_invoice_attachment",
                    language = new
                    {
                        code = "en"
                    },
                    components = new object[]
                    {
                        new
                        {
                            type = "header",
                            parameters = new object[]
                            {
                                new
                                {
                                    type = "document",
                                    document = new
                                    {
                                        link = pdfLink,
                                        filename = fileName
                                    }
                                }
                            }
                        },
                        new
                        {
                            type = "body",
                            parameters = new object[]
                            {
                                new
                                {
                                    type = "text",
                                    text = formattedName
                                }
                            }
                        }
                    }
                }
            };

            return await PostApiCall(requestData);
        }
    }
}
