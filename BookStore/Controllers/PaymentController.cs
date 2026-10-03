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
        private readonly ILogger<PaymentController> _logger;

        public PaymentController(
            IPaymobService paymobService,
            UserManager<ApplicationUser> userManager,
            IPaymobHmacValidator hmacValidator,
            ILogger<PaymentController> logger)
        {
            _paymobService = paymobService;
            _userManager = userManager;
            _hmacValidator = hmacValidator;
            _logger = logger;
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


            var vm = await _paymobService.GetPaymentResultAsync(orderId.Value, user.Id);

            if (vm == null)
            {
                _logger.LogWarning("PaymentResult: payment/order {OrderId} not found or does not belong to user {UserId}", orderId.Value, user.Id);
                return NotFound();
            }

            return View(vm);
        }

        [HttpPost]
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

    }
}
