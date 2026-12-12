using BookStore.Data;
using BookStore.DTOs.Paymob;
using BookStore.Models;
using BookStore.Services.Implementation;
using BookStore.Services.Interfaces;
using BookStore.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Text.Json;

namespace BookStore.Controllers
{
    [EnableRateLimiting("StrictPolicy")]
    public class PaymentController : Controller
    {
        private readonly IPaymobService _paymobService;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IPaymobHmacValidator _hmacValidator;
        private readonly IPaymobRedirectHmacValidator _redirectHmacValidator;
        private readonly ILogger<PaymentController> _logger;
        private readonly IWebHostEnvironment _environment;

        public PaymentController(
            IPaymobService paymobService,
            UserManager<ApplicationUser> userManager,
            IPaymobHmacValidator hmacValidator,
            IPaymobRedirectHmacValidator redirectHmacValidator,
            ILogger<PaymentController> logger,
            IWebHostEnvironment environment)
        {
            _paymobService = paymobService;
            _userManager = userManager;
            _hmacValidator = hmacValidator;
            _redirectHmacValidator = redirectHmacValidator;
            _logger = logger;
            _environment = environment;
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> PaymentResult(int? orderId)
        {
            if (orderId == null)
            {
                _logger.LogWarning("PaymentResult: no orderId provided");
                return RedirectToAction("ViewOrders", "Order");
            }

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Unauthorized();

            // SECURITY BOUNDARY: in Development the real Paymob webhook cannot reach localhost, so the
            // browser redirect (HMAC-verified) is processed here. Outside Development this action stays
            // read-only; payment confirmation relies solely on POST /Payment/Webhook with HMAC validation.
            if (_environment.IsDevelopment())
            {
                await TryProcessDevelopmentRedirectAsync(orderId.Value, user.Id);
            }

            var vm = await _paymobService.GetPaymentResultAsync(orderId.Value, user.Id);

            if (vm == null)
            {
                _logger.LogWarning("PaymentResult: payment/order {OrderId} not found or does not belong to user {UserId}", orderId.Value, user.Id);
                return NotFound();
            }

            return View(vm);
        }

        [HttpPost]
        [DisableRateLimiting]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> Webhook([FromQuery] string? hmac)
        {
            if (string.IsNullOrWhiteSpace(hmac))
            {
                _logger.LogWarning("Webhook rejected: missing HMAC parameter");
                return Unauthorized();
            }

            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync();

            var webhook = JsonSerializer.Deserialize<PaymobWebHookDto>(body);

            if (webhook?.Obj is null)
            {
                _logger.LogWarning("Webhook rejected: received null or malformed payload");
                return BadRequest();
            }

            if (!_hmacValidator.Validate(webhook.Obj, hmac))
            {
                _logger.LogWarning("Webhook rejected: HMAC signature validation failed");
                return Unauthorized();
            }

            await _paymobService.ProcessWebhookAsync(webhook);

            return Ok();
        }

        /// <summary>
        /// DEVELOPMENT ONLY. Verifies the Paymob redirect HMAC using the dedicated redirect validator
        /// and, if valid, processes it through the shared payment rules. Failures leave the payment untouched.
        /// </summary>
        private async Task TryProcessDevelopmentRedirectAsync(int orderId, string userId)
        {
            var query = Request.Query;
            var hmac = query["hmac"].ToString();

            if (string.IsNullOrWhiteSpace(hmac) || !query.ContainsKey("id"))
            {
                _logger.LogInformation("Development redirect: no Paymob transaction parameters on request for order {OrderId}; showing stored status only", orderId);
                return;
            }

            _logger.LogInformation("Development redirect processing started for order {OrderId} (NOT the real webhook)", orderId);

            if (!_redirectHmacValidator.Validate(query, hmac))
            {
                _logger.LogWarning("Development redirect rejected: HMAC validation failed for order {OrderId}", orderId);
                return;
            }

            var txn = BuildTransactionFromRedirectQuery(query);
            if (txn == null)
            {
                _logger.LogWarning("Development redirect rejected: malformed Paymob query parameters for order {OrderId}", orderId);
                return;
            }

            await _paymobService.ProcessDevelopmentRedirectAsync(txn, orderId, userId);
        }

        /// <summary>Maps Paymob's flat redirect query (order, source_data.pan, ...) onto the transaction DTO used by the payment service.</summary>
        private static PaymobTransactionDto? BuildTransactionFromRedirectQuery(IQueryCollection redirectQuery)
        {
            var orderString = !string.IsNullOrEmpty(redirectQuery["order"]) ? redirectQuery["order"].ToString() : redirectQuery["order_id"].ToString();
            if (!long.TryParse(redirectQuery["id"], out var id) || !long.TryParse(orderString, out var paymobOrderId))
                return null;

            long.TryParse(redirectQuery["amount_cents"], out var amountCents);

            static bool ParseBool(string? value) => bool.TryParse(value, out var result) && result;
            static long? ParseLong(string? value) => long.TryParse(value, out var result) ? result : null;

            return new PaymobTransactionDto
            {
                Id = id,
                AmountCents = amountCents,
                Success = ParseBool(redirectQuery["success"]),
                Pending = ParseBool(redirectQuery["pending"]),
                CreatedAt = redirectQuery["created_at"].ToString(),
                Currency = redirectQuery["currency"].ToString(),
                ErrorOccured = ParseBool(redirectQuery["error_occured"]),
                HasParentTransaction = ParseBool(redirectQuery["has_parent_transaction"]),
                IntegrationId = ParseLong(redirectQuery["integration_id"]),
                Is3dSecure = ParseBool(redirectQuery["is_3d_secure"]),
                IsAuth = ParseBool(redirectQuery["is_auth"]),
                IsCapture = ParseBool(redirectQuery["is_capture"]),
                IsRefunded = ParseBool(redirectQuery["is_refunded"]),
                IsStandalonePayment = ParseBool(redirectQuery["is_standalone_payment"]),
                IsVoided = ParseBool(redirectQuery["is_voided"]),
                Order = new PaymobOrderDto { Id = paymobOrderId },
                Owner = ParseLong(redirectQuery["owner"]),
                SourceData = new PaymobSourceDataDto
                {
                    Pan = redirectQuery["source_data.pan"].ToString(),
                    SubType = redirectQuery["source_data.sub_type"].ToString(),
                    Type = redirectQuery["source_data.type"].ToString()
                }
            };
        }
    }
}
